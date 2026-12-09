using System.Security.Cryptography;
using System.Text.Json;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class ArchiveTopics(IArchiveMetadata archive, ArchiveConnections connections)
{
    private const int MaximumSources = 8;
    private const int MaximumClaims = 6;
    private const int MaximumEvidence = 5;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly byte[] _checkpointKey = RandomNumberGenerator.GetBytes(32);

    internal IReadOnlyList<ArchiveTopicSummary> List(Principal owner) =>
        AccessAdmission.InWorkspace(owner, owner.Workspace, () => archive.ReadArchiveTopics(owner),
            WorkspaceRole.Owner);

    internal ArchiveTopicSummary Create(Principal owner, string name, Guid[] connections) =>
        AccessAdmission.InWorkspace(owner, owner.Workspace, () =>
        {
            name = name.Trim();
            if (name.Length is < 1 or > 100 || name.Any(char.IsControl) || connections.Length is < 1 or > MaximumSources ||
                connections.Contains(Guid.Empty) || connections.Distinct().Count() != connections.Length)
                throw new ArgumentException("Choose a topic name and up to eight distinct named connections.");
            return archive.CreateArchiveTopic(owner, new(Guid.NewGuid()), name, connections);
        }, WorkspaceRole.Owner);

    internal void Forget(Principal owner, Guid topic) =>
        AccessAdmission.InWorkspace(owner, owner.Workspace, () =>
        {
            connections.RevokeTopicAfter(owner, new(topic), () => archive.ForgetArchiveTopic(owner, new(topic)));
            return true;
        }, WorkspaceRole.Owner);

    internal void RecordDelivered(Principal owner, Guid topic, Guid? confirmation, TopicDeliveryInput[] sources,
        CancellationToken cancellation = default) => AccessAdmission.InWorkspace(owner, owner.Workspace, () =>
    {
        if (confirmation == Guid.Empty || sources.Length is < 1 or > MaximumSources)
            throw new ArgumentException("Provide an explicit confirmation and at least one completed source.");
        if (sources.Any(source => source is null || source.Claims.Length > MaximumClaims || source.Claims.Any(InvalidClaim) ||
            source.Checkpoint.Length is < 1 or > 768))
            throw new ArgumentException("Provide short claims with their exact archive evidence.");
        byte[] requestHash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(sources));
        string requestDigest = Convert.ToHexStringLower(requestHash);
        var receipt = confirmation ?? new Guid(requestHash.AsSpan(0, 16));
        if (archive.HasArchiveTopicConfirmation(owner, new(topic), receipt, requestDigest))
            return true;
        var delivered = sources.Select(source =>
        {
            var checkpoint = Unprotect(source.Checkpoint);
            if (checkpoint.Position.Topic != topic || checkpoint.After is not null)
                throw new ArgumentException("Use a completed checkpoint for this topic.");
            return new TopicDelivery(checkpoint.Position, source.Claims);
        }).ToArray();
        if (delivered.Select(source => source.Checkpoint.Connection).Distinct().Count() != delivered.Length)
            throw new ArgumentException("Confirm each connection once.");
        archive.RecordDeliveredTopicAnswer(owner, new(topic), receipt, requestDigest, delivered, cancellation);
        return true;
    }, WorkspaceRole.Owner);

    internal (TopicResumeSnapshot Page, string Position) Resume(Principal principal, ArchiveSourceIdentity connection, long revision, Guid topic,
        string? cursor, CancellationToken cancellation)
    {
        var continuation = cursor is null ? null : Unprotect(cursor);
        if (continuation is not null && (continuation.Position.Topic != topic || continuation.Position.Connection != connection.Id ||
            continuation.After is null))
            throw new ArgumentException("Use a continuation for this topic and connection.");
        var page = AccessAdmission.InWorkspace(principal, principal.Workspace, () =>
            archive.ReadArchiveTopic(principal, connection, revision, new(topic), continuation, cancellation));
        return (page, Protect(new(new(topic, connection.Id, connection.Token.Id, page.PreviousDelivery,
            revision, page.ScopeDigest, page.Through), page.NextAfter)));
    }

    internal void AdmitResume(Principal principal, ArchiveSourceIdentity connection, long revision, Guid topic, TopicResumeSnapshot page)
    {
        try { archive.AdmitArchiveTopicRead(principal, connection, revision, new(topic), page); }
        catch (KeyNotFoundException) { throw new ArchiveConnectionUnavailableException(); }
    }

    private static bool InvalidClaim(TopicClaim claim) =>
        claim is null || string.IsNullOrWhiteSpace(claim.Text) || claim.Text.Length > 320 || claim.Text.Any(char.IsControl) ||
        claim.Evidence.Length is < 1 or > MaximumEvidence || claim.Evidence.Any(reference =>
            reference is null || reference.Account <= 0 || reference.Chat <= 0 || reference.Message <= 0 ||
            reference.Observation <= 0 || reference.MediaRevision is <= 0);

    // Prepared reads expire on worker restart. Delivered answers are stored independently in the archive.
    private string Protect(TopicCheckpoint checkpoint)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(checkpoint);
        var token = new byte[NonceSize + TagSize + json.Length];
        var nonce = token.AsSpan(0, NonceSize);
        var tag = token.AsSpan(NonceSize, TagSize);
        RandomNumberGenerator.Fill(nonce);
        using var cipher = new AesGcm(_checkpointKey, TagSize);
        cipher.Encrypt(nonce, json, token.AsSpan(NonceSize + TagSize), tag);
        return Convert.ToBase64String(token);
    }

    private TopicCheckpoint Unprotect(string position)
    {
        try
        {
            if (position.Length > 768)
                throw new ArgumentException("Invalid topic checkpoint.");
            var token = Convert.FromBase64String(position);
            if (token.Length <= NonceSize + TagSize)
                throw new ArgumentException("Invalid topic checkpoint.");
            var json = new byte[token.Length - NonceSize - TagSize];
            using var cipher = new AesGcm(_checkpointKey, TagSize);
            cipher.Decrypt(token.AsSpan(0, NonceSize), token.AsSpan(NonceSize + TagSize), token.AsSpan(NonceSize, TagSize), json);
            return JsonSerializer.Deserialize<TopicCheckpoint>(json) ?? throw new ArgumentException("Invalid topic checkpoint.");
        }
        catch (Exception error) when (error is FormatException or CryptographicException or JsonException)
        {
            throw new ArgumentException("Invalid or expired topic checkpoint.", error);
        }
    }
}
