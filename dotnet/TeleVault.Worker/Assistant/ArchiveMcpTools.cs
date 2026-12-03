using System.Text.Json;
using TeleVault.Application;
using TeleVault.Contracts;
using TeleVault.Worker.Storage;
using static TeleVault.Worker.Assistant.ArchiveMcpSession;

namespace TeleVault.Worker.Assistant;

internal static class ArchiveMcpTools
{
    private const string List = "archive_chats";
    private const string Search = "archive_search";
    private const string History = "archive_history";
    private const string Resolve = "archive_citation";
    private static readonly object Positive = new { type = "integer", minimum = 1 };
    private static readonly object String = new { type = "string" };

    internal static IReadOnlyList<object> Descriptions { get; } =
    [
        Describe(List, "List only the chats granted to this archive connection.", [], new { }),
        Describe(Search, "Search a permitted chat for captured messages. Use next as after to page; no matches do not prove absence.",
            ["account", "chat", "query"], new { account = Positive, chat = Positive, query = String, after = Positive }),
        Describe(History, "Read a bounded chronological page or context around a message. Use the returned older or newer anchor to page.",
            ["account", "chat"], new { account = Positive, chat = Positive, message = Positive, anchor_chat = Positive,
                direction = new { type = "string", @enum = new[] { "latest", "before", "after", "around" } } }),
        Describe(Resolve, "Resolve an older Viewer citation under the current grant.", ["handle"], new { handle = String }),
    ];

    internal static object Read(AssistantArchiveReader reader, Principal principal, Uri origin, JsonElement parameters,
        CancellationToken cancellation)
    {
        var args = Get(parameters, "arguments");
        if (args.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object))
            throw new ArgumentException();
        return GetString(parameters, "name") switch
        {
            List => reader.Chats(principal),
            Search => reader.Search(principal, origin, RequiredId(args, "account"), RequiredId(args, "chat"),
                GetString(args, "query") ?? throw new ArgumentException(), OptionalId(args, "after"), cancellation),
            History => ReadHistory(reader, principal, origin, args),
            Resolve => new { citation = reader.ResolveCitation(principal, origin,
                Guid.TryParseExact(GetString(args, "handle"), "N", out var value) ? value : throw new ArgumentException()) },
            _ => throw new ArgumentException(),
        };
    }

    private static AssistantHistory ReadHistory(AssistantArchiveReader reader, Principal principal, Uri origin, JsonElement args)
    {
        var page = GetString(args, "direction") switch
        {
            null or "latest" => ReaderTimelinePage.Latest,
            "before" => ReaderTimelinePage.Before,
            "after" => ReaderTimelinePage.After,
            "around" => ReaderTimelinePage.Around,
            _ => throw new ArgumentException(),
        };
        long chat = RequiredId(args, "chat");
        long? message = OptionalId(args, "message");
        long? anchorChat = OptionalId(args, "anchor_chat");
        if ((page == ReaderTimelinePage.Latest) != (message is null) || anchorChat is not null && message is null)
            throw new ArgumentException();
        return reader.History(principal, origin, RequiredId(args, "account"), chat, page,
            message is { } id ? new ReaderAnchor(anchorChat ?? chat, id) : null);
    }

    private static long RequiredId(JsonElement args, string name) => OptionalId(args, name) ?? throw new ArgumentException();

    private static long? OptionalId(JsonElement args, string name) => Get(args, name) switch
    {
        { ValueKind: JsonValueKind.Undefined } => null,
        { ValueKind: JsonValueKind.Number } value when value.TryGetInt64(out long id) && id > 0 => id,
        _ => throw new ArgumentException(),
    };

    private static object Describe(string name, string description, string[] required, object properties) =>
        new { name, description, inputSchema = new { type = "object", properties, required, additionalProperties = false },
            annotations = new { readOnlyHint = true, openWorldHint = false } };
}
