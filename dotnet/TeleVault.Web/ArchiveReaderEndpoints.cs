using System.Globalization;
using TeleVault.Application;
using TeleVault.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Browser;

internal static class ArchiveReaderEndpoints
{
    internal static void MapArchiveReader(this WebApplication app, OwnerBrowserAccess access, ReaderOperations operations,
        DesktopOriginals? localFiles = null, OriginalRepairOperations? repair = null, DetailRecoveryOperations? recovery = null)
    {
        app.MapGet("/api/v1/archive", (HttpRequest request) =>
            Read(access, request, principal => operations.Snapshot(principal, principal.Workspace)))
            .WithName("SnapshotArchive").WithSummary("Read the authorized archive summary and replay cursor");

        var conversation = app.MapGroup("/api/v1/accounts/{account:long}/chats/{chat:long}");
        conversation.MapGet("", (HttpRequest request, long account, long chat) =>
            Read(access, request, principal => operations.Conversation(principal, Scope(principal, account), chat)))
            .WithName("SnapshotConversation").WithSummary("Read an authorized conversation and replay cursor");

        var reader = app.MapGroup("/api/v1/reader");
        reader.MapGet("/message-links/{handle}", (HttpRequest request, string handle) => Read(access, request, principal =>
        {
            if (!Guid.TryParseExact(handle, "N", out var link) || link == Guid.Empty)
                throw new KeyNotFoundException();
            return operations.ResolveArchivedMessageLink(principal, link);
        })).WithName("ResolveArchivedMessageLink").WithSummary("Resolve an opaque message link within the current archive grants");
        reader.MapGet("/wallpaper", (HttpRequest request) => Read(access, request, operations.ReadWallpaper))
            .WithName("ReadReaderWallpaper").WithSummary("Read the current reader’s conversation wallpaper");
        reader.MapPut("/wallpaper", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var principal = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var value = await BrowserAccessEndpoints.ReadBodyAsync<ReaderWallpaper>(request, cancellation, ReaderWallpaper.MaximumRequestBytes);
            operations.SetWallpaper(principal, value);
            return TypedResults.NoContent();
        }).WithName("SetReaderWallpaper").WithSummary("Set or reset the current reader’s conversation wallpaper");

