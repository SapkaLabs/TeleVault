using System.Globalization;
using System.Text.Encodings.Web;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class OfflineChatMarkup(TextWriter writer, TimeZoneInfo zone)
{
    private static readonly HtmlEncoder Encode = HtmlEncoder.Default;

    internal void Begin(string title)
    {
        writer.Write("""
            <!doctype html><html lang="en"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; img-src 'self' file:; media-src 'self' file:; base-uri 'none'; form-action 'none'">
            <title>
            """);
        Text(title);
        writer.Write("""
            </title><style>
            :root{color-scheme:light dark;font:1rem system-ui;--line:#778081;--accent:#377663}
            body{max-width:50rem;margin:2rem auto;padding:0 1rem;line-height:1.5;overflow-wrap:anywhere}
            nav{display:flex;gap:1rem;flex-wrap:wrap}article{border-block-start:1px solid var(--line);padding:.8rem 0}
            details{margin:.5rem 0}summary{cursor:pointer}.muted,small{font-size:.88rem}.text{white-space:pre-wrap}
            img,video,audio{max-width:100%;display:block;margin:.5rem 0}blockquote{margin-inline-start:.5rem;border-inline-start:.2rem solid var(--accent);padding-inline-start:.7rem}
            </style></head><body><main><h1>
            """);
        Text(title);
        writer.Write("</h1>");
    }

    internal void End() => writer.Write("</main></body></html>");
    internal void BeginNavigation() => writer.Write("<nav aria-label=\"Export pages\">");
    internal void EndNavigation() => writer.Write("</nav>");

    internal void Paragraph(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return;
        writer.Write("<p>");
        Text(value);
        writer.Write("</p>");
    }

    internal void Link(string path, string label)
    {
        writer.Write("<a href=\"");
        Text(path);
        writer.Write("\">");
        Text(label);
        writer.Write("</a>");
    }

    internal static string MessageId(ReaderAnchor anchor) =>
        FormattableString.Invariant($"chat-{anchor.Chat}-message-{anchor.Message}");

    internal void BeginMessage(ReaderAnchor anchor, ExportMessageFacts message, int number)
    {
        writer.Write("<article id=\"");
        Text(MessageId(anchor));
        writer.Write("\"><h2>");
        Text($"Message {number} · {Time(message.SentAt)}");
        writer.Write("</h2>");
        if (message.Deleted)
            Paragraph($"Deleted in Telegram · Observed {Time(message.ModifiedAt)}");
    }

    internal void EndMessage() => writer.Write("</article>");

    internal void BeginObservation(ExportObservationFacts observation, bool current)
    {
        writer.Write(current ? "<details open><summary>" : "<details><summary>");
        Text($"{(current ? "Current archived state" : "Retained observation")} · {Time(observation.ObservedAt)}");
        writer.Write("</summary>");
        string provenance = observation.Provenance switch
        {
            ReaderProvenance.Live => "Live capture", ReaderProvenance.Backfill => "Earlier history capture",
            ReaderProvenance.Reconciliation => "Coverage check", _ => "Initial archive",
        };
        Paragraph($"{observation.Sender ?? "Unknown sender"} · {provenance}");
        if (observation.Resolution == ReaderResolution.Unresolved)
            Paragraph("Order uncertain");
        if (observation.EditedAt is { } edited)
            Paragraph($"Edited {Time(edited)}");
        if (observation.Deleted)
            Paragraph("Source deletion");
    }

    internal void EndObservation() => writer.Write("</details>");

    internal void Reply(string? path)
    {
        if (path is null)
            Paragraph("Reply target is outside this export or was not captured.");
        else
            Link(path, "Go to replied message");
    }

    internal void RichText(string? value, IReadOnlyList<ArchivedTextEntity>? entities)
    {
        if (string.IsNullOrEmpty(value))
            return;
        writer.Write("<div class=\"text\">");
        var spans = (entities ?? []).Where(span => Within(value, span))
            .OrderBy(span => span.Offset).ThenByDescending(span => span.Length).ToArray();
        var styles = spans.Where(span => span.Kind != ArchivedTextKind.Spoiler).ToArray();
        var spoilers = new List<(int Start, int End)>();
        foreach (var span in spans.Where(span => span.Kind == ArchivedTextKind.Spoiler))
        {
            int end = span.Offset + span.Length;
            if (spoilers.Count > 0 && span.Offset < spoilers[^1].End)
                spoilers[^1] = (spoilers[^1].Start, Math.Max(spoilers[^1].End, end));
            else
                spoilers.Add((span.Offset, end));
        }

        int position = 0;
        foreach (var (start, end) in spoilers)
        {
            WriteSection(position, start);
            writer.Write("<details><summary>Spoiler</summary>");
            WriteSection(start, end);
            writer.Write("</details>");
            position = end;
        }
        WriteSection(position, value.Length);
        writer.Write("</div>");

        void WriteSection(int start, int end)
        {
            if (start == end)
                return;
            int cursor = start;
            var opened = new Stack<(int End, string Tag)>();
            foreach (var item in styles)
            {
                int from = Math.Max(start, item.Offset);
                int to = Math.Min(end, item.Offset + item.Length);
                if (from >= to || Tags(item.Kind) is not { } tags)
                    continue;
                while (opened.TryPeek(out var next) && next.End <= from)
                    CloseSpan();
                if (from < cursor || opened.TryPeek(out var parent) && to > parent.End)
                    continue;
                Text(value[cursor..from]);
                writer.Write(tags.Start);
                opened.Push((to, tags.End));
                cursor = from;
            }
            while (opened.Count > 0)
                CloseSpan();
            Text(value[cursor..end]);

            void CloseSpan()
            {
                var span = opened.Pop();
                Text(value[cursor..span.End]);
                writer.Write(span.Tag);
                cursor = span.End;
            }
        }
    }

    private static bool Within(string text, ArchivedTextEntity span) =>
        span.Offset >= 0 && span.Length > 0 && span.Offset <= text.Length - span.Length &&
        !char.IsLowSurrogate(text[span.Offset]) &&
        (span.Offset + span.Length == text.Length || !char.IsLowSurrogate(text[span.Offset + span.Length]));

    private static (string Start, string End)? Tags(ArchivedTextKind kind) => kind switch
    {
        ArchivedTextKind.Bold => ("<strong>", "</strong>"),
        ArchivedTextKind.Italic => ("<em>", "</em>"),
        ArchivedTextKind.Underline => ("<u>", "</u>"),
        ArchivedTextKind.Strike => ("<s>", "</s>"),
        ArchivedTextKind.Code or ArchivedTextKind.Pre => ("<code>", "</code>"),
        ArchivedTextKind.Quote => ("<blockquote>", "</blockquote>"),
        _ => null,
    };

    internal void MessageDetail(ArchivedMessageDetail detail)
    {
        switch (detail)
        {
            case ArchivedMessageDetail.Poll poll:
                Paragraph(poll.Question ?? "Archived poll");
                if (poll.Results?.Total is { } total)
                    Paragraph($"{total} votes observed{(poll.Closed == true ? " · Closed" : "")}");
                foreach (var choice in poll.Choices)
                {
                    int? count = poll.Results?.Votes.FirstOrDefault(item => item.Key == choice.Key)?.Count;
                    Paragraph($"{choice.Text} · {(count is { } observed ? $"{observed} votes" : "Count unavailable")}");
                }
                break;
            case ArchivedMessageDetail.Location location:
                Paragraph(location.Live ? "Live location observation" : "Captured location");
                Paragraph(location.Venue);
                Paragraph(location.Address);
                if (location.Latitude is { } lat && location.Longitude is { } lon)
                    Paragraph(FormattableString.Invariant($"{lat}, {lon}"));
                break;
            case ArchivedMessageDetail.Contact contact:
                Paragraph($"Contact · {contact.First} {contact.Last}".TrimEnd());
                Paragraph(contact.Phone);
                break;
            case ArchivedMessageDetail.WebPreview preview:
                Paragraph(preview.Title);
                Paragraph(preview.Description);
                Paragraph(preview.Url);
                break;
            case ArchivedMessageDetail.Special special:
                Paragraph(special.Title ?? "Captured attachment");
                Paragraph(special.Description);
                break;
            case ArchivedMessageDetail.Service service:
                Paragraph(service.Title ?? "Telegram service event");
                break;
        }
    }

    internal void Recording(ReaderMedia media, string? path, string? mime, string? reason, bool embed)
    {
        writer.Write("<section class=\"recording\"><p>");
        Text(media.Name ?? "Archived attachment");
        if (path is null)
        {
            Text(" · " + reason);
            writer.Write("</p></section>");
            return;
        }
        writer.Write(mime is null ? " · <a download href=\"" : " · <a href=\"");
        Text(path);
        writer.Write("\">Open archived file</a></p>");
        if (embed && mime is not null)
        {
            if (mime.StartsWith("image/", StringComparison.Ordinal))
            {
                writer.Write("<img loading=\"lazy\" alt=\"");
                Text(media.Name ?? "Archived image");
                writer.Write("\" src=\"");
                Text(path);
                writer.Write("\">");
            }
            else if (mime.StartsWith("video/", StringComparison.Ordinal))
                Playback("video", path);
            else if (mime.StartsWith("audio/", StringComparison.Ordinal))
                Playback("audio", path);
        }
        writer.Write("</section>");
    }

    private void Playback(string element, string path)
    {
        writer.Write($"<{element} controls preload=\"none\" src=\"");
        Text(path);
        writer.Write($"\"></{element}>");
    }

    internal void Transcript(ReaderTranscriptRevision transcript)
    {
        writer.Write("<details><summary>");
        Text($"Transcript · {transcript.Summary.State} · {transcript.Summary.Source} · {Time(transcript.Summary.ObservedAt)}");
        writer.Write("</summary>");
        RichText(transcript.Text, null);
        writer.Write("</details>");
    }

    internal void Reactions(ReaderReactionSnapshot snapshot)
    {
        var counts = snapshot.Counts.Count == 0 ? "No reactions" : string.Join(", ", snapshot.Counts.Select(item =>
            $"{(item.Kind == ArchivedReactionKind.Emoji ? item.Value : item.Kind == ArchivedReactionKind.Paid ? "Telegram Star" : "Custom emoji")}: {item.Count}"));
        Paragraph($"Reactions observed {Time(snapshot.ObservedAt)} · {counts}");
    }

    internal string Time(long? timestamp)
    {
        if (timestamp is not { } value || value < DateTimeOffset.MinValue.ToUnixTimeSeconds() || value > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            return "Time unavailable";
        return TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(value), zone)
            .ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
    }

    private void Text(string value) => writer.Write(Encode.Encode(value));
}
