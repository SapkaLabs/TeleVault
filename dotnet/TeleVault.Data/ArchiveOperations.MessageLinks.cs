using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    public Guid GetOrCreateReaderMessageLink(AccountArchive scope, ReaderAnchor anchor) => _database.Write(db =>
    {
        var peer = new PeerId(anchor.Chat);
        var source = new SourceMessageId(anchor.Message);
        var message = db.InAccount<Message>(scope)
            .SingleOrDefault(row => row.PeerId == peer && row.SourceId == source && row.Current != null) ?? throw MissingTarget();
        return message.ReaderLink ??= Guid.NewGuid();
    });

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