        reader.MapGet("/notifications", (HttpRequest request) => Read(access, request, operations.ReadNotifications))
            .WithName("ReadReaderNotifications").WithSummary("Read opt-in for browser archive notifications");
        reader.MapPut("/notifications", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var principal = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var value = await BrowserAccessEndpoints.ReadBodyAsync<ReaderNotificationPreference>(request, cancellation);
            operations.SetNotifications(principal, value);
            return TypedResults.NoContent();
        }).WithName("SetReaderNotifications").WithSummary("Change opt-in for browser archive notifications");

        reader.MapGet("/statistics-preference", (HttpRequest request) => Read(access, request, operations.ReadStatisticsPreference))
            .WithName("ReadStatisticsMenuPreference").WithSummary("Read personal menu visibility and refresh interval for Viewer statistics");
        reader.MapPut("/statistics-preference", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var principal = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var value = await BrowserAccessEndpoints.ReadBodyAsync<ReaderStatisticsPreferenceChange>(request, cancellation);
            operations.SetStatisticsPreference(principal, value);
            return TypedResults.NoContent();
        }).WithName("SetStatisticsMenuPreference").WithSummary("Set the Viewer statistics menu visibility or refresh interval for this reader");

        reader.MapGet("/dashboard", (HttpRequest request, CancellationToken cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            var principal = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var dashboard = operations.Dashboard(principal, principal.Workspace);
            return principal.Admit(() => TypedResults.Ok(dashboard));
        }).WithName("ReadAccountDashboard").WithSummary("Read dashboard status for granted accounts");

        reader.MapGet("/accounts", (HttpRequest request) =>
            Read(access, request, principal => operations.Accounts(principal, principal.Workspace)))
            .WithName("ListReaderAccounts").WithSummary("List accounts in the authorized archive");

        var accountReader = reader.MapGroup("/accounts/{account:long}");
        accountReader.MapGet("/media/{media:long:min(1)}/thumbnail", (HttpRequest request, long account, long media) =>
        {
            var principal = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var jpeg = operations.Thumbnail(principal, Scope(principal, account), new(media));
            return principal.Admit(() => TypedResults.Bytes(jpeg, "image/jpeg"));
        }).WithName("ReadRetainedAttachmentThumbnail").WithSummary("Read a retained JPEG thumbnail for a granted chat")
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg")
            .Produces(StatusCodes.Status401Unauthorized).Produces(StatusCodes.Status404NotFound);

        accountReader.MapGet("/chats", (HttpRequest request, long account, long? time, long? chat, int? folder, bool? archived) =>
            Read(access, request, principal =>
            {
                if (time.HasValue != chat.HasValue)
                    throw new ArgumentException("Supply both roster cursor fields.");
                var cursor = time is { } until && chat is { } last ? new ReaderRosterCursor(until, last) : null;
                return operations.Roster(principal, Scope(principal, account), cursor, folder, archived == true);
            })).WithName("ReadReaderRoster").WithSummary("List visible chats for one account");

        accountReader.MapGet("/chat-groups", (HttpRequest request, long account, CancellationToken cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            return Read(access, request, principal => operations.ChatGroups(principal, Scope(principal, account)));
        }).WithName("ReadArchiveChatGroups").WithSummary("List captured chat folders and archived-chat count");

        accountReader.MapGet("/statistics", (HttpRequest request, long account, long? chat, bool? refresh, CancellationToken cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            return Read(access, request, principal => operations.Statistics(principal, Scope(principal, account), chat, refresh == true));
        }).WithName("ReadArchiveStatistics").WithSummary("Read statistics scoped to a granted account or chat");

        accountReader.MapGet("/changes", (HttpRequest request, long account, long? chat, string? kind, string? period,
            long? at, long? before, int? ordinal, string? beforeKind) => Read(access, request, principal =>
        {
            if ((kind is null) != (period is null) ||
                (at.HasValue || before.HasValue || ordinal.HasValue || beforeKind is not null) &&
                (!at.HasValue || !before.HasValue || !ordinal.HasValue || beforeKind is null))
                throw new ArgumentException("Supply complete change filters and page position.");
            var filters = kind is null ? null : new ReaderChangeFilters(ReadChangeKind(kind), ReadChangePeriod(period!));
            var cursor = at is { } time ? new ReaderChangeCursor(time, before!.Value, ordinal!.Value, ReadChangeKind(beforeKind!)) : null;
            return operations.Changes(principal, Scope(principal, account), new(chat, filters, cursor));
        })).WithName("ReadArchiveChanges").WithSummary("Read retained changes in one authorized account or chat");

        accountReader.MapPut("/changes/filters", async (HttpRequest request, long account, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var filters = await BrowserAccessEndpoints.ReadBodyAsync<ReaderChangeFilters>(request, cancellation);
            operations.SaveChangeFilters(grant, Scope(grant, account), filters);
            return TypedResults.NoContent();
        }).WithName("SaveArchiveChangeFilters").WithSummary("Save a reader’s filters for the account change feed");

        accountReader.MapPut("/changes/seen", async (HttpRequest request, long account, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var seen = await BrowserAccessEndpoints.ReadBodyAsync<ReaderChangeSeen>(request, cancellation);
            operations.MarkChangesSeen(grant, Scope(grant, account), seen.ThroughCommit);
            return TypedResults.NoContent();
        }).WithName("MarkArchiveChangesSeen").WithSummary("Mark one account’s change records seen through an admitted archive position");

        accountReader.MapPost("/telegram-message-link", async (HttpRequest request, long account, CancellationToken cancellation) =>
        {
            var principal = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var query = await BrowserAccessEndpoints.ReadBodyAsync<TelegramLinkRequest>(request, cancellation, 1024);
            var link = TelegramMessageLink.Parse(query.Link) ?? throw new ArgumentException("This is not a supported Telegram message link.");
            var anchor = operations.ResolveMessageLink(principal, Scope(principal, account), link, query.Chat, query.Topic);
            return principal.Admit(() => TypedResults.Ok(anchor));
        }).WithName("ResolveArchiveTelegramMessageLink").WithSummary("Resolve a Telegram message link against the granted archive");

        var chatReader = accountReader.MapGroup("/chats/{chat:long}");
        chatReader.MapPost("/messages/{message:long:min(1)}/link", (HttpRequest request, long account, long chat, long message) =>
            Read(access, request, principal => new { handle = operations.CreateArchivedMessageLink(principal,
                Scope(principal, account), new ReaderAnchor(chat, message)).ToString("N") }))
            .WithName("IssueArchivedMessageLink").WithSummary("Get the stable opaque handle for an authorized archived message");
        chatReader.MapPost("", async (HttpRequest request, long account, long chat, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var query = await BrowserAccessEndpoints.ReadBodyAsync<ReaderTimelineQuery>(request, cancellation);
            var timeline = operations.Timeline(grant, Scope(grant, account), chat, query);
            return grant.Admit(() => TypedResults.Ok(timeline));
        }).WithName("ReadConversationTimeline").WithSummary("Read a bounded conversation page or stable anchor");

        chatReader.MapGet("/calendar", (HttpRequest request, long account, long chat, string month, string zone, int? topic) =>
            Read(access, request, principal => operations.Calendar(principal, Scope(principal, account), chat,
                ReadCalendarDay(month + "-01"), ReadCalendarZone(zone), topic)))
            .WithName("ReadConversationCalendar").WithSummary("Mark days with captured messages in the display time zone");

        chatReader.MapGet("/calendar/jump", (HttpRequest request, long account, long chat, string? day, string zone, int? topic) =>
            Read(access, request, principal => operations.CalendarAnchor(principal, Scope(principal, account), chat,
                day is null ? null : ReadCalendarDay(day), ReadCalendarZone(zone), topic)))
            .WithName("FindConversationCalendarAnchor").WithSummary("Find the oldest captured message or the first on or after a display day");

        chatReader.MapGet("/media", (HttpRequest request, long account, long chat, long? after, string? category, string? filter, int? topic) =>
            Read(access, request, principal =>
            {
                var scope = Scope(principal, account);
                var gallery = operations.Media(principal, scope, chat, after, category switch
                {
                    null => null, "visual" => ReaderMediaCategory.Visual, "audio" => ReaderMediaCategory.Audio, "files" => ReaderMediaCategory.Files,
                    _ => throw new ArgumentException("Invalid shared media category."),
                }, filter, topic);
                return gallery with { LocalFileActions = localFiles?.Available(principal, scope) == true };
            }))
            .WithName("ReadConversationMedia").WithSummary("List media revisions in the selected conversation or captured forum topic");

        chatReader.MapGet("/pins", (HttpRequest request, long account, long chat, bool? current, long? before, int? topic) =>
            Read(access, request, principal => operations.Pins(principal, Scope(principal, account), chat, current == true, before, topic)))
            .WithName("ReadCapturedPins").WithSummary("Read current and older captured pins for an authorized chat or forum topic");

        chatReader.MapGet("/topics", (HttpRequest request, long account, long chat) =>
            Read(access, request, principal => operations.Forum(principal, Scope(principal, account), chat)))
            .WithName("ReadCapturedForumTopics").WithSummary("Read captured forum topics, message counts and verified topic icons for an authorized chat");

        chatReader.MapGet("/information", (HttpRequest request, long account, long chat, long? message, int? topic) =>
            Read(access, request, principal => operations.PeerInformation(principal, Scope(principal, account), chat, message, topic, request.HttpContext.RequestAborted)))
            .WithName("ReadArchivePeerInformation").WithSummary("Read captured chat or sender information from its granted account");

        chatReader.MapGet("/profile-photos", (HttpRequest request, long account, long chat, long? message, long? before, long? snapshot) =>
            Read(access, request, principal => operations.ProfilePhotos(principal, Scope(principal, account), chat, message, before, snapshot)))
            .WithName("ReadArchiveProfilePhotos").WithSummary("Read retained profile photos for a granted chat or captured sender");

        chatReader.MapGet("/group-profiles", (HttpRequest request, long account, long chat, long? after) =>
            Read(access, request, principal => operations.GroupProfiles(principal, Scope(principal, account), chat, after, request.HttpContext.RequestAborted)))
            .WithName("ReadArchivedGroupProfiles").WithSummary("Read archived profiles linked to an authorized Telegram group");

        chatReader.MapGet("/group-profiles/progress", (HttpRequest request, long account, long chat) =>
            Read(access, request, principal => operations.GroupProfileProgress(principal, Scope(principal, account), chat,
                request.HttpContext.RequestAborted)))
            .WithName("ReadArchivedGroupProfileProgress").WithSummary("Read capture progress for an authorized Telegram group");

        chatReader.MapGet("/group-profiles/{user:long}/history", (HttpRequest request, long account, long chat, long user, long? before) =>
            Read(access, request, principal => operations.GroupProfileHistory(principal, Scope(principal, account), chat, user, before, request.HttpContext.RequestAborted)))
            .WithName("ReadArchivedGroupProfileHistory").WithSummary("Read profile and membership observations for an authorized Telegram group");

        if (recovery is not null)
        {
            chatReader.MapGet("/detail-recovery", (HttpRequest request, long account, long chat) =>
                Read(access, request, principal => recovery.Status(principal, Scope(principal, account), chat)))
                .WithName("ReadDetailRecovery").WithSummary("Read the latest bounded detail recovery report for this chat");
            chatReader.MapPost("/detail-recovery", async (HttpRequest request, long account, long chat, CancellationToken cancellation) =>
            {
                var principal = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
                var selection = await BrowserAccessEndpoints.ReadBodyAsync<DetailRecoverySelection>(request, cancellation);
                var result = recovery.Queue(principal, Scope(principal, account), chat, selection);
                return principal.Admit(() => TypedResults.Ok(result));
            }).WithName("QueueDetailRecovery").WithSummary("Queue a bounded detail recovery batch in the original archive account");
        }

        chatReader.MapGet("/messages/{message:long}/information", (HttpRequest request, long account, long chat, long message) =>
            Read(access, request, principal =>
            {
                var scope = Scope(principal, account);
                return operations.MessageInformation(principal, scope, new(chat, message), request.HttpContext.RequestAborted) with
                {
                    LocalFileActions = localFiles?.Available(principal, scope) == true,
                    CanVerifyOriginal = repair?.Available(principal, scope) == true,
                };
            }))
            .WithName("ReadArchiveMessageInformation").WithSummary("Read retained message provenance and authorized attachment metadata");

        chatReader.MapGet("/messages/{message:long}/media/{media:long}/compressed-copy",
            (HttpRequest request, long account, long chat, long message, long media, CancellationToken cancellation) =>
            {
                var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
                var bytes = operations.CompressedCopy(grant, Scope(grant, account), new(chat, message), new(media), cancellation);
                return grant.Admit(() => TypedResults.File(bytes, "application/gzip", "archive-copy.gz"));
            }).WithName("ReadVerifiedCompressedCopy").WithSummary("Read a verified compressed copy for an authorized attachment");

        if (localFiles is not null)
            chatReader.MapPost("/messages/{message:long}/media/{media:long}/desktop", async Task<Results<Ok<DesktopOriginalResult>, NotFound, Conflict>> (
                HttpRequest request, long account, long chat, long message, long media, CancellationToken cancellation) =>
            {
                var principal = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
                var command = await BrowserAccessEndpoints.ReadBodyAsync<DesktopOriginalCommand>(request, cancellation);
                try
                {
                    var result = await localFiles.RunAsync(principal, Scope(principal, account), new(chat, message), new(media), command.Action, cancellation);
                    return principal.Admit(() => TypedResults.Ok(result));
                }
                catch (OriginalIntegrityException error) when (error.Fault == ArchiveJobCondition.OriginalMissing)
                {
                    return TypedResults.NotFound();
                }
                catch (OriginalIntegrityException) { return TypedResults.Conflict(); }
            }).WithName("UseLocalDesktopOriginal").WithSummary("Copy the archive path, open it, or reveal it on the owner’s desktop")
                .Produces(StatusCodes.Status400BadRequest).Produces(StatusCodes.Status401Unauthorized);

        if (repair is not null)
            chatReader.MapPost("/messages/{message:long}/media/{media:long}/verify", async (
                HttpRequest request, long account, long chat, long message, long media, CancellationToken cancellation) =>
            {
                var principal = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
                var result = await repair.CheckAsync(principal, Scope(principal, account), new(chat, message), new(media), cancellation);
                return principal.Admit(() => TypedResults.Ok(result));
            }).WithName("VerifyRetainedOriginal").WithSummary("Verify an archived original and recover missing display metadata");

        chatReader.MapGet("/messages/{message:long}/recordings/{recording:long}/transcript",
            (HttpRequest request, long account, long chat, long message, long recording, long? after) =>
                Read(access, request, principal => operations.Transcript(principal, Scope(principal, account), new(chat, message),
                    new MediaRevisionId(recording), after)))
            .WithName("ReadRecordingTranscript").WithSummary("Read retained transcript revisions for an authorized recording");

        chatReader.MapGet("/messages/{message:long}/history", (HttpRequest request, long account, long chat, long message, long? after, long? around) =>
            Read(access, request, principal =>
            {
                var scope = Scope(principal, account);
                return operations.History(principal, scope, new(chat, message), after, around) with
                {
                    CanVerifyOriginal = repair?.Available(principal, scope) == true,
                    LocalFileActions = localFiles?.Available(principal, scope) == true,
                };
            }))
            .WithName("ReadCapturedHistory").WithSummary("Read retained revisions of an authorized message, optionally around a selected revision");

        chatReader.MapGet("/messages/{message:long}/retained", (HttpRequest request, long account, long chat, long message, long? observation) =>
            Read(access, request, principal =>
            {
                var scope = Scope(principal, account);
                return operations.Retained(principal, scope, new(chat, message), observation) with
                {
                    CanVerifyOriginal = repair?.Available(principal, scope) == true,
                    LocalFileActions = localFiles?.Available(principal, scope) == true,
                };
            }))
            .WithName("ReadRetainedObservation").WithSummary("Read an authorized retained message body");

        chatReader.MapGet("/messages/{message:long}/poll-history", (HttpRequest request, long account, long chat, long message,
            long? batch, int? ordinal, CancellationToken cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            return Read(access, request, principal =>
            {
                if (batch.HasValue != ordinal.HasValue)
                    throw new ArgumentException("Supply both poll history cursor fields.");
                var cursor = batch is { } commit && ordinal is { } position ? new ReaderPollCursor(commit, position) : null;
                return operations.PollHistory(principal, Scope(principal, account), new ReaderAnchor(chat, message), cursor);
            });
        }).WithName("ReadPollHistory").WithSummary("Read the retained observations for an authorized message poll");

        chatReader.MapGet("/messages/{message:long}/reaction-history", (HttpRequest request, long account, long chat, long message,
            long? batch, int? ordinal, CancellationToken cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            return Read(access, request, principal =>
            {
                if (batch.HasValue != ordinal.HasValue)
                    throw new ArgumentException("Supply both reaction history cursor fields.");
                var cursor = batch is { } commit && ordinal is { } position ? new ReaderReactionCursor(commit, position) : null;
                return operations.ReactionHistory(principal, Scope(principal, account), new ReaderAnchor(chat, message), cursor);
            });
        }).WithName("ReadReactionHistory").WithSummary("Read retained reaction counts and observation times for an authorized message");

        chatReader.MapGet("/messages/{message:long}/previous-edit", (HttpRequest request, long account, long chat, long message, long current,
            CancellationToken cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            return Read(access, request, principal => new
            {
                previous = operations.PreviousEdit(principal, Scope(principal, account), new ReaderAnchor(chat, message), current),
            });
        }).WithName("ReadPreviousMessageEdit").WithSummary("Read the captured version preceding an authorized edit");

        chatReader.MapGet("/history-counts", (HttpRequest request, long account, long chat) =>
            Read(access, request, principal => operations.HistoryCounts(principal, Scope(principal, account), chat)))
            .WithName("ReadMessageHistoryCounts").WithSummary("Count retained edited and deleted messages in an authorized chat");

        chatReader.MapGet("/edited", (HttpRequest request, long account, long chat, string? text, long? time, long? after,
            CancellationToken cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            return Read(access, request, principal =>
            {
                if (time.HasValue != after.HasValue)
                    throw new ArgumentException("Supply both edited message cursor fields.");
                var cursor = time is { } stamp && after is { } observation ? new ReaderEditedCursor(stamp, observation) : null;
                return operations.EditedMessages(principal, Scope(principal, account), chat, text, cursor);
            });
        }).WithName("ReadEditedMessages").WithSummary("List retained edited messages in an authorized chat");

        chatReader.MapGet("/deleted", (HttpRequest request, long account, long chat, string? text, long? time, long? after,
            CancellationToken cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            return Read(access, request, principal =>
            {
                if (time.HasValue != after.HasValue)
                    throw new ArgumentException("Supply both deletion cursor fields.");
                var cursor = time is { } stamp && after is { } observation ? new ReaderDeletedCursor(stamp, observation) : null;
                return operations.DeletedMessages(principal, Scope(principal, account), chat, text, cursor);
            });
        }).WithName("ReadDeletedMessages").WithSummary("List messages with retained source deletions in an authorized chat");

        accountReader.MapPost("/search", async (HttpRequest request, long account, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var query = await BrowserAccessEndpoints.ReadBodyAsync<ReaderSearchQuery>(request, cancellation, 2048);
            var matches = operations.Search(grant, Scope(grant, account), query, cancellation);
            return grant.Admit(() => TypedResults.Ok(matches));
        }).WithName("SearchArchive").WithSummary("Search retained messages, chat names or tags within one account");

        reader.MapGet("/preferences", (HttpRequest request) =>
            Read(access, request, principal => operations.ReadPreferences(principal, principal.Workspace)))
            .WithName("ReadReaderPreferences").WithSummary("Read the saved reader location and theme");

        reader.MapPut("/preferences", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
            var input = await BrowserAccessEndpoints.ReadBodyAsync<ReaderPreferenceChange>(request, cancellation);
            return TypedResults.Ok(operations.SavePreferences(grant, grant.Workspace, input));
        }).WithName("SaveReaderPreferences").WithSummary("Save the authorized reader location or revision-checked theme");

        reader.MapGet("/storage", (HttpRequest request, bool? details) =>
            Read(access, request, principal => operations.Storage(principal, principal.Workspace, details == true)))
            .WithName("ReadArchiveStorage").WithSummary("Sample shared archive storage and optional owner diagnostics");

        reader.MapGet("/storage/runtime", (HttpRequest request) =>
            Read(access, request, principal => operations.ReadRuntime(principal, principal.Workspace)))
            .WithName("ReadSqliteRuntime").WithSummary("Read the storage runtime and active SQLite settings");
    }

    private static IResult Read<T>(OwnerBrowserAccess access, HttpRequest request, Func<Principal, T> read)
    {
        var grant = access.ResolvePrincipal(BrowserAccessEndpoints.Bearer(request));
        var value = read(grant);
        return grant.Admit(() => TypedResults.Ok(value));
    }

    private static AccountArchive Scope(Principal principal, long account) => new(principal.Workspace, account);

    private static ReaderChangeKind ReadChangeKind(string kind) => kind switch
    {
        "all" => ReaderChangeKind.All, "edit" => ReaderChangeKind.Edit, "deletion" => ReaderChangeKind.Deletion,
        "transcript" => ReaderChangeKind.Transcript, "reaction_withdrawal" => ReaderChangeKind.ReactionWithdrawal,
        _ => throw new ArgumentException("Invalid change kind."),
    };

    private static ReaderChangePeriod ReadChangePeriod(string period) => period switch
    {
        "all" => ReaderChangePeriod.All, "week" => ReaderChangePeriod.Week, "month" => ReaderChangePeriod.Month,
        _ => throw new ArgumentException("Invalid change period."),
    };

    private static DateOnly ReadCalendarDay(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result) &&
        result.Year is >= 2 and <= 9998 ? result : throw new ArgumentException("Enter a valid calendar date.");

    private static TimeZoneInfo ReadCalendarZone(string value) =>
        value.Length is > 0 and <= 128 && TimeZoneInfo.TryFindSystemTimeZoneById(value, out var zone)
            ? zone : throw new ArgumentException("Enter a valid display time zone.");

    /// <summary>A Telegram message URL to look up in the local archive.</summary>
    private sealed record TelegramLinkRequest(string Link, long? Chat = null, int? Topic = null);
}
