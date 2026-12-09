using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public IReadOnlyList<LocalReaderAccount> ReadLocalReaders(long workspace, long? reader = null) => _database.Read(db =>
    {
        var key = WorkspaceKey(workspace);
        var members = LocalReaderMemberships(db, key);
        if (reader is { } selected)
            members = members.Where(member => member.UserId == new ApplicationUserId(selected));
        var readers = (from member in members
                       join user in db.Set<ApplicationUser>() on member.UserId equals user.Id
                       orderby user.LocalReaderName
                       select new { user.Id, user.LocalReaderName, member.Revision, member.Active }).ToArray();
        var ids = readers.Select(user => user.Id).ToArray();
        if (ids.Length == 0)
            return [];
        var accounts = db.InWorkspace<TelegramAccountGrant>(key).Where(row => ids.Contains(row.UserId))
            .Select(row => new { row.UserId, row.AccountId }).AsEnumerable()
            .ToLookup(row => row.UserId, row => new LocalReaderGrant(row.AccountId.Value, null));
        var chats = db.InWorkspace<TelegramChatGrant>(key).Where(row => ids.Contains(row.UserId))
            .Select(row => new { row.UserId, row.AccountId, row.PeerId }).AsEnumerable()
            .ToLookup(row => row.UserId, row => new LocalReaderGrant(row.AccountId.Value, row.PeerId.Value));
        return readers.Select(row => new LocalReaderAccount(row.Id.Value, row.LocalReaderName!, row.Revision, row.Active,
            accounts[row.Id].Concat(chats[row.Id]).OrderBy(grant => grant.Account).ThenBy(grant => grant.Chat).ToArray())).ToArray();
    });

    public LocalReaderCredentials? ReadLocalReaderCredentials(long workspace, string name) => _database.Read(db =>
    {
        var members = LocalReaderMemberships(db, WorkspaceKey(workspace));
        var credentials = (from user in db.Set<ApplicationUser>()
                           join member in members on user.Id equals member.UserId
                           where user.LocalReaderName == name && user.PasswordHash != null && member.Active
                           select new { user.Id, user.PasswordHash, member.Revision }).SingleOrDefault();
        return credentials is null ? null : new LocalReaderCredentials(credentials.Id.Value, credentials.PasswordHash!, credentials.Revision);
    });

    public LocalReaderAccount CreateLocalReader(long workspace, long owner, string name, string passwordHash,
        IReadOnlyList<LocalReaderGrant> grants) => _database.Write(db =>
    {
        var key = WorkspaceKey(workspace);
        var users = db.Set<ApplicationUser>();
        if (users.Any(row => row.LocalReaderName == name))
            throw new LocalReaderConflictException("A reader already uses this name.");
        RequireLocalReaderGrantTargets(db, key, new(owner), grants);
        var id = NextApplicationUserId(db);
        db.Add(new ApplicationUser { Id = id, LocalReaderName = name, PasswordHash = passwordHash });
        db.Add(new WorkspaceMembership { WorkspaceId = key, UserId = id, Role = WorkspaceRole.Reader, Active = true });
        SetLocalReaderGrants(db, key, id, grants);
        Audit(db, key, null, new(owner), "local-reader-created", 0);
        return new LocalReaderAccount(id.Value, name, 0, true, grants);
    });

    private static ApplicationUserId NextApplicationUserId(ArchiveDbContext db)
    {
        var latest = db.Set<ApplicationUser>().OrderByDescending(row => row.Id).Select(row => row.Id).First();
        return new ApplicationUserId(checked(latest.Value + 1));
    }

    public LocalReaderAccount UpdateLocalReader(long workspace, long owner, long reader, long revision, bool active,
        string? passwordHash, IReadOnlyList<LocalReaderGrant> grants) => _database.Write(db =>
    {
        var key = WorkspaceKey(workspace);
        var id = new ApplicationUserId(reader);
        var member = LocalReaderMemberships(db, key).SingleOrDefault(row => row.UserId == id) ?? throw MissingTarget();
        if (member.Revision != revision)
            throw new LocalReaderConflictException("The reader changed. Reload its settings before saving.");
        RequireLocalReaderGrantTargets(db, key, new(owner), grants);
        var user = db.Set<ApplicationUser>().Single(row => row.Id == id);
        if (passwordHash is not null)
            user.PasswordHash = passwordHash;
        bool changedScope = SetLocalReaderGrants(db, key, id, grants);
        if (changedScope)
        {
            foreach (var preference in db.InWorkspace<ReaderChangeSettings>(key).Where(row => row.UserId == id))
                preference.SeenThrough = 0;
        }
        member.Active = active;
        member.Revision = checked(member.Revision + 1);
        Audit(db, key, null, new(owner), active ? "local-reader-updated" : "local-reader-disabled", member.Revision);
        return new LocalReaderAccount(reader, user.LocalReaderName!, member.Revision, active, grants);
    });

    private static IQueryable<WorkspaceMembership> LocalReaderMemberships(ArchiveDbContext db, WorkspaceId workspace) =>
        db.InWorkspace<WorkspaceMembership>(workspace).Where(row => row.Role == WorkspaceRole.Reader &&
            db.Set<ApplicationUser>().Any(user => user.Id == row.UserId && user.LocalReaderName != null));

    private static void RequireLocalReaderGrantTargets(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId owner,
        IReadOnlyList<LocalReaderGrant> grants)
    {
        var accounts = grants.Select(grant => new TelegramAccountId(grant.Account)).Distinct().ToArray();
        if (AccountGrants(db, workspace, owner).Count(row => accounts.Contains(row.AccountId)) != accounts.Length)
            throw MissingTarget();
        var targets = grants.Where(grant => grant.Chat.HasValue).ToHashSet();
        if (targets.Count == 0)
            return;
        var chatIds = targets.Select(grant => new PeerId(grant.Chat!.Value)).Distinct().ToArray();
        var found = db.InWorkspace<Peer>(workspace)
            .Where(row => accounts.Contains(row.AccountId) && chatIds.Contains(row.Id))
            .Select(row => new { row.AccountId, row.Id }).AsEnumerable()
            .Count(row => targets.Contains(new LocalReaderGrant(row.AccountId.Value, row.Id.Value)));
        if (found != targets.Count)
            throw MissingTarget();
    }

    private static bool SetLocalReaderGrants(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user,
        IReadOnlyList<LocalReaderGrant> grants)
    {
        var accounts = grants.Where(grant => grant.Chat is null).Select(grant => new TelegramAccountId(grant.Account)).ToHashSet();
        var chats = grants.Where(grant => grant.Chat.HasValue)
            .Select(grant => new GrantedChat(grant.Account, grant.Chat!.Value)).ToHashSet();
        var removedAccounts = AccountGrants(db, workspace, user).ToArray().Where(row => !accounts.Remove(row.AccountId)).ToArray();
        var removedChats = ChatGrants(db, workspace, user).ToArray()
            .Where(row => !chats.Remove(new GrantedChat(row.AccountId.Value, row.PeerId.Value))).ToArray();
        db.RemoveRange(removedAccounts);
        db.RemoveRange(removedChats);
        foreach (var account in accounts)
            db.Add(new TelegramAccountGrant { WorkspaceId = workspace, AccountId = account, UserId = user });
        foreach (var chat in chats)
            db.Add(new TelegramChatGrant { WorkspaceId = workspace, AccountId = new(chat.Account), PeerId = new(chat.Chat), UserId = user });
        return removedAccounts.Length + removedChats.Length + accounts.Count + chats.Count > 0;
    }
}
