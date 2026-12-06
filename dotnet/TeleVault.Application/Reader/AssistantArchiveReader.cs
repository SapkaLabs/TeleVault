using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class AssistantArchiveReader(ReaderOperations reader, IArchiveMetadata archive)
{
    private const int TextLimit = 2_000;

    internal IReadOnlyList<ArchiveSourceChatSummary> Chats(Principal principal, ArchiveSourceIdentity source, GrantedChat? after, int count) =>
        AccessAdmission.InWorkspace(principal, source.Workspace, () => archive.ReadArchiveSourceChats(source, after, count));

    internal AssistantBriefEvidence BriefEvidence(Principal principal, ArchiveSourceIdentity source, Uri viewer,
        AssistantEvidenceWindow? window, CancellationToken cancellation) =>
        AccessAdmission.InWorkspace(principal, principal.Workspace, () =>
        {
            var page = archive.ReadAssistantBriefEvidence(source, window, cancellation);
            string coverage = page.KnownAccountCaptureGap ? "known_account_capture_gap" : "completeness_unverified";
            if (page.Messages.Count == 0)
                return new AssistantBriefEvidence([], page.Through, null, coverage);
            var references = page.Messages.Select(row => new ArchiveMessageReference(row.Account, new(row.Chat, row.Message))).ToArray();
            var links = Citations(principal, viewer, references, cancellation);
            return new AssistantBriefEvidence(page.Messages.Select((row, index) => new CitedBriefMessage(row with { Text = Clip(row.Text) },
                links[references[index]])).ToArray(), page.Through, page.Next, coverage);
        });

    internal IReadOnlyDictionary<ArchiveMessageReference, string> Citations(Principal principal, Uri viewer,
        IReadOnlyList<ArchiveMessageReference> references, CancellationToken cancellation)
    {
        foreach (var target in references.Select(item => new GrantedChat(item.Account, item.Anchor.Chat)).Distinct())
            AccessAdmission.InChat(principal, new(principal.Workspace, target.Account), target.Chat, () => true);
        return references.Count == 0 ? new Dictionary<ArchiveMessageReference, string>() :
            archive.GetOrCreateReaderMessageLinks(principal, references, cancellation)
                .ToDictionary(pair => pair.Key, pair => ViewerLink(viewer, pair.Value));
    }

    internal AssistantSearch Search(Principal principal, Uri viewer, long account, long chat, string text, long? after,
        CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 256)
            throw new ArgumentException("Provide a search query of up to 256 characters.");
        var scope = new AccountArchive(principal.Workspace, account);
        var result = reader.Search(principal, scope, new(text, Chat: chat, After: after), cancellation);
        var links = Citations(principal, viewer, result.Messages.Select(hit => new ArchiveMessageReference(account, hit.Anchor)).ToArray(),
            cancellation);
        return new AssistantSearch(result.Messages.Select(hit => new AssistantMessage(hit.Anchor.Chat, hit.Anchor.Message,
            hit.Observation, Clip(hit.Text), hit.SentAt, null, null, null, hit.Deleted,
            links[new(account, hit.Anchor)])).ToArray(),
            result.Next, result.Messages.Count > 0 ? "matches" : result.MessageCount == 0 ? "no_matches" : "page_exhausted",
            Coverage(principal, scope, chat));
    }

    internal AssistantHistory History(Principal principal, ArchiveSourceIdentity source, Uri viewer, long account, long chat,
        ReaderTimelinePage direction, ReaderAnchor? anchor, CancellationToken cancellation)
    {
        var scope = new AccountArchive(principal.Workspace, account);
        if (anchor is { } boundary)
            AccessAdmission.InChat(principal, scope, boundary.Chat, () => true);
        var timeline = reader.Timeline(principal, scope, chat, new(direction, anchor), source.Source);
        if (direction == ReaderTimelinePage.Around && !timeline.Rows.Any(row => row.Anchor == anchor))
            throw new KeyNotFoundException();
        var anchors = timeline.Rows.Select(row => row.Anchor).Concat(timeline.Rows.Select(row => row.Reply?.Anchor).OfType<ReaderAnchor>());
        var links = Citations(principal, viewer, anchors.Select(target => new ArchiveMessageReference(account, target)).Distinct().ToArray(),
            cancellation);
        return new AssistantHistory(timeline.Rows.Select(row =>
        {
            var reply = row.Reply?.Anchor is { } replyAnchor
                ? new AssistantReply(replyAnchor.Chat, replyAnchor.Message, links[new(account, replyAnchor)])
                : null;
            return new AssistantMessage(row.Anchor.Chat, row.Anchor.Message, row.Observation, Clip(row.Text), row.SentAt,
                row.EditedAt, row.ObservedAt, reply, row.Deleted, links[new(account, row.Anchor)],
                PostLinks(row.Text, row.Entities), Attachments(row.Media));
        }).ToArray(),
            timeline.Older ? timeline.Rows[0].Anchor : null,
            timeline.Newer ? timeline.Rows[^1].Anchor : null,
            Coverage(principal, scope, chat));
    }

    internal AssistantRevisions Revisions(Principal principal, Uri viewer, long account, ReaderAnchor anchor, long? after, long? around,
        CancellationToken cancellation)
    {
        var scope = new AccountArchive(principal.Workspace, account);
        var page = reader.History(principal, scope, anchor, after, around);
        var reference = new ArchiveMessageReference(account, anchor);
        string citation = Citations(principal, viewer, [reference], cancellation)[reference];
        return new AssistantRevisions(page.Revisions.Select(revision => Revision(revision, Clip(revision.Text))).ToArray(),
            page.CurrentObservation, page.FirstSeenEdited, page.Next, citation, Coverage(principal, scope, anchor.Chat));
    }

    internal (AssistantRevision Revision, string Citation, string Coverage) Post(Principal principal, Uri viewer, long account,
        ReaderAnchor anchor, long observation, CancellationToken cancellation)
    {
        var scope = new AccountArchive(principal.Workspace, account);
        var page = reader.History(principal, scope, anchor, null, observation);
        var revision = page.Revisions.SingleOrDefault(item => item.Id == observation) ?? throw new KeyNotFoundException();
        var reference = new ArchiveMessageReference(account, anchor);
        return (Revision(revision, revision.Text), Citations(principal, viewer, [reference], cancellation)[reference],
            Coverage(principal, scope, anchor.Chat));
    }

    internal AssistantAttachmentData Attachment(Principal principal, AccountArchive scope, ReaderAnchor anchor, long observation,
        MediaRevisionId media) => AccessAdmission.InChat(principal, scope, anchor.Chat,
        () => archive.ReadAssistantAttachment(scope, anchor, observation, media));

    internal ReaderTranscriptRevision? AttachmentText(Principal principal, AccountArchive scope, ReaderAnchor anchor, long observation,
        MediaRevisionId media) => AccessAdmission.InChat(principal, scope, anchor.Chat,
        () => archive.ReadAssistantTranscript(scope, anchor, observation, media));

    internal byte[] AttachmentCompressedCopy(Principal principal, AccountArchive scope, ReaderAnchor anchor, MediaRevisionId media,
        CancellationToken cancellation) => AccessAdmission.InChat(principal, scope, anchor.Chat,
        () => archive.ReadCompressedCopy(scope, anchor, media, principal.ApplicationUser, cancellation));

    private static AssistantRevision Revision(ReaderRevision revision, string? text) =>
        new(revision.Id, text, revision.SentAt, revision.EditedAt, revision.SeenAt, revision.Provenance, revision.Resolution,
            revision.Deleted, Attachments(revision.Media), PostLinks(revision.Text, revision.Entities));

    private static AssistantAttachmentReference[] Attachments(IReadOnlyList<ReaderMedia> media) =>
        media.Select(item => new AssistantAttachmentReference(item.Id, item.Name, item.Mime, item.State,
            item.HasRetainedOriginal, item.Transcript)).ToArray();

    private static AssistantPostLink[] PostLinks(string? text, IReadOnlyList<ArchivedTextEntity>? entities)
    {
        if (text is null || entities is null)
            return [];
        return entities.Where(entity => entity.Kind is ArchivedTextKind.Url or ArchivedTextKind.TextUrl &&
            entity.Offset >= 0 && entity.Length > 0 && entity.Offset <= text.Length - entity.Length)
            .Select(entity =>
            {
                string label = text.Substring(entity.Offset, entity.Length);
                return new AssistantPostLink(label, entity.Value ?? label);
            }).ToArray();
    }

    private string Coverage(Principal principal, AccountArchive scope, long chat) =>
        AccessAdmission.InChat(principal, scope, chat, () =>
            archive.ReadKnownCaptureGap(scope) ? "known_account_capture_gap" : "completeness_unverified");

    private static string ViewerLink(Uri viewer, Guid handle) => new Uri(viewer, $"/message-links/{handle:N}").AbsoluteUri;

    private static string? Clip(string? text) => text is { Length: > TextLimit }
        ? string.Concat(text.AsSpan(0, char.IsHighSurrogate(text[TextLimit - 1]) ? TextLimit - 1 : TextLimit), "…") : text;
}

