using System.Globalization;
using System.Text.Json;
using TeleVault.Application;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;
using static TeleVault.Worker.Assistant.ArchiveMcpSession;

namespace TeleVault.Worker.Assistant;

internal static class ArchiveMcpOriginalTool
{
    internal const string Name = "archive_original";
    internal const string ReadPdfName = "archive_read_pdf";
    private const string Prefix = "televault-original://";
    private const string Pdf = "application/pdf";

    internal static ArchiveOriginalToolResult Read(OriginalOperations originals, AssistantArchiveReader reader,
        ArchiveConnectionIdentity connection, Principal principal, Uri viewer, string name, JsonElement args,
        CancellationToken cancellation)
    {
        var delivery = name == ReadPdfName ? Delivery.PdfLinkRead : ArchiveMcpTools.OptionalString(args, "delivery") switch
        {
            null or "inspect" => Delivery.Inspect,
            "link" => Delivery.Link,
            "download" => Delivery.Download,
            _ => throw new ArgumentException(),
        };
        var target = delivery == Delivery.PdfLinkRead
            ? ParseReference(connection.Id, GetString(args, "uri"))
            : new Attachment(ArchiveMcpTools.RequiredId(args, "account"),
                new ReaderAnchor(ArchiveMcpTools.RequiredId(args, "chat"), ArchiveMcpTools.RequiredId(args, "message")),
                ArchiveMcpTools.RequiredId(args, "observation"),
                new MediaRevisionId(ArchiveMcpTools.RequiredId(args, "mediaRevision")));
        var original = Load(originals, principal, target, delivery != Delivery.Download, cancellation);
        var reference = new ArchiveMessageReference(target.Account, target.Anchor);
        string sourceMessage = reader.Citations(principal, viewer, [reference], cancellation)[reference];
        string revisionLink = sourceMessage + FormattableString.Invariant($"?history={target.Observation}");
        string? download = null;
        string? resourceUri = null;
        string access = "person_download";
        List<object> content = [];
        if (original.Bytes is { } bytes && bytes.AsSpan().StartsWith("%PDF-"u8))
        {
            resourceUri = Reference(connection.Id, target);
            if (delivery == Delivery.Link)
            {
                access = "linked_pdf";
                content.Add(new { type = "resource_link", uri = resourceUri, name = "Archived PDF", mimeType = Pdf });
            }
            else
            {
                access = "embedded_pdf";
                content.Add(new { type = "resource", resource = PdfResource(resourceUri, bytes) });
            }
        }
        else if (delivery == Delivery.PdfLinkRead)
            throw new ArchiveOriginalUnavailableException();
        else if (delivery == Delivery.Inspect && original.Bytes is { } png &&
                 OriginalPreviewTypes.FromPrefix(png) == OriginalPreviewType.Png)
        {
            access = "image";
            content.Add(new { type = "image", mimeType = "image/png", data = png });
        }
        if (access == "person_download")
        {
            download = revisionLink + FormattableString.Invariant($"&original={target.Media.Value}");
            content.Add(new { type = "text", text = $"[Open in Viewer to save the original]({download})" });
        }

        return new(new
        {
            access,
            original.Filename,
            original.Length,
            sourceMessage,
            sourceRevision = revisionLink,
            account = target.Account,
            chat = target.Anchor.Chat,
            message = target.Anchor.Message,
            observation = target.Observation,
            mediaRevision = target.Media.Value,
            resourceUri,
            download,
        }, content);
    }

    internal static object ReadResource(OriginalOperations originals, ArchiveConnectionIdentity connection, Principal principal,
        string uri, CancellationToken cancellation)
    {
        var target = ParseReference(connection.Id, uri);
        var original = Load(originals, principal, target, true, cancellation);
        return original.Bytes is { } bytes && bytes.AsSpan().StartsWith("%PDF-"u8)
            ? PdfResource(uri, bytes)
            : throw new ArchiveOriginalUnavailableException();
    }

    private static AssistantOriginal Load(OriginalOperations originals, Principal principal, Attachment target,
        bool includeBytes, CancellationToken cancellation) =>
        originals.ReadForAssistant(principal, new(principal.Workspace, target.Account), target.Anchor, target.Observation,
            target.Media, includeBytes, cancellation) ?? throw new ArchiveOriginalUnavailableException();

    private static object PdfResource(string uri, byte[] bytes) => new { uri, mimeType = Pdf, blob = bytes };

    // This reference identifies a target within a named connection. The current grant still authorizes every read.
    private static string Reference(Guid connection, Attachment target) =>
        FormattableString.Invariant($"{Prefix}{connection:N}/{target.Account}/{target.Anchor.Chat}/{target.Anchor.Message}/{target.Observation}/{target.Media.Value}");

    private static Attachment ParseReference(Guid connection, string? uri)
    {
        if (uri is null || uri.Length > 160 || !uri.StartsWith(Prefix, StringComparison.Ordinal))
            throw new ArgumentException();
        var parts = uri[Prefix.Length..].Split('/');
        if (parts.Length != 6 || !Guid.TryParseExact(parts[0], "N", out var named))
            throw new ArgumentException();
        if (named != connection)
            throw new ArchiveConnectionMismatchException();
        return new(ParseId(parts[1]), new(ParseId(parts[2]), ParseId(parts[3])), ParseId(parts[4]), new(ParseId(parts[5])));
    }

    private static long ParseId(string text) =>
        text is { Length: > 0 and <= 19 } && text[0] is >= '1' and <= '9' && text.All(char.IsAsciiDigit) &&
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id : throw new ArgumentException();

    private enum Delivery { Inspect, Link, Download, PdfLinkRead }
    private sealed record Attachment(long Account, ReaderAnchor Anchor, long Observation, MediaRevisionId Media);
}

internal sealed record ArchiveOriginalToolResult(object Evidence, IReadOnlyList<object> Content);
internal sealed class ArchiveOriginalUnavailableException : InvalidOperationException;
