using System.Security.Cryptography;
using System.Text.Json;
using TeleVault.Application;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;
using static TeleVault.Worker.Assistant.ArchiveMcpSession;
using static TeleVault.Worker.Assistant.ArchiveMcpTools;

namespace TeleVault.Worker.Assistant;

internal static class ArchiveMcpOriginalTool
{
    internal const string Name = "archive_original";
    internal const string ReadName = "archive_read_media";
    private const string Prefix = "televault-media:";
    private const string Pdf = "application/pdf";
    private static readonly byte[] SigningKey = RandomNumberGenerator.GetBytes(32);

    internal static object Attachment(ArchiveSourceIdentity source, long account, ReaderAnchor anchor, long observation,
        AssistantAttachmentReference media)
    {
        var target = new AttachmentTarget(account, anchor, observation, media.MediaRevision);
        return new
        {
            media.MediaRevision, media.Filename, media.Mime, media.Availability, media.HasRetainedOriginal,
            reference = Reference(source, target, MediaOutput.Original),
            metadataReference = Reference(source, target, MediaOutput.Metadata),
            transcriptReference = media.Transcript is null ? null : Reference(source, target, MediaOutput.Transcript),
        };
    }

    internal static ArchiveOriginalToolResult Read(OriginalOperations originals, AssistantArchiveReader reader,
        ArchiveSourceIdentity source, Principal principal, Uri viewer, string name, JsonElement args, CancellationToken cancellation)
    {
        if (name == ReadName)
        {
            string uri = GetString(args, "uri") ?? throw new ArgumentException();
            var reference = ParseReference(uri);
            RequireReference(source, reference);
            long? offset = OptionalId(args, "offset");
            if (offset.HasValue && reference.Output != MediaOutput.Original)
                throw new ArgumentException();
            return ReadOutput(originals, reader, source, principal, viewer, reference.Target, reference.Output, offset ?? 0, cancellation);
        }

        var target = new AttachmentTarget(RequiredId(args, "account"),
            new ReaderAnchor(RequiredId(args, "chat"), RequiredId(args, "message")), RequiredId(args, "observation"),
            RequiredId(args, "mediaRevision"));
        return OptionalString(args, "delivery") switch
        {
            null or "inspect" => ReadOutput(originals, reader, source, principal, viewer, target, MediaOutput.Original, 0, cancellation),
            "link" => ReadOutput(originals, reader, source, principal, viewer, target, MediaOutput.Metadata, null, cancellation),
            "download" => ReadOutput(originals, reader, source, principal, viewer, target, MediaOutput.Metadata, null, cancellation,
                viewerDownload: true),
            _ => throw new ArgumentException(),
        };
    }

