using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Browser;

internal static class ArchiveReaderEndpoints
{
    internal static void MapArchiveReader(this WebApplication app, OwnerBrowserAccess access, SqliteArchiveMetadata archive, IBinaryStore store)
    {
        app.MapGet("/api/v1/archive", (HttpRequest request) =>
            Read(access, request, workspace => archive.ReadReaderSnapshot(workspace)))
            .WithName("SnapshotArchive").WithSummary("Read the authorized archive summary and replay cursor");

        var conversation = app.MapGroup("/api/v1/accounts/{account:long}/chats/{chat:long}");
        conversation.MapGet("", (HttpRequest request, long account, long chat) =>
            Read(access, request, workspace => archive.ReadReaderSnapshot(workspace, (account, chat))))
            .WithName("SnapshotConversation").WithSummary("Read an authorized conversation and replay cursor");

        conversation.MapPut("/selection", async (HttpRequest request, long account, long chat, CancellationToken cancellation) =>
        {
            var grant = access.Authorize(BrowserAccessEndpoints.Bearer(request));
            var input = await BrowserAccessEndpoints.ReadBodyAsync<ReaderSelection>(request, cancellation);
            var scope = new AccountArchive(grant.Workspace, account);
            return grant.Admit(() => archive.TrySetTelegramSelection(scope, input.ExpectedRevision, [new TelegramSelectionEdit(chat, input.Selected)]))
                is null ? (IResult)TypedResults.Conflict() : TypedResults.NoContent();
        }).WithName("SetArchivedChatSelection").WithSummary("Change a chat's capture selection at the expected revision");

        var reader = app.MapGroup("/api/v1/reader");
        reader.MapGet("/accounts", (HttpRequest request) =>
            Read(access, request, archive.ReadReaderAccounts))
            .WithName("ListReaderAccounts").WithSummary("List accounts in the authorized archive");

        var accountReader = reader.MapGroup("/accounts/{account:long}");
        accountReader.MapGet("/chats", (HttpRequest request, long account, long? time, long? chat) =>
            Read(access, request, workspace =>
            {
                if (time.HasValue != chat.HasValue)
                    throw new ArgumentException("Supply both roster cursor fields.");
                var cursor = time is { } until && chat is { } last ? new ReaderRosterCursor(until, last) : null;
                return archive.ReadReaderRoster(new AccountArchive(workspace, account), cursor);
            })).WithName("ReadReaderRoster").WithSummary("List visible chats for one account");

        var chatReader = accountReader.MapGroup("/chats/{chat:long}");
        chatReader.MapPost("", async (HttpRequest request, long account, long chat, CancellationToken cancellation) =>
        {
            var grant = access.Authorize(BrowserAccessEndpoints.Bearer(request));
            var query = await BrowserAccessEndpoints.ReadBodyAsync<ReaderTimelineQuery>(request, cancellation);
            var timeline = archive.ReadReaderTimeline(new AccountArchive(grant.Workspace, account), chat, query);
            return grant.Admit(() => TypedResults.Ok(timeline));
        }).WithName("ReadConversationTimeline").WithSummary("Read a bounded conversation page or stable anchor");

        chatReader.MapGet("/media", (HttpRequest request, long account, long chat, long? after) =>
            Read(access, request, workspace => archive.ReadSharedMedia(new AccountArchive(workspace, account), chat, after)))
            .WithName("ReadConversationMedia").WithSummary("List media revisions in the selected conversation");

        chatReader.MapGet("/messages/{message:long}/history", (HttpRequest request, long account, long chat, long message, long? after) =>
            Read(access, request, workspace => archive.ReadReaderHistory(new AccountArchive(workspace, account), new ReaderAnchor(chat, message), after)))
            .WithName("ReadCapturedHistory").WithSummary("Read retained revisions of an authorized message");

        chatReader.MapGet("/messages/{message:long}/retained", (HttpRequest request, long account, long chat, long message, long? observation) =>
            Read(access, request, workspace => archive.ReadRetainedObservation(new AccountArchive(workspace, account),
                new ReaderAnchor(chat, message), observation)))
            .WithName("ReadRetainedObservation").WithSummary("Read an authorized retained message body");

        accountReader.MapPost("/search", async (HttpRequest request, long account, CancellationToken cancellation) =>
        {
            var grant = access.Authorize(BrowserAccessEndpoints.Bearer(request));
            var query = await BrowserAccessEndpoints.ReadBodyAsync<ReaderSearchQuery>(request, cancellation, 2048);
            var matches = archive.SearchReader(new AccountArchive(grant.Workspace, account), query);
            return grant.Admit(() => TypedResults.Ok(matches));
        }).WithName("SearchArchive").WithSummary("Search retained messages and chat names within one account");

        reader.MapGet("/preferences", (HttpRequest request) =>
            Read(access, request, archive.ReadReaderPreferences))
            .WithName("ReadReaderPreferences").WithSummary("Read the saved reader location and theme");

        reader.MapPut("/preferences", async (HttpRequest request, CancellationToken cancellation) =>
        {
            var grant = access.Authorize(BrowserAccessEndpoints.Bearer(request));
            var input = await BrowserAccessEndpoints.ReadBodyAsync<ReaderPreferenceChange>(request, cancellation);
            return grant.Admit(() => TypedResults.Ok(archive.SaveReaderPreferences(grant.Workspace, input)));
        }).WithName("SaveReaderPreferences").WithSummary("Save the authorized reader location or revision-checked theme");

        reader.MapGet("/storage", (HttpRequest request) =>
            Read(access, request, _ =>
            {
                long? free;
                try { free = store.AvailableBytes; }
                catch (IOException) { free = null; }
                string version = typeof(ArchiveWorkerHost).Assembly.GetName().Version!.ToString(3);
                return new ReaderStorage(archive.ReaderFolder, free, free is < SqliteArchiveMetadata.ArchiveVolumeReserve, version);
            })).WithName("ReadArchiveStorage").WithSummary("Read the selected archive location and media storage health");

        reader.MapGet("/storage/runtime", (HttpRequest request) =>
            Read(access, request, _ => archive.ReadRuntime()))
            .WithName("ReadSqliteRuntime").WithSummary("Read the storage runtime and active SQLite settings");
    }

    private static IResult Read<T>(OwnerBrowserAccess access, HttpRequest request, Func<long, T> read)
    {
        var grant = access.Authorize(BrowserAccessEndpoints.Bearer(request));
        var value = read(grant.Workspace);
        return grant.Admit(() => TypedResults.Ok(value));
    }

    private sealed record ReaderSelection(bool Selected, long ExpectedRevision);
    private sealed record ReaderStorage(string Folder, long? FreeBytes, bool LowSpace, string Version);
}
