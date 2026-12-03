using TeleVault.Contracts;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class AssistantArchiveReader(ReaderOperations reader, IArchiveMetadata archive)
{
    private const int TextLimit = 2_000;

    internal IReadOnlyList<AssistantChat> Chats(Principal principal) =>
        reader.Snapshot(principal, principal.Workspace).Chats
            .Select(chat => new AssistantChat(chat.Account, chat.Chat, chat.Name, chat.AccountName)).ToArray();

    internal AssistantBriefEvidence BriefEvidence(Principal principal, Uri viewer, long? before, CancellationToken cancellation) =>
        AccessAdmission.InWorkspace(principal, principal.Workspace, () =>
        {
            var page = archive.ReadAssistantBriefEvidence(principal, before, cancellation);
            string coverage = page.KnownAccountCaptureGap ? "known_account_capture_gap" : "completeness_unverified";
            if (page.Messages.Count == 0)
                return new AssistantBriefEvidence([], null, coverage);
            var references = page.Messages.Select(row => new ArchiveMessageReference(row.Account, new(row.Chat, row.Message))).ToArray();
            var links = Citations(principal, viewer, references, cancellation);
            return new AssistantBriefEvidence(page.Messages.Select((row, index) => new CitedBriefMessage(row with { Text = Clip(row.Text) },
                links[references[index]])).ToArray(), page.Next, coverage);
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
        return new AssistantSearch(result.Messages.Select(hit => new AssistantMessage(hit.Anchor.Chat, hit.Anchor.Message,
            hit.Observation, Clip(hit.Text), hit.SentAt, null, null, null, hit.Deleted,
            Citation(principal, scope, hit.Anchor, viewer))).ToArray(),
            result.Next, result.Messages.Count > 0 ? "matches" : result.MessageCount == 0 ? "no_matches" : "page_exhausted",
            Coverage(principal, scope, chat));
    }

    internal AssistantHistory History(Principal principal, Uri viewer, long account, long chat, ReaderTimelinePage direction, ReaderAnchor? anchor)
    {
        var scope = new AccountArchive(principal.Workspace, account);
        if (anchor is { } boundary)
            AccessAdmission.InChat(principal, scope, boundary.Chat, () => true);
        var timeline = reader.Timeline(principal, scope, chat, new(direction, anchor));
        if (direction == ReaderTimelinePage.Around && !timeline.Rows.Any(row => row.Anchor == anchor))
            throw new KeyNotFoundException();
        return new AssistantHistory(timeline.Rows.Select(row =>
        {
            var reply = row.Reply?.Anchor is { } replyAnchor
                ? new AssistantReply(replyAnchor.Chat, replyAnchor.Message, Citation(principal, scope, replyAnchor, viewer))
                : null;
            return new AssistantMessage(row.Anchor.Chat, row.Anchor.Message, row.Observation, Clip(row.Text), row.SentAt,
                row.EditedAt, row.ObservedAt, reply, row.Deleted, Citation(principal, scope, row.Anchor, viewer));
        }).ToArray(),
            timeline.Older ? timeline.Rows[0].Anchor : null,
            timeline.Newer ? timeline.Rows[^1].Anchor : null,
            Coverage(principal, scope, chat));
    }

    internal string ResolveCitation(Principal principal, Uri viewer, Guid handle)
    {
        reader.ResolveArchivedMessageLink(principal, handle);
        return ViewerLink(viewer, handle);
    }

    internal AssistantRevisions Revisions(Principal principal, Uri viewer, long account, ReaderAnchor anchor, long? after, long? around,
        CancellationToken cancellation)
    {
        var scope = new AccountArchive(principal.Workspace, account);
        var page = reader.History(principal, scope, anchor, after, around);
        var reference = new ArchiveMessageReference(account, anchor);
        string citation = Citations(principal, viewer, [reference], cancellation)[reference];
        return new AssistantRevisions(page.Revisions.Select(revision => new AssistantRevision(revision.Id, Clip(revision.Text),
            revision.SentAt, revision.EditedAt, revision.SeenAt, revision.Provenance, revision.Resolution, revision.Deleted)).ToArray(),
            page.CurrentObservation, page.FirstSeenEdited, page.Next, citation, Coverage(principal, scope, anchor.Chat));
    }

    internal string Citation(Principal principal, AccountArchive scope, ReaderAnchor anchor, Uri viewer) =>
        ViewerLink(viewer, reader.CreateArchivedMessageLink(principal, scope, anchor));

    private string Coverage(Principal principal, AccountArchive scope, long chat) =>
        AccessAdmission.InChat(principal, scope, chat, () =>
            archive.ReadKnownCaptureGap(scope) ? "known_account_capture_gap" : "completeness_unverified");

    private static string ViewerLink(Uri viewer, Guid handle) => new Uri(viewer, $"/message-links/{handle:N}").AbsoluteUri;

    private static string? Clip(string? text) => text is { Length: > TextLimit }
        ? string.Concat(text.AsSpan(0, char.IsHighSurrogate(text[TextLimit - 1]) ? TextLimit - 1 : TextLimit), "…") : text;
}

internal sealed record AssistantChat(long Account, long Chat, string Name, string AccountName);
internal sealed record AssistantMessage(long Chat, long Message, long Observation, string? Text, long? SentAt, long? EditedAt,
    long? ObservedAt, AssistantReply? Reply, bool Deleted, string Citation);
internal sealed record AssistantReply(long Chat, long Message, string Citation);
internal sealed record AssistantSearch(IReadOnlyList<AssistantMessage> Messages, long? Next, string Evidence, string Coverage);
internal sealed record AssistantHistory(IReadOnlyList<AssistantMessage> Messages, ReaderAnchor? Older, ReaderAnchor? Newer, string Coverage);
internal sealed record CitedBriefMessage(AssistantEvidenceMessage Message, string Citation);
internal sealed record AssistantBriefEvidence(IReadOnlyList<CitedBriefMessage> Messages, long? Next, string Coverage);
internal sealed record AssistantRevision(long Observation, string? Text, long? SentAt, long? EditedAt, long? ObservedAt,
    ReaderProvenance Origin, ReaderResolution Resolution, bool Deleted);
internal sealed record AssistantRevisions(IReadOnlyList<AssistantRevision> Revisions, long? CurrentObservation, bool FirstSeenEdited,
    long? Next, string Citation, string Coverage);