internal sealed record AssistantMessage(long Chat, long Message, long Observation, string? Text, long? SentAt, long? EditedAt,
    long? ObservedAt, AssistantReply? Reply, bool Deleted, string Citation, IReadOnlyList<AssistantPostLink>? Links = null,
    IReadOnlyList<AssistantAttachmentReference>? Attachments = null);
internal sealed record AssistantPostLink(string Text, string Url);
internal sealed record AssistantReply(long Chat, long Message, string Citation);
internal sealed record AssistantSearch(IReadOnlyList<AssistantMessage> Messages, long? Next, string Evidence, string Coverage);
internal sealed record AssistantHistory(IReadOnlyList<AssistantMessage> Messages, ReaderAnchor? Older, ReaderAnchor? Newer, string Coverage);
internal sealed record CitedBriefMessage(AssistantEvidenceMessage Message, string Citation);
internal sealed record AssistantBriefEvidence(IReadOnlyList<CitedBriefMessage> Messages, long Through, long? Next, string Coverage);
internal sealed record AssistantRevision(long Observation, string? Text, long? SentAt, long? EditedAt, long? ObservedAt,
    ReaderProvenance Origin, ReaderResolution Resolution, bool Deleted, IReadOnlyList<AssistantAttachmentReference> Attachments,
    IReadOnlyList<AssistantPostLink> Links);
internal sealed record AssistantAttachmentReference(long MediaRevision, string? Filename, string? Mime, ReaderMediaAvailability Availability,
    bool HasRetainedOriginal, ReaderTranscriptSummary? Transcript);
internal sealed record AssistantRevisions(IReadOnlyList<AssistantRevision> Revisions, long? CurrentObservation, bool FirstSeenEdited,
    long? Next, string Citation, string Coverage);
