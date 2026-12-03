using System.Text.Json;
using TeleVault.Application;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;
using static TeleVault.Worker.Assistant.ArchiveMcpSession;

namespace TeleVault.Worker.Assistant;

internal static class ArchiveMcpTopicTool
{
    internal const string Name = "archive_topic_resume";

    internal static ArchiveTopicId ParseTopic(JsonElement parameters) =>
        Guid.TryParseExact(GetString(Get(parameters, "arguments"), "topic"), "D", out var id) && id != Guid.Empty
            ? new(id) : throw new ArgumentException("Provide the tracked topic ID from the Viewer.");

    internal static (object Evidence, Action Admit) Read(ArchiveTopics topics, AssistantArchiveReader reader,
        ArchiveConnectionIdentity connection, Principal principal, long revision, Uri origin, ArchiveTopicId topic, JsonElement parameters,
        CancellationToken cancellation)
    {
        var args = Get(parameters, "arguments");
        if (args.EnumerateObject().Any(field => field.Name is not ("topic" or "cursor" or "connection")))
            throw new ArgumentException("Provide the tracked topic ID from the Viewer.");
        var requested = Get(args, "connection");
        if (requested.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.String))
            throw new ArgumentException("Provide the name of the selected connection.");
        if (requested.ValueKind == JsonValueKind.String && !connection.Name.Equals(requested.GetString(), StringComparison.OrdinalIgnoreCase))
            throw new ArchiveConnectionMismatchException();
        var cursor = Get(args, "cursor") switch
        {
            { ValueKind: JsonValueKind.Undefined } => null,
            { ValueKind: JsonValueKind.String } value => value.GetString(),
            _ => throw new ArgumentException("Invalid topic cursor."),
        };
        var (page, position) = topics.Resume(principal, connection, revision, topic.Value, cursor, cancellation);
        var references = page.PriorClaims.SelectMany(claim => claim.Evidence)
            .Select(reference => new ArchiveMessageReference(reference.Account, new(reference.Chat, reference.Message)))
            .Concat(page.Observations.Select(observation => new ArchiveMessageReference(observation.Account,
                new(observation.Chat, observation.Message)))).Distinct().ToArray();
        var links = reader.Citations(principal, origin, references, cancellation);
        string Citation(long account, long chat, long message) => links[new(account, new(chat, message))];

        var prior = page.PriorClaims.Select(claim => new
        {
            claim.Text,
            Evidence = claim.Evidence.Select(reference => new
            {
                reference.Account, reference.Chat, reference.Message, reference.Observation, reference.MediaRevision,
                Citation = Citation(reference.Account, reference.Chat, reference.Message),
            }).ToArray(),
        }).ToArray();
        var changes = page.Observations.Select(observation => new
        {
            observation.Account, observation.Chat, observation.Message, observation.Observation, observation.Text,
            observation.Deleted, observation.PreviouslyObserved, observation.SentAt, observation.EditedAt, observation.ObservedAt,
            Provenance = observation.Provenance.ToString().ToLowerInvariant(),
            Resolution = observation.Resolution.ToString().ToLowerInvariant(),
            Citation = Citation(observation.Account, observation.Chat, observation.Message),
        }).ToArray();
        return (new
        {
            Comparison = page.ConfirmedAt is null ? "no_delivered_answer" : "since_delivered_answer",
            page.ConfirmedAt,
            PriorClaims = prior,
            page.PriorEvidenceIncomplete,
            page.ScopeChanged,
            page.NeedsFreshLookup,
            Coverage = page.KnownCaptureGap ? "known_account_capture_gap" : "completeness_unverified",
            Observations = changes,
            Next = page.NextAfter.HasValue ? position : null,
            Checkpoint = page.NextAfter.HasValue ? null : position,
        }, () => topics.AdmitResume(principal, connection, revision, topic.Value, page));
    }
}
