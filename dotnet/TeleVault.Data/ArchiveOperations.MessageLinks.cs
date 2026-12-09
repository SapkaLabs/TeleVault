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
            var links = new Dictionary<ArchiveMessageReference, Guid>();
            foreach (var group in targets.Distinct().GroupBy(target => new GrantedChat(target.Account, target.Anchor.Chat)))
            {
                cancellation.ThrowIfCancellationRequested();
                var chat = group.Key;
                var peer = new PeerId(chat.Chat);
                var ids = group.Select(target => new SourceMessageId(target.Anchor.Message)).ToArray();
                var messages = db.InAccount<Message>(new(principal.Workspace, chat.Account))
                    .Where(row => row.PeerId == peer && ids.Contains(row.SourceId) && row.Current != null &&
                        permitted.Any(visible => visible.AccountId == row.AccountId && visible.Id == row.PeerId))
                    .ToArray();
                if (messages.Length != ids.Length)
                    throw MissingTarget();
                foreach (var message in messages)
                    links.Add(new(chat.Account, new(chat.Chat, message.SourceId.Value)), message.ReaderLink ??= Guid.NewGuid());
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
