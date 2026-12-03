using System.Security.Cryptography;
using System.Text.Json;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed partial class ArchiveOperations
{
    private const int MaximumTopicsPerOwner = 100;
    private const int TopicPageSize = 16;
    private const int MaximumRecentConfirmations = 64;

    public IReadOnlyList<ArchiveTopicSummary> ReadArchiveTopics(Principal owner) => _database.ReadSnapshot(db =>
    {
        var topics = OwnedTopics(db, WorkspaceKey(owner.Workspace), new(owner.ApplicationUser), owner.MembershipRevision);
        return topics.OrderBy(row => row.Name).ThenBy(row => row.Id).AsEnumerable().Select(TopicSummary).ToArray();
    });

    public ArchiveTopicSummary CreateArchiveTopic(Principal owner, ArchiveTopicId id, string name, Guid[] connections) =>
        _database.Write(db =>
        {
            var workspaceId = WorkspaceKey(owner.Workspace);
            var ownerId = new ApplicationUserId(owner.ApplicationUser);
            if (OwnedTopics(db, workspaceId, ownerId, owner.MembershipRevision).Count() >= MaximumTopicsPerOwner)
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

    public void ForgetArchiveTopic(Principal owner, ArchiveTopicId id) =>
        Write(db => db.Remove(RequireTopic(db, WorkspaceKey(owner.Workspace), new(owner.ApplicationUser), id, owner.MembershipRevision)));

    public bool HasArchiveTopicConfirmation(Principal owner, ArchiveTopicId id, Guid confirmation, string requestDigest) =>
        _database.ReadSnapshot(db =>
        {
            var topic = RequireTopic(db, WorkspaceKey(owner.Workspace), new(owner.ApplicationUser), id, owner.MembershipRevision);
            return AlreadyConfirmed(topic, TopicConfirmations(topic), confirmation, requestDigest);
        });

    public void RecordDeliveredTopicAnswer(Principal owner, ArchiveTopicId id, Guid confirmation, string requestDigest,
        TopicDelivery[] sources, CancellationToken cancellation) => Write(db =>
    {
        var workspaceId = WorkspaceKey(owner.Workspace);
        var ownerId = new ApplicationUserId(owner.ApplicationUser);
        var topic = RequireTopic(db, workspaceId, ownerId, id, owner.MembershipRevision);
        var confirmations = TopicConfirmations(topic);
        if (AlreadyConfirmed(topic, confirmations, confirmation, requestDigest))
            return;
        var selected = TopicConnections(topic);
        var delivered = TopicDeliveries(topic);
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
        topic.Confirmations = JsonSerializer.Serialize(confirmations.Append(new SavedTopicConfirmation(confirmation, requestDigest))
            .TakeLast(MaximumRecentConfirmations).ToArray());
    });

    public TopicResumeSnapshot ReadArchiveTopic(Principal principal, ArchiveConnectionIdentity connection, long grantRevision, ArchiveTopicId id,
        TopicCheckpoint? continuation, CancellationToken cancellation) => _database.ReadViewer(db =>
    {
        if (principal.Workspace != connection.Workspace || principal.ApplicationUser != connection.Reader)
            throw new ArchiveConnectionUnavailableException();
        var workspace = WorkspaceKey(principal.Workspace);
        var owner = new ApplicationUserId(connection.Owner);
        var topic = RequireTopic(db, workspace, owner, id);
        if (!TopicConnections(topic).Any(row => row.Id == connection.Id))
            throw MissingTarget();
        var grant = ReadTopicGrant(db, workspace, owner, connection.Id);
        if (grant.Revision != grantRevision || grant.Reader.Value != connection.Reader)
            throw new ArchiveConnectionUnavailableException();
        var prior = TopicDeliveries(topic).GetValueOrDefault(connection.Id);
        if (continuation is not null && (continuation.Position.PreviousDelivery != prior?.Confirmation ||
            continuation.Position.GrantRevision != grant.Revision || continuation.Position.ScopeDigest != grant.ScopeDigest))
            throw new ArchiveTopicConflictException();

        var rows = TopicObservations(db, workspace, grant.Reader);
        long through = continuation?.Position.Through ?? Math.Max(prior?.Through ?? 0,
            rows.OrderByDescending(row => row.Id).Select(row => row.Id).FirstOrDefault().Value);
        var claims = prior is null ? [] : TopicClaimsWithSupport(db, workspace, rows, prior.Claims, prior.Through);
        bool scopeChanged = prior is not null && prior.ScopeDigest != grant.ScopeDigest;
        bool incomplete = prior is { EvidenceErased: true } || claims.Length != (prior?.Claims.Length ?? 0);
        var accounts = grant.Chats.Select(chat => new TelegramAccountId(chat.Account)).Distinct().ToArray();
        bool gap = db.InWorkspace<AccountControl>(workspace).Any(row => accounts.Contains(row.AccountId) && row.HasKnownCaptureGap);
        long start = continuation?.After ?? (scopeChanged ? 0 : prior?.Through ?? 0);
        var changes = ReadTopicObservations(rows, new(start), new(through));
        var observations = changes.Take(TopicPageSize).ToArray();
        return new TopicResumeSnapshot(prior?.Confirmation, prior?.At, claims, incomplete,
            scopeChanged, prior is null || scopeChanged || incomplete, gap, grant.ScopeDigest, through,
            changes.Length > TopicPageSize ? observations[^1].Observation : null, observations);
    }, cancellation);

    public void AdmitArchiveTopicRead(Principal principal, ArchiveConnectionIdentity connection, long grantRevision, ArchiveTopicId id,
        TopicResumeSnapshot page) =>
        _database.ReadSnapshot(db =>
    {
        if (principal.Workspace != connection.Workspace || principal.ApplicationUser != connection.Reader)
            throw new ArchiveConnectionUnavailableException();
        var workspace = WorkspaceKey(principal.Workspace);
        var owner = new ApplicationUserId(connection.Owner);
        var topic = RequireTopic(db, workspace, owner, id);
        var grant = ReadTopicGrant(db, workspace, owner, connection.Id);
        if (grant.Revision != grantRevision || grant.Reader.Value != principal.ApplicationUser || grant.ScopeDigest != page.ScopeDigest ||
            !TopicConnections(topic).Any(source => source.Id == connection.Id))
            throw new ArchiveConnectionUnavailableException();
        var prior = TopicDeliveries(topic).GetValueOrDefault(connection.Id);
        var rows = TopicObservations(db, workspace, grant.Reader);
        var observations = page.Observations.Select(row => new ObservationId(row.Observation)).ToArray();
        if (prior?.Confirmation != page.PreviousDelivery ||
            page.PriorClaims.Count > 0 && (prior is null || TopicClaimsWithSupport(db, workspace,
                rows, page.PriorClaims.ToArray(), prior.Through).Length != page.PriorClaims.Count) ||
            observations.Length > 0 && rows.Count(row => observations.Contains(row.Id)) != observations.Length)
            throw new ArchiveConnectionUnavailableException();
        return true;
    });

    private static IQueryable<ArchiveTopic> OwnedTopics(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId owner, long? revision)
    {
        var memberships = db.InWorkspace<WorkspaceMembership>(workspace)
            .Where(row => row.UserId == owner && row.Active && row.Role == WorkspaceRole.Owner);
        if (revision is { } expected)
            memberships = memberships.Where(row => row.Revision == expected);
        if (!memberships.Any())
            throw MissingTarget();
        return db.InWorkspace<ArchiveTopic>(workspace).Where(row => row.OwnerId == owner);
    }

    private static ArchiveTopic RequireTopic(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId owner, ArchiveTopicId id,
        long? revision = null) =>
        OwnedTopics(db, workspace, owner, revision).SingleOrDefault(row => row.Id == id.Value) ?? throw MissingTarget();

    private static ArchiveTopicSummary TopicSummary(ArchiveTopic topic) => new(topic.Id, topic.Name, TopicConnections(topic));

    private static TopicConnection[] TopicConnections(ArchiveTopic topic) =>
        JsonSerializer.Deserialize<TopicConnection[]>(topic.Connections) ?? throw new InvalidDataException("Invalid archive topic.");

    private static Dictionary<Guid, SavedTopicDelivery> TopicDeliveries(ArchiveTopic topic) =>
        (JsonSerializer.Deserialize<SavedTopicDelivery[]>(topic.Delivered) ?? throw new InvalidDataException("Invalid delivered answer."))
        .ToDictionary(row => row.Connection);

    private static SavedTopicConfirmation[] TopicConfirmations(ArchiveTopic topic) =>
        JsonSerializer.Deserialize<SavedTopicConfirmation[]>(topic.Confirmations) ??
        throw new InvalidDataException("Invalid topic confirmation history.");

    private static bool AlreadyConfirmed(ArchiveTopic topic, SavedTopicConfirmation[] confirmations, Guid id, string digest)
    {
        if (confirmations.SingleOrDefault(item => item.Id == id) is { } prior)
            return prior.Digest == digest ? true : throw new ArchiveTopicConflictException();
        if (TopicDeliveries(topic).Values.Any(delivery => delivery.Confirmation == id))
            throw new ArchiveTopicConflictException();
        return false;
    }

    private static TopicGrant ReadTopicGrant(ArchiveDbContext db, WorkspaceId workspace, ApplicationUserId owner, Guid connection)
    {
        var readers = db.InWorkspace<WorkspaceMembership>(workspace);
        var grant = (from named in db.InWorkspace<ArchiveClientGrant>(workspace)
                     join reader in readers on named.ReaderId equals reader.UserId
                     where named.Id == connection && named.OwnerId == owner && reader.Active && reader.Role == WorkspaceRole.Reader
                     select new { named.Name, named.ReaderId, reader.Revision }).SingleOrDefault() ?? throw MissingTarget();
        if (AccountGrants(db, workspace, grant.ReaderId).Any())
            throw MissingTarget();
        var chats = ChatGrants(db, workspace, grant.ReaderId)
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
            .Select(row => new
            {
                row.AccountId, row.Message.PeerId, row.Message.SourceId, row.Id, row.Body, row.Deleted,
                PreviouslyObserved = rows.Any(earlier => earlier.AccountId == row.AccountId && earlier.MessageId == row.MessageId && earlier.Id < row.Id),
                row.Batch.Origin, row.Disposition, row.SentAt, row.EditedAt, row.Batch.ObservedAt,
            }).AsEnumerable().Select(row => new TopicObservation(row.AccountId.Value, row.PeerId.Value, row.SourceId.Value, row.Id.Value,
                row.Body is { Length: > 2_000 } body ? body[..(char.IsHighSurrogate(body[1_999]) ? 1_999 : 2_000)] : row.Body,
                row.Deleted, row.PreviouslyObserved, row.Origin, TopicResolution(row.Disposition), row.SentAt, row.EditedAt, row.ObservedAt)).ToArray();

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
        string ScopeDigest, long Through, TopicClaim[] Claims, bool EvidenceErased = false);
    private sealed record SavedTopicConfirmation(Guid Id, string Digest);

    private static void EraseTopicEvidence(ArchiveDbContext db, AccountArchive scope)
    {
        var topics = db.InWorkspace<ArchiveTopic>(WorkspaceKey(scope.WorkspaceId)).Where(row => row.Delivered != "[]");
        foreach (var topic in topics)
        {
            var current = TopicDeliveries(topic);
            var retained = current.Values.Select(delivery =>
            {
                var claims = delivery.Claims.Where(claim => claim.Evidence.All(reference => reference.Account != scope.AccountId)).ToArray();
                return claims.Length == delivery.Claims.Length ? delivery : delivery with { Claims = claims, EvidenceErased = true };
            }).ToArray();
            if (retained.Any(delivery => !ReferenceEquals(delivery, current[delivery.Connection])))
                topic.Delivered = JsonSerializer.Serialize(retained);
        }
    }
}
