using TeleVault.Worker.Storage;
using TeleVault.Contracts;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public Guid GetOrCreateReaderMessageLink(AccountArchive scope, ReaderAnchor anchor) =>
        _database.Write(db => GetOrCreateReaderMessageLink(db, scope, anchor));

    public IReadOnlyDictionary<ArchiveMessageReference, Guid> GetOrCreateReaderMessageLinks(Principal principal,
        IReadOnlyList<ArchiveMessageReference> targets, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return _database.Write(db =>
        {
            var key = WorkspaceKey(principal.Workspace);
            var permitted = VisiblePeers(db, key, new(principal.ApplicationUser), db.InWorkspace<Peer>(key));
            foreach (var chat in targets.Select(target => new GrantedChat(target.Account, target.Anchor.Chat)).Distinct())
            {
                cancellation.ThrowIfCancellationRequested();
                if (!permitted.Any(peer => peer.AccountId == new TelegramAccountId(chat.Account) && peer.Id == new PeerId(chat.Chat)))
                    throw MissingTarget();
            }
            var links = new Dictionary<ArchiveMessageReference, Guid>();
            foreach (var target in targets.Distinct())
            {
                cancellation.ThrowIfCancellationRequested();
                links.Add(target, GetOrCreateReaderMessageLink(db, new(principal.Workspace, target.Account), target.Anchor));
            }
            return links;
        });
    }

    private static Guid GetOrCreateReaderMessageLink(ArchiveDbContext db, AccountArchive scope, ReaderAnchor anchor)
    {
        var peer = new PeerId(anchor.Chat);
        var source = new SourceMessageId(anchor.Message);
        var message = db.InAccount<Message>(scope)
            .SingleOrDefault(row => row.PeerId == peer && row.SourceId == source && row.Current != null) ?? throw MissingTarget();
        return message.ReaderLink ??= Guid.NewGuid();
    }

    public ReaderArchivedLinkTarget ResolveReaderMessageLink(long workspace, long applicationUser, Guid handle) => _database.Read(db =>
    {
        var workspaceKey = WorkspaceKey(workspace);
        var peers = VisiblePeers(db, workspaceKey, new(applicationUser), db.InWorkspace<Peer>(workspaceKey));
        var message = db.InWorkspace<Message>(workspaceKey)
            .Where(row => row.ReaderLink == handle && row.Current != null &&
                peers.Any(peer => peer.AccountId == row.AccountId && peer.Id == row.PeerId))
            .Select(row => new { row.AccountId, row.PeerId, row.SourceId, row.Current!.TopicId }).SingleOrDefault() ?? throw MissingTarget();
        var scope = new AccountArchive(workspace, message.AccountId.Value);
        int? topic = message.TopicId;
        if (topic is null && ReaderForums(db, scope).Any(forum => forum.Id == message.PeerId))
            topic = CapturedForumTopic.GeneralId;
        return new ReaderArchivedLinkTarget(scope.AccountId, message.PeerId.Value, message.SourceId.Value, topic);
    });
}
