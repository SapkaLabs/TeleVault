using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private const int MaximumConnectionsPerOwner = 64;

    public IReadOnlyList<ArchiveConnection> ReadArchiveConnections(Principal owner) => _database.ReadSnapshot(db =>
    {
        var key = WorkspaceKey(owner.Workspace);
        var ownerId = new ApplicationUserId(owner.ApplicationUser);
        RequireWorkspaceOwner(db, key, ownerId, owner.MembershipRevision);
        var grants = db.InWorkspace<ArchiveClientGrant>(key).Where(row => row.OwnerId == ownerId);
        var readers = db.InWorkspace<WorkspaceMembership>(key);
        var connections = (from grant in grants
                           join reader in readers on grant.ReaderId equals reader.UserId
                           orderby grant.NormalizedName
                           select new { grant.Id, grant.Name, grant.ReaderId, reader.Revision, reader.Active }).ToArray();
        var readerIds = connections.Select(row => row.ReaderId).ToArray();
        var chats = db.InWorkspace<TelegramChatGrant>(key).Where(row => readerIds.Contains(row.UserId))
            .OrderBy(row => row.AccountId).ThenBy(row => row.PeerId).AsEnumerable()
            .ToLookup(row => row.UserId, row => new GrantedChat(row.AccountId.Value, row.PeerId.Value));
        return connections.Select(row => new ArchiveConnection(row.Id, row.Name, row.Revision, row.Active, chats[row.ReaderId].ToArray()))
            .ToArray();
    });

    public ArchiveConnection CreateArchiveConnection(Principal owner, Guid id, string name, string digest,
        IReadOnlyList<GrantedChat> chats) => _database.Write(db =>
    {
        var key = WorkspaceKey(owner.Workspace);
        var ownerId = new ApplicationUserId(owner.ApplicationUser);
        RequireWorkspaceOwner(db, key, ownerId, owner.MembershipRevision);
        var targets = ChatTargets(chats);
        RequireLocalReaderGrantTargets(db, key, ownerId, targets);
        RequireConnectionName(db, key, id, name);
        if (db.InWorkspace<ArchiveClientGrant>(key).Where(row => row.OwnerId == ownerId)
            .OrderBy(row => row.Id).Skip(MaximumConnectionsPerOwner - 1).Any())
            throw new ArchiveConnectionConflictException();
        var reader = NextApplicationUserId(db);
        db.Add(new ApplicationUser { Id = reader });
        db.Add(new WorkspaceMembership { WorkspaceId = key, UserId = reader, Role = WorkspaceRole.Reader, Active = true });
        db.Add(new ArchiveClientGrant
        {
            Id = id, WorkspaceId = key, OwnerId = ownerId, ReaderId = reader,
            Name = name, NormalizedName = name.ToUpperInvariant(), CredentialDigest = digest,
        });
        SetLocalReaderGrants(db, key, reader, targets);
        Audit(db, key, null, ownerId, "archive-connection-created", 0, id);
        return new ArchiveConnection(id, name, 0, true, chats);
    });

    public ArchiveConnection UpdateArchiveConnection(Principal owner, Guid id, long revision, string name, bool active,
        IReadOnlyList<GrantedChat> chats) => _database.Write(db =>
    {
        var key = WorkspaceKey(owner.Workspace);
        var ownerId = new ApplicationUserId(owner.ApplicationUser);
        RequireWorkspaceOwner(db, key, ownerId, owner.MembershipRevision);
        var grant = db.InWorkspace<ArchiveClientGrant>(key).SingleOrDefault(row => row.Id == id && row.OwnerId == ownerId)
            ?? throw MissingTarget();
        var reader = db.InWorkspace<WorkspaceMembership>(key).Single(row => row.UserId == grant.ReaderId);
        if (!reader.Active || reader.Revision != revision)
            throw new ArchiveConnectionConflictException();
        var targets = ChatTargets(chats);
        RequireLocalReaderGrantTargets(db, key, ownerId, targets);
        RequireConnectionName(db, key, id, name);
        SetLocalReaderGrants(db, key, grant.ReaderId, targets);
        grant.Name = name;
        grant.NormalizedName = name.ToUpperInvariant();
        reader.Active = active;
        reader.Revision = checked(reader.Revision + 1);
        if (!active)
            db.Remove(grant);
        Audit(db, key, null, ownerId, active ? "archive-connection-updated" : "archive-connection-revoked", reader.Revision, id);
        return new ArchiveConnection(id, name, reader.Revision, active, chats);
    });

    public ArchiveConnectionIdentity? ReadArchiveConnectionIdentity(string digest) => _database.Read(db =>
    {
        var memberships = db.Set<WorkspaceMembership>();
        var row = db.Set<ArchiveClientGrant>().SingleOrDefault(grant => grant.CredentialDigest == digest &&
            memberships.Any(owner => owner.WorkspaceId == grant.WorkspaceId && owner.UserId == grant.OwnerId &&
                owner.Role == WorkspaceRole.Owner && owner.Active));
        return row is null ? null : new ArchiveConnectionIdentity(row.Id, row.WorkspaceId.Value, row.ReaderId.Value, row.OwnerId.Value, row.Name);
    });

    public bool ReadKnownCaptureGap(AccountArchive scope) => _database.Read(db =>
        db.InAccount<AccountControl>(scope).Where(row => row.AccountId == new TelegramAccountId(scope.AccountId))
            .Select(row => row.HasKnownCaptureGap).Single());

    private static LocalReaderGrant[] ChatTargets(IReadOnlyList<GrantedChat> chats) =>
        chats.Select(chat => new LocalReaderGrant(chat.Account, chat.Chat)).ToArray();

    private static void RequireConnectionName(ArchiveDbContext db, WorkspaceId workspace, Guid id, string name)
    {
        string normalized = name.ToUpperInvariant();
        if (db.InWorkspace<ArchiveClientGrant>(workspace).Any(row => row.Id != id && row.NormalizedName == normalized))
            throw new ArchiveConnectionConflictException();
    }

    private static void RequireWorkspaceOwner(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId owner, long? revision)
    {
        var memberships = db.InWorkspace<WorkspaceMembership>(workspace)
            .Where(row => row.UserId == owner && row.Active && row.Role == WorkspaceRole.Owner);
        if (revision is { } expected)
            memberships = memberships.Where(row => row.Revision == expected);
        if (!memberships.Any())
            throw MissingTarget();
    }
}
