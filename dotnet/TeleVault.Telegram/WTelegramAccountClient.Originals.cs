using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal sealed partial class WTelegramAccountClient
{
    private const long LargeOriginalBytes = 20L * 1024 * 1024;
    private readonly ConcurrentDictionary<(int DataCenter, bool Large), SemaphoreSlim> _originalQueues = new();
    private readonly SemaphoreSlim _originalConfigLoad = new(1, 1);
    private OriginalQueueLimits? _originalQueueLimits;
    private readonly Lock _originalWait = new();
    private DateTimeOffset _originalRetryAt;
    private DiagnosticPhase _originalRetryPhase;
    private DateTimeOffset _originalAccountRetryAt;
    private DiagnosticPhase _originalAccountRetryPhase;

    public async Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset)
    {
        if (offset < 0 || offset % MediaChunk.MaximumLength != 0 || request.Length is { } length && offset > length)
            throw new InvalidDataException("Invalid Telegram original transfer position.");

        var encrypted = request.ProtectedReference;
        var original = ReadOriginalLocation(encrypted);
        if (request.Kind == CapturedMediaKind.CustomEmoji)
        {
            if (offset != 0 || original.Location is not InputDocument emoji || emoji.id != request.SourceId)
                throw new TelegramOriginalReferenceInvalidException();
            return await DownloadEmojiAsync(emoji.id, encrypted);
        }
        if (original.Location is InputDocument)
            throw new TelegramOriginalReferenceInvalidException();
        var downloaded = await DownloadScopedChunkAsync(request, original, offset);
        if (downloaded.Bytes is null)
        {
            var probe = _chatReadProbes.GetOrAdd(request.Peer, _ => new());
            long refresh = probe.BeginRequest();
            try { encrypted = await RefreshOriginalAsync(request, original, probe, refresh); }
            catch (TelegramOriginalChatAccessDeniedException)
            {
                probe.Observe(refresh, TelegramChatReadAccess.Denied);
                throw;
            }
            original = ReadOriginalLocation(encrypted);
            downloaded = await DownloadScopedChunkAsync(request, original, offset);
        }

        byte[] bytes = downloaded.Bytes ?? throw new TelegramOriginalAmbiguousException();
        if (bytes.Length > MediaChunk.MaximumLength || request.Length is { } expected &&
            bytes.Length != Math.Min(MediaChunk.MaximumLength, expected - offset))
            throw new TelegramOriginalAmbiguousException();
        if (original.Location is InputFileLocationBase && downloaded.DataCenter != original.DataCenter)
        {
            encrypted = _session.ProtectCaptureRecord(TelegramCaptureSecret.OriginalReference,
                TelegramObservationMapper.Encode(original.Location, downloaded.DataCenter));
            _diagnostics?.Write(new(DiagnosticLevel.Debug, DiagnosticComponent.Media, DiagnosticEvent.OriginalFileRedirected,
                Outcome: DiagnosticOutcome.Complete, RpcCode: 303, RpcReason: TelegramRpcReason.FileMigration,
                Phase: DiagnosticPhase.FileRequest));
        }
        bool complete = request.Length is { } size ? offset + bytes.Length == size : bytes.Length < MediaChunk.MaximumLength;
        return new TelegramOriginalChunk(bytes, complete, encrypted);
    }

    private async Task<(byte[]? Bytes, int DataCenter)> DownloadScopedChunkAsync(
        TelegramOriginalRequest request, TelegramOriginalLocation original, long offset)
    {
        var probe = _chatReadProbes.GetOrAdd(request.Peer, _ => new());
        long started = probe.BeginRequest();
        try { return await DownloadChunkAsync(original, offset, request.Length); }
        catch (OriginalChatAccessProbeRequiredException)
        {
            // Upload denial can refer to membership even when a public chat remains readable.
            probe.InvalidateEvidenceThrough(started);
            var access = await RefreshChatReadAccessAsync(request.Peer, request.ProtectedPeers);
            throw FileAccessFailure(access);
        }
    }

    internal static Exception FileAccessFailure(TelegramChatReadAccess observed) => observed switch
    {
        TelegramChatReadAccess.Denied => new TelegramOriginalChatAccessDeniedException(),
        TelegramChatReadAccess.Unknown => new TelegramOriginalChatAccessUnconfirmedException(),
        _ => new TelegramOriginalAmbiguousException(),
    };

    private async Task<TelegramOriginalChunk> DownloadEmojiAsync(long id, ImmutableArray<byte> reference)
    {
        var documents = await RefreshOriginalSourceAsync(() => _client.Messages_GetCustomEmojiDocuments([id]));
        var matching = documents.OfType<Document>().Where(document => document.id == id).Take(2).ToArray();
        if (matching is not [{ dc_id: > 0, size: > 0 and <= CapturedEmojiOriginal.MaximumBytes } document] ||
            document.attributes?.OfType<DocumentAttributeCustomEmoji>().FirstOrDefault() is not { } classification)
            throw new TelegramOriginalAmbiguousException();
        byte[]? bytes;
        try { (bytes, _) = await DownloadChunkAsync(TelegramOriginalLocation.ForDocument(document), 0, document.size); }
        catch (OriginalChatAccessProbeRequiredException) { throw new TelegramOriginalAmbiguousException(); }
        if (bytes is null || bytes.Length != document.size)
            throw new TelegramOriginalAmbiguousException();
        bool recognized = (document.mime_type, OriginalPreviewTypes.FromPrefix(bytes)) switch
        {
            ("image/webp", OriginalPreviewType.Webp) or ("image/png", OriginalPreviewType.Png) or
            ("video/webm", OriginalPreviewType.Webm) => true,
            ("application/x-tgsticker", null) => bytes is [0x1f, 0x8b, 8, ..],
            _ => false,
        };
        if (!recognized)
            throw new TelegramOriginalAmbiguousException();
        string? alt = classification.alt is { Length: > 0 and <= 32 } value && !value.Any(char.IsControl) ? value : null;
        return new(bytes, true, reference, alt);
    }

    private Task<(byte[]? Bytes, int DataCenter)> DownloadChunkAsync(TelegramOriginalLocation original, long offset, long? length) =>
        ReadOriginalRpcAsync(async () =>
        {
            if (original.Location is InputFileLocationBase)
                return await ReadFileWithMigrationAsync(original.DataCenter,
                    dc => DownloadChunkAtCenterAsync(original, dc, offset, length));
            int webCenter = _client.TLConfig.webfile_dc_id;
            return (await DownloadChunkAtCenterAsync(original, webCenter, offset, length), webCenter);
        }, DiagnosticPhase.FileRequest);

    internal static async Task<(byte[]? Bytes, int DataCenter)> ReadFileWithMigrationAsync(int dataCenter, Func<int, Task<byte[]?>> read)
    {
        try { return (await read(dataCenter), dataCenter); }
        catch (RpcException error) when (error.Code == 303 && error.Message == "FILE_MIGRATE_X" &&
            error.X > 0 && error.X != dataCenter)
        {
            return (await read(error.X), error.X);
        }
    }

    private async Task<byte[]?> DownloadChunkAtCenterAsync(TelegramOriginalLocation original, int dc, long offset, long? length)
    {
        if (dc <= 0)
            throw new TelegramOriginalReferenceInvalidException();
        bool large = length is null or >= LargeOriginalBytes;
        var limits = await ReadOriginalLimitsAsync();
        var queue = _originalQueues.GetOrAdd((dc, large),
            key => new SemaphoreSlim(key.Large ? limits.Large : limits.Small));
        await queue.WaitAsync();
        try
        {
            CheckOriginalWait();
            if (original.Location is InputFileLocationBase location)
            {
                var transport = await ReadOriginalRpcAsync(() => _client.GetClientForDC(-dc), DiagnosticPhase.MediaDataCenter);
                transport.FloodRetryThreshold = 0;
                CheckOriginalWait();
                var response = await transport.Upload_GetFile(location, offset, MediaChunk.MaximumLength, cdn_supported: false);
                return response is Upload_File { bytes: { } bytes } ? bytes : throw new TelegramOriginalAmbiguousException();
            }

            var web = (InputWebFileLocationBase)original.Location;
            int webOffset = TelegramOriginalLocation.WebFileOffset(offset, length);
            var proxy = await ReadOriginalRpcAsync(() => _client.GetClientForDC(dc), DiagnosticPhase.MediaDataCenter);
            proxy.FloodRetryThreshold = 0;
            CheckOriginalWait();
            var returned = await proxy.Upload_GetWebFile(web, webOffset, MediaChunk.MaximumLength);
            if (returned is null || length is { } expected && returned.size != expected)
                throw new TelegramOriginalAmbiguousException();
            if (web is InputWebFileGeoPointLocation &&
                (offset != 0 || returned.bytes is not { Length: > 0 and < MediaChunk.MaximumLength } map ||
                 returned.size != map.Length || OriginalPreviewTypes.FromPrefix(map) is not
                     (OriginalPreviewType.Jpeg or OriginalPreviewType.Png or OriginalPreviewType.Webp)))
                throw new TelegramOriginalAmbiguousException();
            return returned.bytes ?? throw new TelegramOriginalAmbiguousException();
        }
        catch (RpcException error) when (error.Message is
            "FILE_REFERENCE_EXPIRED" or "FILEREF_UPGRADE_NEEDED" or "FILE_REFERENCE_INVALID" or "FILE_REFERENCE_EMPTY")
        {
            return null;
        }
        catch (RpcException error) when (IsOriginalItemFailure(error))
        {
            throw new TelegramOriginalAmbiguousException();
        }
        catch (RpcException error) when (IsOriginalChatAccessFailure(error))
        {
            throw new OriginalChatAccessProbeRequiredException();
        }
        catch (RpcException error) when (error.Code == 420 && error.X > 0)
        {
            // Publish the cooldown before a queued transfer can take this slot.
            var scope = error.Message == "FLOOD_PREMIUM_WAIT_X" ? TelegramRetryScope.OriginalTransfer : TelegramRetryScope.Account;
            throw RecordOriginalWait(DateTimeOffset.UtcNow.AddSeconds(error.X), DiagnosticPhase.FileRequest, error.Code, scope);
        }
        finally { queue.Release(); }
    }

    private async Task<OriginalQueueLimits> ReadOriginalLimitsAsync()
    {
        await _originalConfigLoad.WaitAsync();
        try
        {
            if (_originalQueueLimits is not null)
                return _originalQueueLimits;
            var appConfig = await ReadOriginalRpcAsync(() => _client.Help_GetAppConfig(), DiagnosticPhase.MediaConfiguration);
            return _originalQueueLimits = new(
                ReadLimit(appConfig?.config, "small_queue_max_active_operations_count"),
                ReadLimit(appConfig?.config, "large_queue_max_active_operations_count"));
        }
        finally { _originalConfigLoad.Release(); }

        static int ReadLimit(JsonObject? config, string key) =>
            config?.value?.FirstOrDefault(field => field.key == key)?.value is JsonNumber { value: >= 1 } number
                ? (int)Math.Min(number.value, MediaTransferLimits.ConcurrentFiles)
                : 1;
    }

    private async Task<T> ReadOriginalRpcAsync<T>(Func<Task<T>> request, DiagnosticPhase phase)
    {
        CheckOriginalWait();
        try
        {
            return await ReadCaptureAsync(() =>
            {
                CheckOriginalWait();
                return request();
            }, phase);
        }
        catch (TelegramCaptureUnavailableException wait) when (wait.FloodWait)
        {
            throw RecordOriginalWait(wait.RetryAt, wait.Phase ?? phase, wait.RpcCode, wait.RetryScope);
        }
    }

    private void CheckOriginalWait()
    {
        lock (_originalWait)
        {
            bool account = _originalAccountRetryAt > DateTimeOffset.UtcNow;
            var retryAt = account ? _originalAccountRetryAt : _originalRetryAt;
            if (retryAt > DateTimeOffset.UtcNow)
                throw new TelegramCaptureUnavailableException(retryAt, floodWait: true,
                    phase: account ? _originalAccountRetryPhase : _originalRetryPhase, rpcReason: TelegramRpcReason.FloodWait,
                    retryScope: account ? TelegramRetryScope.Account : TelegramRetryScope.OriginalTransfer);
        }
    }

    private TelegramCaptureUnavailableException RecordOriginalWait(DateTimeOffset retryAt, DiagnosticPhase phase, int? rpcCode, TelegramRetryScope scope)
    {
        lock (_originalWait)
        {
            if (scope == TelegramRetryScope.Account && retryAt > _originalAccountRetryAt)
            {
                _originalAccountRetryAt = retryAt;
                _originalAccountRetryPhase = phase;
            }
            else if (scope == TelegramRetryScope.OriginalTransfer && retryAt > _originalRetryAt)
            {
                _originalRetryAt = retryAt;
                _originalRetryPhase = phase;
            }
            bool account = scope == TelegramRetryScope.Account;
            return new TelegramCaptureUnavailableException(account ? _originalAccountRetryAt : _originalRetryAt, floodWait: true,
                phase: account ? _originalAccountRetryPhase : _originalRetryPhase, rpcCode: rpcCode,
                rpcReason: TelegramRpcReason.FloodWait, retryScope: scope);
        }
    }

    private sealed record OriginalQueueLimits(int Small, int Large);

    private async Task<ImmutableArray<byte>> RefreshOriginalAsync(TelegramOriginalRequest request,
        TelegramOriginalLocation original, ChatReadProbe probe, long refresh)
    {
        var message = new InputMessageID { id = request.Message };
        Messages_MessagesBase response;
        if (request.Peer.Kind == TelegramPeerKind.Channel)
        {
            InputPeer? peer = HistoryInput(request.Peer, request.ProtectedPeers);
            if (peer is null)
            {
                await LearnNextPeerPageAsync();
                peer = HistoryInput(request.Peer, request.ProtectedPeers);
            }
            if (peer is not InputPeerChannel channel)
                throw new TelegramOriginalAmbiguousException();
            response = await RefreshOriginalSourceAsync(() => _client.Channels_GetMessages(
                new InputChannel(channel.channel_id, channel.access_hash), [message]));
        }
        else
        {
            response = await RefreshOriginalSourceAsync(() => _client.Messages_GetMessages([message]));
        }

        var latest = ReadOriginalRefreshMessage(response, request.Peer, request.Message,
            () => probe.Observe(refresh, TelegramChatReadAccess.Readable));
        var mapper = new TelegramObservationMapper(_session.ProtectCaptureRecord);
        if (mapper.MapMessage(latest, position: null, _ => null, request.Peer) is not MessageObservation { State: PresentMessage present })
            throw new TelegramOriginalAmbiguousException();

        var candidates = present.Media.Where(item => item.Kind == request.Kind && item.SourceId == request.SourceId).ToArray();
        var matching = candidates.Where(item => item.Length == request.Length && !item.ProtectedLocator.IsDefaultOrEmpty &&
            original.IsSameVariant(ReadOriginalLocation(item.ProtectedLocator))).ToArray();
        if (matching.Length == 1)
            return matching[0].ProtectedLocator;
        // An intact message with an explicitly removed or replaced Telegram file establishes that the captured
        // attachment is absent from that message. A malformed or unrecognized attachment does not.
        if (request.Kind is CapturedMediaKind.Photo or CapturedMediaKind.Document && matching.Length == 0 &&
            (candidates.Any(item => !item.ProtectedLocator.IsDefaultOrEmpty) ||
             latest.media is null ||
             present.Media.Any(item => item.Kind is CapturedMediaKind.Photo or CapturedMediaKind.Document &&
                 !item.ProtectedLocator.IsDefaultOrEmpty)))
            throw new TelegramOriginalUnavailableException();
        throw new TelegramOriginalAmbiguousException();
    }

    private Task<T> RefreshOriginalSourceAsync<T>(Func<Task<T>> request) =>
        ReadOriginalRpcAsync(() => ReadOriginalSourceReplyAsync(request), DiagnosticPhase.FileReferenceRefresh);

    internal static async Task<T> ReadOriginalSourceReplyAsync<T>(Func<Task<T>> request)
    {
        try { return await request(); }
        catch (RpcException error) when (IsOriginalChatAccessFailure(error))
        {
            throw new TelegramOriginalChatAccessDeniedException();
        }
        catch (RpcException error) when (IsOriginalItemFailure(error))
        {
            throw new TelegramOriginalAmbiguousException();
        }
    }

    internal static bool IsOriginalChatAccessFailure(RpcException error) => error.Code is 400 or 403 or 406 &&
        error.Message is "CHANNEL_PRIVATE" or "CHANNEL_PUBLIC_GROUP_NA" or "CHAT_FORBIDDEN";

    private sealed class OriginalChatAccessProbeRequiredException : InvalidOperationException;

    private static bool IsOriginalItemFailure(RpcException error) => error.Code is 400 or 403 or 406 &&
        error.Message is "FILE_ID_INVALID" or "LOCATION_INVALID" or "CHANNEL_INVALID" or
            "MESSAGE_ID_INVALID" or "MSG_ID_INVALID" or "PEER_ID_INVALID";

    internal static Message ReadOriginalRefreshMessage(Messages_MessagesBase response, TelegramPeer peer, int message,
        Action? noteReadable = null)
    {
        if (response is not (Messages_Messages or Messages_MessagesSlice or Messages_ChannelMessages) ||
            response.Messages is not { } messages)
            throw new TelegramOriginalAmbiguousException();
        if (ReadChatAccessReply(peer, response) == TelegramChatReadAccess.Denied)
            throw new TelegramOriginalChatAccessDeniedException();

        var candidates = messages.Where(item => item is not null && item.ID == message &&
            (TelegramObservationMapper.ReadPeer(item.Peer) == peer ||
             peer.Kind == TelegramPeerKind.Channel && item is MessageEmpty && item.Peer is null))
            .Take(2).ToArray();
        if (candidates is [Message or MessageEmpty])
            noteReadable?.Invoke();
        return candidates switch
        {
            [Message match] => match,
            [MessageEmpty] => throw new TelegramOriginalUnavailableException(),
            _ => throw new TelegramOriginalAmbiguousException(),
        };
    }

    private TelegramOriginalLocation ReadOriginalLocation(ImmutableArray<byte> reference)
    {
        try
        {
            byte[] plaintext = _session.ReadCaptureRecord(TelegramCaptureSecret.OriginalReference, reference);
            try { return TelegramOriginalLocation.Read(plaintext); }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
        }
        catch (Exception error) when (error is CryptographicException or InvalidDataException or EndOfStreamException)
        {
            throw new TelegramOriginalReferenceInvalidException();
        }
    }
}
