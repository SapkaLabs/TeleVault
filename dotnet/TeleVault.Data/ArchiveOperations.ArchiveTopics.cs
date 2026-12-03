using System.Security.Cryptography;
using System.Text.Json;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private const int MaximumTopicsPerOwner = 100;
    private const int TopicPageSize = 16;

    public IReadOnlyList<ArchiveTopicSummary> ReadArchiveTopics(long workspace, long owner) => _database.ReadSnapshot(db =>
    {
        var topics = OwnedTopics(db, WorkspaceKey(workspace), new(owner));
        return topics.OrderBy(row => row.Name).ThenBy(row => row.Id).AsEnumerable().Select(TopicSummary).ToArray();
    });

    public ArchiveTopicSummary CreateArchiveTopic(long workspace, long owner, ArchiveTopicId id, string name, Guid[] connections) =>
        _database.Write(db =>
        {
            var workspaceId = WorkspaceKey(workspace);
            var ownerId = new ApplicationUserId(owner);
            if (OwnedTopics(db, workspaceId, ownerId).Count() >= MaximumTopicsPerOwner)
                throw new ArchiveTopicConflictException();
            var selected = connections.Select(connection =>
            {
                var source = ReadTopicGrant(db, workspaceId, ownerId, connection);
                return new TopicConnection(connection, source.Name);
            }).ToArray();
            db.Add(new ArchiveTopic
            {
                WorkspaceId = workspaceId, OwnerId = ownerId, Id = id.Value, Name = name,
                Connections = JsonSerializer.Serialize(selected),
            });
            return new ArchiveTopicSummary(id.Value, name, selected);
        });

    public void ForgetArchiveTopic(long workspace, long owner, ArchiveTopicId id) =>
        Write(db => db.Remove(RequireTopic(db, WorkspaceKey(workspace), new(owner), id)));

    public void RecordDeliveredTopicAnswer(long workspace, long owner, ArchiveTopicId id, Guid confirmation,
        TopicDelivery[] sources, CancellationToken cancellation) => Write(db =>
    {
        var workspaceId = WorkspaceKey(workspace);
        var ownerId = new ApplicationUserId(owner);
        var topic = RequireTopic(db, workspaceId, ownerId, id);
        var selected = TopicConnections(topic);
        var delivered = TopicDeliveries(topic);
        int confirmed = sources.Count(source => delivered.GetValueOrDefault(source.Checkpoint.Connection)?.Confirmation == confirmation);
        if (confirmed != 0)
        {
            if (confirmed != sources.Length)
                throw new ArchiveTopicConflictException();
            return;
        }
        var now = DateTimeOffset.UtcNow;
        foreach (var source in sources)
        {
            cancellation.ThrowIfCancellationRequested();
            var checkpoint = source.Checkpoint;
            if (!selected.Any(row => row.Id == checkpoint.Connection))
                throw MissingTarget();
            delivered.TryGetValue(checkpoint.Connection, out var previous);
            var grant = ReadTopicGrant(db, workspaceId, ownerId, checkpoint.Connection);
            if (previous?.Confirmation != checkpoint.PreviousDelivery || grant.Revision != checkpoint.GrantRevision ||
                grant.ScopeDigest != checkpoint.ScopeDigest)
                throw new ArchiveTopicConflictException();
            var rows = TopicObservations(db, workspaceId, grant.Reader);
            if (TopicClaimsWithSupport(db, workspaceId, rows, source.Claims, checkpoint.Through).Length != source.Claims.Length)
                throw MissingTarget();
            delivered[checkpoint.Connection] = new(checkpoint.Connection, confirmation, now, grant.Revision, grant.ScopeDigest,
                checkpoint.Through, source.Claims);
        }
        cancellation.ThrowIfCancellationRequested();
        topic.Delivered = JsonSerializer.Serialize(delivered.Values);
    });

    public TopicResumeSnapshot ReadArchiveTopic(ArchiveConnectionIdentity connection, long grantRevision, ArchiveTopicId id,
        TopicCheckpoint? continuation, CancellationToken cancellation) => _database.ReadViewer(db =>
    {
        var workspace = WorkspaceKey(connection.Workspace);
        var owner = new ApplicationUserId(connection.Owner);
        var topic = RequireTopic(db, workspace, owner, id);
        if (!TopicConnections(topic).Any(row => row.Id == connection.Id))
            throw MissingTarget();
        var grant = ReadTopicGrant(db, workspace, owner, connection.Id);
        if (grant.Revision != grantRevision || grant.Reader.Value != connection.Reader)
            throw new ArchiveConnectionUnavailableException();
        var prior = TopicDeliveries(topic).GetValueOrDefault(connection.Id);
        if (continuation is not null && (continuation.PreviousDelivery != prior?.Confirmation ||
            continuation.GrantRevision != grant.Revision || continuation.ScopeDigest != grant.ScopeDigest))
            throw new ArchiveTopicConflictException();

        var rows = TopicObservations(db, workspace, grant.Reader);
        long through = continuation?.Through ?? Math.Max(prior?.Through ?? 0,
            rows.OrderByDescending(row => row.Id).Select(row => row.Id).FirstOrDefault().Value);
        var claims = prior is null ? [] : TopicClaimsWithSupport(db, workspace, rows, prior.Claims, prior.Through);
        bool scopeChanged = prior is not null && (prior.GrantRevision != grant.Revision || prior.ScopeDigest != grant.ScopeDigest);
        bool incomplete = claims.Length != (prior?.Claims.Length ?? 0);
        var accounts = grant.Chats.Select(chat => new TelegramAccountId(chat.Account)).Distinct().ToArray();
        bool gap = db.InWorkspace<AccountControl>(workspace).Any(row => accounts.Contains(row.AccountId) && row.HasKnownCaptureGap);
        var changes = prior is null ? [] : ReadTopicObservations(rows, new(continuation?.After ?? prior.Through), new(through));
        var observations = changes.Take(TopicPageSize).ToArray();
        return new TopicResumeSnapshot(prior?.Confirmation, prior?.At, claims, incomplete,
            scopeChanged, prior is null || scopeChanged || incomplete, gap, grant.ScopeDigest, through,
            changes.Length > TopicPageSize ? observations[^1].Observation : null, observations);
    }, cancellation);

    public void AdmitArchiveTopicRead(ArchiveConnectionIdentity connection, ArchiveTopicId id, Guid? delivered) => _database.Read(db =>
    {
        var topic = db.InWorkspace<ArchiveTopic>(WorkspaceKey(connection.Workspace))
            .SingleOrDefault(row => row.OwnerId == new ApplicationUserId(connection.Owner) && row.Id == id.Value);
        if (topic is null || TopicDeliveries(topic).GetValueOrDefault(connection.Id)?.Confirmation != delivered)
            throw new ArchiveConnectionUnavailableException();
        return true;
    });

    private static IQueryable<ArchiveTopic> OwnedTopics(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId owner)
    {
        if (!db.InWorkspace<WorkspaceMembership>(workspace).Any(row =>
            row.UserId == owner && row.Active && row.Role == WorkspaceRole.Owner))
            throw MissingTarget();
        return db.InWorkspace<ArchiveTopic>(workspace).Where(row => row.OwnerId == owner);
    }

    private static ArchiveTopic RequireTopic(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId owner, ArchiveTopicId id) =>
        OwnedTopics(db, workspace, owner).SingleOrDefault(row => row.Id == id.Value) ?? throw MissingTarget();

    private static ArchiveTopicSummary TopicSummary(ArchiveTopic topic) => new(topic.Id, topic.Name, TopicConnections(topic));

    private static TopicConnection[] TopicConnections(ArchiveTopic topic) =>
        JsonSerializer.Deserialize<TopicConnection[]>(topic.Connections) ?? throw new InvalidDataException("Invalid archive topic.");

    private static Dictionary<Guid, SavedTopicDelivery> TopicDeliveries(ArchiveTopic topic) =>
        (JsonSerializer.Deserialize<SavedTopicDelivery[]>(topic.Delivered) ?? throw new InvalidDataException("Invalid delivered answer."))
        .ToDictionary(row => row.Connection);

    private static TopicGrant ReadTopicGrant(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId owner, Guid connection)
    {
        var readers = db.InWorkspace<WorkspaceMembership>(workspace);
        var grant = (from named in db.InWorkspace<ArchiveClientGrant>(workspace)
                     join reader in readers on named.ReaderId equals reader.UserId
                     where named.Id == connection && named.OwnerId == owner && reader.Active && reader.Role == WorkspaceRole.Reader
                     select new { named.Name, named.ReaderId, reader.Revision }).SingleOrDefault() ?? throw MissingTarget();
        var chats = db.InWorkspace<TelegramChatGrant>(workspace).Where(row => row.UserId == grant.ReaderId)
            .OrderBy(row => row.AccountId).ThenBy(row => row.PeerId)
            .Select(row => new GrantedChat(row.AccountId.Value, row.PeerId.Value)).ToArray();
        string digest = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(chats)));
        return new(grant.Name, grant.ReaderId, grant.Revision, chats, digest);
    }

    private static IQueryable<MessageObservationRow> TopicObservations(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId reader)
    {
        var chats = db.InWorkspace<TelegramChatGrant>(workspace).Where(row => row.UserId == reader);
        return db.InWorkspace<MessageObservationRow>(workspace).Where(row => row.Message.Current != null &&
            chats.Any(chat => chat.AccountId == row.AccountId && chat.PeerId == row.Message.PeerId));
    }

    private static TopicObservation[] ReadTopicObservations(IQueryable<MessageObservationRow> rows, ObservationId after,
        ObservationId through) =>
        rows.Where(row => row.Id > after && row.Id <= through).OrderBy(row => row.Id).Take(TopicPageSize + 1)
            .Select(row => new TopicObservation(row.AccountId.Value, row.Message.PeerId.Value, row.Message.SourceId.Value,
                row.Id.Value, row.Body == null ? null : row.Body.Substring(0, Math.Min(2_000, row.Body.Length)), row.Deleted,
                rows.Any(earlier => earlier.AccountId == row.AccountId && earlier.MessageId == row.MessageId && earlier.Id < row.Id),
                row.Batch.Origin, TopicResolution(row.Disposition), row.SentAt, row.EditedAt, row.Batch.ObservedAt)).ToArray();

    private static ReaderResolution TopicResolution(ObservationDisposition disposition) => disposition switch
    {
        ObservationDisposition.Historical => ReaderResolution.Historical,
        ObservationDisposition.Unresolved => ReaderResolution.Unresolved,
        _ => ReaderResolution.Confirmed,
    };

    private static TopicClaim[] TopicClaimsWithSupport(ArchiveDbContext db, WorkspaceId workspace,
        IQueryable<MessageObservationRow> rows, TopicClaim[] claims, long through)
    {
        if (claims.Length == 0)
            return [];
        var references = claims.SelectMany(claim => claim.Evidence).ToHashSet();
        var ids = references.Select(reference => new ObservationId(reference.Observation)).Distinct().ToArray();
        var ceiling = new ObservationId(through);
        var supported = rows.Where(row => ids.Contains(row.Id) && row.Id <= ceiling)
            .Select(row => new TopicEvidenceReference(row.AccountId.Value, row.Message.PeerId.Value,
                row.Message.SourceId.Value, row.Id.Value, null)).ToHashSet();
        var mediaIds = references.Where(row => row.MediaRevision.HasValue).Select(row => new MediaRevisionId(row.MediaRevision!.Value))
            .Distinct().ToArray();
        var originals = mediaIds.Length == 0 ? [] : db.InWorkspace<MediaRevision>(workspace).Where(row =>
                mediaIds.Contains(row.Id) && row.Acquisition != null && row.Acquisition.Phase == MediaRecoveryPhase.Available &&
                !row.Acquisition.Damaged)
            .Select(row => new { row.AccountId, row.Id, row.ObservationId }).ToArray();
        return claims.Where(claim => claim.Evidence.All(reference =>
            supported.Contains(reference with { MediaRevision = null }) &&
            (reference.MediaRevision is null || originals.Any(original => original.AccountId.Value == reference.Account &&
                original.ObservationId.Value == reference.Observation && original.Id.Value == reference.MediaRevision)))).ToArray();
    }

    private sealed record TopicGrant(string Name, ApplicationUserId Reader, long Revision, GrantedChat[] Chats, string ScopeDigest);
    private sealed record SavedTopicDelivery(Guid Connection, Guid Confirmation, DateTimeOffset At, long GrantRevision,
        string ScopeDigest, long Through, TopicClaim[] Claims);
}