    internal static object ReadResource(OriginalOperations originals, AssistantArchiveReader reader, ArchiveSourceIdentity source,
        Principal principal, MediaReference reference, string uri, CancellationToken cancellation)
    {
        RequireReference(source, reference);
        var target = reference.Target;
        var scope = new AccountArchive(source.Workspace, target.Account);
        switch (reference.Output)
        {
            case MediaOutput.Original:
                var original = originals.ReadForAssistant(principal, scope, target.Anchor, target.Observation, target.Media, null, cancellation);
                if (original is null || original.Length > OriginalOperations.AssistantByteLimit)
                    throw new ArchiveOriginalUnavailableException();
                var verified = originals.ReadForAssistant(principal, scope, target.Anchor, target.Observation, target.Media, 0, cancellation);
                if (verified is not { Bytes: { } bytes } || bytes.LongLength != verified.Length)
                    throw new ArchiveOriginalUnavailableException();
                return Blob(uri, DetectMime(bytes), bytes);
            case MediaOutput.Transcript:
                var transcript = reader.AttachmentText(principal, scope, target.Anchor, target.Observation, target.Media)
                    ?? throw new ArchiveOriginalUnavailableException();
                return Text(uri, transcript.Text ?? transcript.Summary.State.ToString());
            case MediaOutput.CompressedCopy:
                _ = reader.Attachment(principal, scope, target.Anchor, target.Observation, target.Media);
                return Blob(uri, "application/gzip", reader.AttachmentCompressedCopy(principal, scope, target.Anchor, target.Media, cancellation));
            case MediaOutput.Metadata:
                var metadata = reader.Attachment(principal, scope, target.Anchor, target.Observation, target.Media);
                return Text(uri, JsonSerializer.Serialize(new { workerOutputs = WorkerOutputs(source, target, metadata) },
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)), "application/json");
            default:
                throw new ArgumentException();
        }
    }

    private static ArchiveOriginalToolResult ReadOutput(OriginalOperations originals, AssistantArchiveReader reader,
        ArchiveSourceIdentity source, Principal principal, Uri viewer, AttachmentTarget target, MediaOutput output, long? offset,
        CancellationToken cancellation, bool viewerDownload = false)
    {
        var scope = new AccountArchive(source.Workspace, target.Account);
        var metadata = reader.Attachment(principal, scope, target.Anchor, target.Observation, target.Media);
        var message = new ArchiveMessageReference(target.Account, target.Anchor);
        string citation = reader.Citations(principal, viewer, [message], cancellation)[message];
        string revisionLink = citation + FormattableString.Invariant($"?history={target.Observation}");
        string resourceUri = Reference(source, target, MediaOutput.Original);
        var original = output is MediaOutput.Original or MediaOutput.Metadata
            ? originals.ReadForAssistant(principal, scope, target.Anchor, target.Observation, target.Media,
                output == MediaOutput.Original ? offset : null, cancellation)
            : null;
        string access = output switch
        {
            MediaOutput.Transcript => "worker_text",
            MediaOutput.CompressedCopy => "worker_copy",
            _ => original is null ? "unavailable" : original.Bytes is null ? "linked_original" : "embedded_original",
        };
        List<object> content = [];
        long? nextOffset = null;
        if (original?.Bytes is { } bytes)
        {
            long end = offset.GetValueOrDefault() + bytes.LongLength;
            nextOffset = end < original.Length ? end : null;
            bool whole = offset == 0 && nextOffset is null;
            string mime = whole ? DetectMime(bytes) : "application/octet-stream";
            if (mime == "image/png")
                content.Add(new { type = "image", mimeType = mime, data = bytes });
            else
                content.Add(new { type = "resource", resource = Blob(resourceUri, mime, bytes) });
        }
        else if (original is not null)
        {
            content.Add(new { type = "resource_link", uri = resourceUri, name = "Archived original" });
        }
        else if (output is MediaOutput.Transcript or MediaOutput.CompressedCopy)
        {
            string outputUri = Reference(source, target, output);
            content.Add(new { type = "resource", resource = ReadResource(originals, reader, source, principal,
                new(source.Token.Id, source.Id, target, output), outputUri, cancellation) });
        }
        return new(new
        {
            access,
            availability = output is MediaOutput.Original or MediaOutput.Metadata
                ? original is null ? "unavailable" : "available" : null,
            metadata.Filename,
            metadata.Mime,
            original?.Length,
            sourceMessage = citation,
            sourceRevision = revisionLink,
            account = target.Account,
            chat = target.Anchor.Chat,
            message = target.Anchor.Message,
            observation = target.Observation,
            mediaRevision = target.Media.Value,
            resourceUri = original is null ? null : resourceUri,
            offset = output == MediaOutput.Original ? offset : null,
            nextOffset,
            download = viewerDownload && original is not null
                ? revisionLink + FormattableString.Invariant($"&original={target.Media.Value}") : null,
            workerOutputs = WorkerOutputs(source, target, metadata),
        }, content);
    }

    private static object[] WorkerOutputs(ArchiveSourceIdentity source, AttachmentTarget target, AssistantAttachmentData media)
    {
        List<object> outputs = [];
        if (media.Transcript is { } transcript)
            outputs.Add(new { kind = "transcript", transcript.State, transcript.Source, transcript.Language,
                uri = Reference(source, target, MediaOutput.Transcript) });
        if (media.CompressedBytes is { } length)
            outputs.Add(new { kind = "compressed_copy", length, uri = Reference(source, target, MediaOutput.CompressedCopy) });
        return outputs.ToArray();
    }

    private static object Blob(string uri, string mimeType, byte[] bytes) => new { uri, mimeType, blob = bytes };
    private static object Text(string uri, string text, string mimeType = "text/plain") => new { uri, mimeType, text };

    private static string DetectMime(byte[] bytes) => bytes.AsSpan().StartsWith("%PDF-"u8) ? Pdf :
        OriginalPreviewTypes.FromPrefix(bytes) == OriginalPreviewType.Png ? "image/png" : "application/octet-stream";

    private static string Reference(ArchiveSourceIdentity source, AttachmentTarget target, MediaOutput output)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new MediaReference(source.Token.Id, source.Id, target, output));
        return Prefix + Convert.ToBase64String(payload).TrimEnd('=').Replace('+', '-').Replace('/', '_') +
            "." + Convert.ToHexStringLower(HMACSHA256.HashData(SigningKey, payload));
    }

    internal static MediaReference ParseReference(string uri)
    {
        if (uri.Length > 768 || !uri.StartsWith(Prefix, StringComparison.Ordinal))
            throw new ArgumentException("Invalid archive media reference.");
        int separator = uri.IndexOf('.', Prefix.Length);
        if (separator <= Prefix.Length || uri.Length - separator != 65)
            throw new ArgumentException("Invalid archive media reference.");
        try
        {
            string encoded = uri[Prefix.Length..separator].Replace('-', '+').Replace('_', '/');
            byte[] payload = Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '='));
            byte[] signature = Convert.FromHexString(uri[(separator + 1)..]);
            if (CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(SigningKey, payload), signature) &&
                JsonSerializer.Deserialize<MediaReference>(payload) is { } reference)
                return reference;
        }
        catch (FormatException) { }
        throw new ArgumentException("Invalid archive media reference.");
    }

    private static void RequireReference(ArchiveSourceIdentity source, MediaReference reference)
    {
        if (reference.Token != source.Token.Id || reference.Source != source.Id)
            throw new ArchiveConnectionMismatchException();
    }

    internal enum MediaOutput { Original, Metadata, Transcript, CompressedCopy }
    internal sealed record AttachmentTarget(long Account, ReaderAnchor Anchor, long Observation, long MediaRevision)
    {
        internal MediaRevisionId Media => new(MediaRevision);
    }
    internal sealed record MediaReference(Guid Token, Guid Source, AttachmentTarget Target, MediaOutput Output);
}

internal sealed record ArchiveOriginalToolResult(object Evidence, IReadOnlyList<object> Content);
internal sealed class ArchiveOriginalUnavailableException : InvalidOperationException;
