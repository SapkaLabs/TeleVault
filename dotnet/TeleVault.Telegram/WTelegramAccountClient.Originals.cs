using System.Collections.Immutable;
using System.Security.Cryptography;
using TeleVault.Worker.Storage;
using TL;

namespace TeleVault.Worker.Telegram;

internal sealed partial class WTelegramAccountClient
{
    public async Task<TelegramOriginalChunk> ReadOriginalChunkAsync(TelegramOriginalRequest request, long offset)
    {
        if (offset < 0 || offset % MediaChunk.MaximumLength != 0 || request.Length is { } length && offset > length)
            throw new InvalidDataException("Invalid Telegram original transfer position.");

        var encrypted = request.ProtectedReference;
        TelegramOriginalLocation original;
        try { original = ReadOriginalLocation(encrypted); }
        catch (CryptographicException) { throw new TelegramOriginalUnavailableException(); }
        if (request.Kind == CapturedMediaKind.CustomEmoji)
        {
            if (offset != 0 || original.Location is not InputDocument emoji || emoji.id != request.SourceId)
                throw new TelegramOriginalUnavailableException();
            return await DownloadEmojiAsync(emoji.id, encrypted);
        }
        if (original.Location is InputDocument)
            throw new TelegramOriginalUnavailableException();
        byte[]? bytes = await DownloadChunkAsync(original, offset, request.Length);
        if (bytes is null)
        {
            encrypted = await RefreshOriginalAsync(request, original);
            bytes = await DownloadChunkAsync(ReadOriginalLocation(encrypted), offset, request.Length)
                ?? throw new TelegramOriginalUnavailableException();
        }

        if (bytes.Length > MediaChunk.MaximumLength || request.Length is { } expected &&
            bytes.Length != Math.Min(MediaChunk.MaximumLength, expected - offset))
            throw new TelegramOriginalUnavailableException();
        bool complete = request.Length is { } size ? offset + bytes.Length == size : bytes.Length < MediaChunk.MaximumLength;
        return new TelegramOriginalChunk(bytes, complete, encrypted);
    }

    private async Task<TelegramOriginalChunk> DownloadEmojiAsync(long id, ImmutableArray<byte> reference)
    {
        var documents = await ReadCaptureAsync(() => _client.Messages_GetCustomEmojiDocuments([id]));
        var matching = documents.OfType<Document>().Where(document => document.id == id).Take(2).ToArray();
        if (matching is not [{ dc_id: > 0, size: > 0 and <= CapturedEmojiOriginal.MaximumBytes } document] ||
            document.attributes?.OfType<DocumentAttributeCustomEmoji>().FirstOrDefault() is not { } classification)
            throw new TelegramOriginalUnavailableException();
        var bytes = await DownloadChunkAsync(TelegramOriginalLocation.ForDocument(document), 0, document.size);
        if (bytes is null || bytes.Length != document.size)
            throw new TelegramOriginalUnavailableException();
        bool recognized = (document.mime_type, OriginalPreviewTypes.FromPrefix(bytes)) switch
        {
            ("image/webp", OriginalPreviewType.Webp) or ("image/png", OriginalPreviewType.Png) or
            ("video/webm", OriginalPreviewType.Webm) => true,
            ("application/x-tgsticker", null) => bytes is [0x1f, 0x8b, 8, ..],
            _ => false,
        };
        if (!recognized)
            throw new TelegramOriginalUnavailableException();
        string? alt = classification.alt is { Length: > 0 and <= 32 } value && !value.Any(char.IsControl) ? value : null;
        return new(bytes, true, reference, alt);
    }

    private Task<byte[]?> DownloadChunkAsync(TelegramOriginalLocation original, long offset, long? length) =>
        ReadCaptureAsync<byte[]?>(async () =>
        {
            try
            {
                if (original.Location is InputFileLocationBase location)
                {
                    var transport = await _client.GetClientForDC(original.DataCenter);
                    var response = await transport.Upload_GetFile(location, offset, MediaChunk.MaximumLength, cdn_supported: false);
                    return response is Upload_File { bytes: { } bytes } ? bytes : throw new TelegramOriginalUnavailableException();
                }

                var web = (InputWebFileLocationBase)original.Location;
                int webOffset = TelegramOriginalLocation.WebFileOffset(offset, length);
                if (_client.TLConfig.webfile_dc_id <= 0)
                    throw new TelegramOriginalUnavailableException();
                var proxy = await _client.GetClientForDC(_client.TLConfig.webfile_dc_id);
                var returned = await proxy.Upload_GetWebFile(web, webOffset, MediaChunk.MaximumLength);
                if (returned is null || length is { } expected && returned.size != expected)
                    throw new TelegramOriginalUnavailableException();
                if (web is InputWebFileGeoPointLocation &&
                    (offset != 0 || returned.bytes is not { Length: > 0 and < MediaChunk.MaximumLength } map ||
                     returned.size != map.Length || OriginalPreviewTypes.FromPrefix(map) is not
                         (OriginalPreviewType.Jpeg or OriginalPreviewType.Png or OriginalPreviewType.Webp)))
                    throw new TelegramOriginalUnavailableException();
                return returned.bytes ?? throw new TelegramOriginalUnavailableException();
            }
            catch (RpcException error) when (error.Message is "FILE_REFERENCE_EXPIRED" or "FILEREF_UPGRADE_NEEDED" or "FILE_REFERENCE_INVALID")
            {
                return null;
            }
            catch (RpcException error) when (error.Message is "FILE_ID_INVALID" or "LOCATION_INVALID" or "CHANNEL_PRIVATE")
            {
                throw new TelegramOriginalUnavailableException();
            }
        });

    private async Task<ImmutableArray<byte>> RefreshOriginalAsync(TelegramOriginalRequest request, TelegramOriginalLocation original)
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
                throw new TelegramOriginalUnavailableException();
            response = await ReadCaptureAsync(() => _client.Channels_GetMessages(
                new InputChannel(channel.channel_id, channel.access_hash), [message]));
        }
        else
        {
            response = await ReadCaptureAsync(() => _client.Messages_GetMessages([message]));
        }

        if (response.Messages.SingleOrDefault(item => item.ID == request.Message && TelegramObservationMapper.ReadPeer(item.Peer) == request.Peer)
            is not { } latest)
            throw new TelegramOriginalUnavailableException();
        var mapper = new TelegramObservationMapper(_session.ProtectCaptureRecord);
        if (mapper.MapMessage(latest, position: null, _ => null, request.Peer) is not MessageObservation { State: PresentMessage present })
            throw new TelegramOriginalUnavailableException();

        var matching = present.Media.Where(item => item.Kind == request.Kind && item.SourceId == request.SourceId &&
            item.Length == request.Length && !item.ProtectedLocator.IsDefaultOrEmpty &&
            original.IsSameVariant(ReadOriginalLocation(item.ProtectedLocator))).ToArray();
        return matching.Length == 1 ? matching[0].ProtectedLocator : throw new TelegramOriginalUnavailableException();
    }

    private TelegramOriginalLocation ReadOriginalLocation(ImmutableArray<byte> reference)
    {
        byte[] plaintext = _session.ReadCaptureRecord(TelegramCaptureSecret.OriginalReference, reference);
        try { return TelegramOriginalLocation.Read(plaintext); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }
}
