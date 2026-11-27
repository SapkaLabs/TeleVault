using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

/// <summary>Serves scoped Viewer queries from short archive snapshots and caches current chat metadata.</summary>
internal sealed class ArchiveQueryService(IArchiveMetadata archive)
{
    private const int Capacity = 128;
    private readonly Lock _gate = new();
    private readonly Dictionary<ChatMetadataKey, ReaderPeerInfo> _chatMetadata = [];
    private long _revision = -1;

    internal ReaderPeerInfo PeerInformation(Principal principal, AccountArchive scope, long chat, long? message, int? topic,
        CancellationToken cancellation) => InScope(principal, scope, chat, cancellation, () =>
    {
        var key = new ChatMetadataKey(scope, principal.ApplicationUser, chat, message, topic);
        long revision = archive.QueryRevision;
        lock (_gate)
        {
            if (_revision == revision && _chatMetadata.TryGetValue(key, out var cached))
                return cached;
        }

        var result = archive.ReadPeerInformation(scope, chat, message, topic, principal.ApplicationUser, cancellation);
        lock (_gate)
        {
            if (revision == archive.QueryRevision && revision % 2 == 0)
            {
                if (_revision != revision)
                {
                    _chatMetadata.Clear();
                    _revision = revision;
                }
                if (_chatMetadata.Count >= Capacity)
                    _chatMetadata.Remove(_chatMetadata.Keys.First());
                _chatMetadata[key] = result;
            }
        }
        return result;
    });

    internal ReaderGroupProfiles GroupProfiles(Principal principal, AccountArchive scope, long chat, long? after,
        CancellationToken cancellation) => InScope(principal, scope, chat, cancellation,
            () => archive.ReadGroupProfiles(scope, chat, after, principal.ApplicationUser, cancellation));

    internal ReaderGroupProfileProgress GroupProfileProgress(Principal principal, AccountArchive scope, long chat,
        CancellationToken cancellation) => InScope(principal, scope, chat, cancellation,
            () => archive.ReadGroupProfileProgress(scope, chat, principal.ApplicationUser, cancellation));

    internal ReaderGroupProfileHistory GroupProfileHistory(Principal principal, AccountArchive scope, long chat, long user,
        long? before, CancellationToken cancellation) => InScope(principal, scope, chat, cancellation,
            () => archive.ReadGroupProfileHistory(scope, chat, user, before, principal.ApplicationUser, cancellation));

    internal ReaderMessageInformation MessageInformation(Principal principal, AccountArchive scope, ReaderAnchor anchor,
        CancellationToken cancellation) => InScope(principal, scope, anchor.Chat, cancellation,
            () => archive.ReadMessageInformation(scope, anchor, principal.ApplicationUser, cancellation));

    internal byte[] CompressedCopy(Principal principal, AccountArchive scope, ReaderAnchor anchor, MediaRevisionId revision,
        CancellationToken cancellation) => InScope(principal, scope, anchor.Chat, cancellation,
            () => archive.ReadCompressedCopy(scope, anchor, revision, principal.ApplicationUser, cancellation), originalBytes: true);

    internal ReaderSearchResult Search(Principal principal, AccountArchive scope, ReaderSearchQuery query,
        CancellationToken cancellation) => InScope(principal, scope, query.Chat, cancellation,
            () => archive.SearchReader(scope, query, principal.ApplicationUser, cancellation));

    private static T InScope<T>(Principal principal, AccountArchive scope, long? chat, CancellationToken cancellation, Func<T> read, bool originalBytes = false)
    {
        cancellation.ThrowIfCancellationRequested();
        Admit(() => true);
        var result = read();
        cancellation.ThrowIfCancellationRequested();
        return Admit(() => result);

        TValue Admit<TValue>(Func<TValue> operation)
        {
            if (originalBytes)
                return AccessAdmission.InAccount(principal, scope, operation, WorkspaceRole.Operator);
            return chat is { } selected
                ? AccessAdmission.InChat(principal, scope, selected, operation)
                : AccessAdmission.InVisibleAccount(principal, scope, operation);
        }
    }

    private readonly record struct ChatMetadataKey(AccountArchive Scope, long ApplicationUser, long Chat, long? Message, int? Topic);
}
