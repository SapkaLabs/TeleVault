using System.Collections.Immutable;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private const int MaximumCustomSources = 64;

    public ArchiveSourceSettings ReadArchiveSourceSettings(Principal owner) => _database.ReadSnapshot(db =>
    {
        var workspace = WorkspaceKey(owner.Workspace);
        var user = new ApplicationUserId(owner.ApplicationUser);
        RequireWorkspaceOwner(db, workspace, user, owner.MembershipRevision);
        var settings = McpSettings(db, workspace, user);
        var sources = NamedSources(db, workspace, user).OrderBy(row => row.NormalizedName).ToArray();
        var permitted = AuthorizedArchivePeers(db, workspace, user);
        var chats = db.InWorkspace<ArchiveSourceChat>(workspace).Where(row => row.OwnerId == user &&
                permitted.Any(peer => peer.AccountId == row.AccountId && peer.Id == row.PeerId))
            .OrderBy(row => row.AccountId).ThenBy(row => row.PeerId).AsEnumerable()
            .ToLookup(row => row.SourceId, row => new GrantedChat(row.AccountId.Value, row.PeerId.Value));
        return new ArchiveSourceSettings(settings?.TokenDigest is not null, settings?.DefaultEnabled == true,
            sources.Select(row => new ArchiveSource(row.Id, row.Name, row.Revision, chats[row.Id].ToArray())).ToArray());
    });

    public Guid SetArchiveMcpToken(Principal owner, Guid tokenId, string? digest) => _database.Write(db =>
    {
        var workspace = WorkspaceKey(owner.Workspace);
        var user = new ApplicationUserId(owner.ApplicationUser);
        RequireWorkspaceOwner(db, workspace, user, owner.MembershipRevision);
        var settings = GetOrCreateMcpSettings(db, workspace, user);
        Guid previous = settings.TokenId;
        settings.TokenId = tokenId;
        settings.TokenDigest = digest;
        if (previous != Guid.Empty)
            Audit(db, workspace, null, user, "archive-mcp-token-revoked", 0, previous);
        if (tokenId != Guid.Empty)
            Audit(db, workspace, null, user, "archive-mcp-token-issued", 0, tokenId);
        return previous;
    });

    public bool SetDefaultArchiveSource(Principal owner, bool enabled) => _database.Write(db =>
    {
        var workspace = WorkspaceKey(owner.Workspace);
        var user = new ApplicationUserId(owner.ApplicationUser);
        RequireWorkspaceOwner(db, workspace, user, owner.MembershipRevision);
        var settings = GetOrCreateMcpSettings(db, workspace, user);
        if (settings.DefaultEnabled == enabled)
            return false;
        settings.DefaultEnabled = enabled;
        settings.DefaultRevision = checked(settings.DefaultRevision + 1);
        Audit(db, workspace, null, user, enabled ? "archive-default-enabled" : "archive-default-disabled",
            settings.DefaultRevision, ArchiveSourceId.Default.Value);
        return true;
    });

    public ArchiveSource SaveArchiveSource(Principal owner, Guid id, long? revision, string name,
        IReadOnlyList<GrantedChat> chats) => _database.Write(db =>
    {
        var workspace = WorkspaceKey(owner.Workspace);
        var user = new ApplicationUserId(owner.ApplicationUser);
        RequireWorkspaceOwner(db, workspace, user, owner.MembershipRevision);
        var sources = NamedSources(db, workspace, user);
        string normalized = name.ToUpperInvariant();
        if (sources.Any(row => row.Id != id && row.NormalizedName == normalized))
            throw new ArchiveConnectionConflictException();

        NamedArchiveSource source;
        if (revision is { } expected)
        {
            source = sources.SingleOrDefault(row => row.Id == id) ?? throw MissingTarget();
            if (source.Revision != expected)
                throw new ArchiveConnectionConflictException();
            source.Revision = checked(source.Revision + 1);
        }
        else
        {
            if (sources.Count() >= MaximumCustomSources)
                throw new ArchiveConnectionConflictException();
            source = db.Add(new NamedArchiveSource { WorkspaceId = workspace, OwnerId = user, Id = id }).Entity;
        }
        source.Name = name;
        source.NormalizedName = normalized;

        var targets = chats.ToHashSet();
        foreach (var group in chats.GroupBy(chat => chat.Account))
        {
            var account = new TelegramAccountId(group.Key);
            var peers = group.Select(chat => new PeerId(chat.Chat)).ToArray();
            if (AuthorizedArchivePeers(db, workspace, user).Count(row => row.AccountId == account && peers.Contains(row.Id)) != peers.Length)
                throw MissingTarget();
        }
        foreach (var existing in db.InWorkspace<ArchiveSourceChat>(workspace).Where(row => row.OwnerId == user && row.SourceId == id))
            if (!targets.Remove(new GrantedChat(existing.AccountId.Value, existing.PeerId.Value)))
                db.Remove(existing);
        foreach (var target in targets)
            db.Add(new ArchiveSourceChat { WorkspaceId = workspace, OwnerId = user, SourceId = id,
                AccountId = new(target.Account), PeerId = new(target.Chat) });
        Audit(db, workspace, null, user, revision.HasValue ? "archive-source-updated" : "archive-source-created", source.Revision, id);
        return new ArchiveSource(id, name, source.Revision, chats);
    });

    public ArchiveMcpToken? ReadArchiveMcpToken(string digest) => _database.Read(db =>
    {
        var owners = db.Set<WorkspaceMembership>();
        var settings = db.Set<ArchiveMcpSettings>().SingleOrDefault(row => row.TokenDigest == digest &&
            owners.Any(owner => owner.WorkspaceId == row.WorkspaceId && owner.UserId == row.OwnerId &&
                owner.Active && owner.Role == WorkspaceRole.Owner));
        return settings is null ? null : new ArchiveMcpToken(settings.TokenId, settings.WorkspaceId.Value, settings.OwnerId.Value);
    });

    public IReadOnlyList<ArchiveSourceSummary> DiscoverArchiveSources(ArchiveMcpToken token) => _database.ReadSnapshot(db =>
    {
        var workspace = WorkspaceKey(token.Workspace);
        var user = new ApplicationUserId(token.User);
        var settings = RequireMcpSettings(db, token, workspace, user);
        List<ArchiveSourceSummary> sources = settings.DefaultEnabled
            ? [new(ArchiveSourceId.Default.Value, ArchiveSourceId.DefaultName)] : [];
        sources.AddRange(NamedSources(db, workspace, user).OrderBy(row => row.NormalizedName)
            .Select(row => new ArchiveSourceSummary(row.Id, row.Name)));
        return sources;
    });

    public (ArchiveSourceIdentity Identity, WorkspaceAccess Access) ReadArchiveSourceAccess(ArchiveMcpToken token, ArchiveSourceId source) =>
        _database.ReadSnapshot(db =>
        {
            var workspace = WorkspaceKey(token.Workspace);
            var user = new ApplicationUserId(token.User);
            var settings = RequireMcpSettings(db, token, workspace, user);
            var identity = source == ArchiveSourceId.Default && settings.DefaultEnabled
                ? new ArchiveSourceIdentity(source, token, ArchiveSourceId.DefaultName, settings.DefaultRevision)
                : NamedSources(db, workspace, user).Where(row => row.Id == source.Value)
                    .Select(row => new ArchiveSourceIdentity(source, token, row.Name, row.Revision)).SingleOrDefault()
                    ?? throw MissingTarget();
            return (identity, new WorkspaceAccess(WorkspaceRole.Reader, identity.Revision, [])
                { Chats = SourceChatKeys(db, workspace, user, source).ToImmutableHashSet() });
        });

    public IReadOnlyList<ArchiveSourceChatSummary> ReadArchiveSourceChats(ArchiveSourceIdentity source, GrantedChat? after, int count) =>
        _database.Read(db =>
        {
            var workspace = WorkspaceKey(source.Workspace);
            var chats = SourcePeers(db, workspace, new(source.Owner), source.Source);
            if (after is { } cursor)
            {
                var account = new TelegramAccountId(cursor.Account);
                var peer = new PeerId(cursor.Chat);
                chats = chats.Where(row => row.AccountId > account || row.AccountId == account && row.Id > peer);
            }
            return (from chat in chats
                    join account in db.InWorkspace<TelegramAccount>(workspace) on chat.AccountId equals account.AccountId
                    orderby chat.AccountId, chat.Id
                    select new { chat.AccountId, chat.Id, chat.Name, AccountName = account.Name, chat.Kind })
                .Take(count).AsEnumerable().Select(row => new ArchiveSourceChatSummary(row.AccountId.Value, row.Id.Value,
                    row.Name, row.AccountName, (ReaderPeerKind)row.Kind)).ToArray();
        });

    public bool ReadKnownCaptureGap(AccountArchive scope) => _database.Read(db =>
        db.InAccount<AccountControl>(scope).Where(row => row.AccountId == new TelegramAccountId(scope.AccountId))
            .Select(row => row.HasKnownCaptureGap).Single());

    private static IQueryable<NamedArchiveSource> NamedSources(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user) =>
        db.InWorkspace<NamedArchiveSource>(workspace).Where(row => row.OwnerId == user);

    private static ArchiveMcpSettings? McpSettings(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user) =>
        db.InWorkspace<ArchiveMcpSettings>(workspace).SingleOrDefault(row => row.OwnerId == user);

    private static ArchiveMcpSettings GetOrCreateMcpSettings(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user) =>
        McpSettings(db, workspace, user) ?? db.Add(new ArchiveMcpSettings { WorkspaceId = workspace, OwnerId = user }).Entity;

    private static ArchiveMcpSettings RequireMcpSettings(ArchiveDbContext db, ArchiveMcpToken token, WorkspaceId workspace,
        ApplicationUserId user)
    {
        RequireWorkspaceOwner(db, workspace, user, null);
        return McpSettings(db, workspace, user) is { TokenDigest: not null } settings && settings.TokenId == token.Id
            ? settings : throw new ArchiveConnectionUnavailableException();
    }

    private static IQueryable<Peer> AuthorizedArchivePeers(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user)
    {
        var current = db.InWorkspace<CurrentConversation>(workspace);
        // MCP setup belongs to the workspace owner. Owner access uses the current account grants.
        var accounts = AccountGrants(db, workspace, user);
        return db.InWorkspace<Peer>(workspace).Where(peer => accounts.Any(grant => grant.AccountId == peer.AccountId) &&
            (peer.Selected || current.Any(row => row.AccountId == peer.AccountId && row.PeerId == peer.Id)));
    }

    private static IQueryable<Peer> SourcePeers(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user, ArchiveSourceId source)
    {
        var peers = AuthorizedArchivePeers(db, workspace, user);
        if (source == ArchiveSourceId.Default)
            return peers;
        var chats = db.InWorkspace<ArchiveSourceChat>(workspace).Where(row => row.OwnerId == user && row.SourceId == source.Value);
        return peers.Where(peer => chats.Any(chat => chat.AccountId == peer.AccountId && chat.PeerId == peer.Id));
    }

    private static IEnumerable<GrantedChat> SourceChatKeys(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId user,
        ArchiveSourceId source) => SourcePeers(db, workspace, user, source).OrderBy(row => row.AccountId).ThenBy(row => row.Id)
            .Select(row => new { row.AccountId, row.Id }).AsEnumerable().Select(row => new GrantedChat(row.AccountId.Value, row.Id.Value));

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
