using System.Text.Json;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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
    private static readonly object Identifier = new { type = "string", pattern = "^[1-9][0-9]{0,18}$" };
    private static readonly object String = new { type = "string" };

    internal static IReadOnlyList<McpTool> Descriptions { get; } =
    [
        Describe(List, "List only the chats granted to this archive connection.", [], new { }),
        Describe(Search, "Search a permitted chat for captured messages. Use next as cursor to page with the same query.",
            ["account", "chat", "query"], new { account = Identifier, chat = Identifier, query = String, cursor = String }),
        Describe(History, "Read a chronological page or surrounding context. For before and after, use the older or newer cursor respectively.",
            ["account", "chat"], new { account = Identifier, chat = Identifier, message = Identifier, cursor = String,
                direction = new { type = "string", @enum = new[] { "latest", "before", "after", "around" } } }),
        Describe(Resolve, "Resolve an older Viewer citation under the current grant.", ["handle"], new { handle = String }),
        Describe(ArchiveMcpTopicTool.Name,
            "Resume an owner-tracked topic for this connection only. Follow next until a checkpoint is returned. " +
            "Do a fresh lookup when needsFreshLookup is true. To help the owner record a delivered answer in the Viewer, " +
            "provide JSON with a sources array. Each entry has the completed checkpoint and claims with text and evidence " +
            "(account, chat, message, observation and optional mediaRevision as quoted IDs). " +
            "Keep each claim independently supported by that entry's connection.",
            ["topic"], new { topic = new { type = "string", format = "uuid" }, cursor = String }),
    ];

    private static readonly IReadOnlyDictionary<string, McpTool> Tools = Descriptions.ToDictionary(tool => tool.Name, StringComparer.Ordinal);

    internal static bool Contains(string? name) => name is not null && Tools.ContainsKey(name);

    internal static object Read(AssistantArchiveReader reader, ArchiveConnectionIdentity connection, Principal principal, long revision,
        Uri origin, JsonElement parameters, CancellationToken cancellation)
    {
        var args = Get(parameters, "arguments");
        string name = GetString(parameters, "name") ?? throw new ArgumentException();
        var schema = Tools[name].InputSchema;
        if (args.ValueKind == JsonValueKind.Object && args.EnumerateObject().Any(field => !schema.Properties.TryGetProperty(field.Name, out _)))
            throw new ArgumentException();
        return name switch
        {
            List => reader.Chats(principal),
            Search => ReadSearch(reader, principal, origin, connection.Id, revision, args, cancellation),
            History => ReadHistory(reader, principal, origin, connection.Id, revision, args),
            Resolve => new { citation = reader.ResolveCitation(principal, origin,
                Guid.TryParseExact(GetString(args, "handle"), "N", out var value) ? value : throw new ArgumentException()) },
            _ => throw new ArgumentException(),
        };
    }

    private static object ReadSearch(AssistantArchiveReader reader, Principal principal, Uri origin, Guid connection, long revision,
        JsonElement args, CancellationToken cancellation)
    {
        long account = RequiredId(args, "account");
        long chat = RequiredId(args, "chat");
        string query = GetString(args, "query") ?? throw new ArgumentException();
        if (query.Length is 0 or > 256)
            throw new ArgumentException();
        string queryDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(query)));
        var scope = new ArchiveMcpPageCursor(connection, revision, account, chat, Search, queryDigest);
        long? after = OptionalString(args, "cursor") is { } cursor ? scope.Decode(cursor).Message : null;
        var result = reader.Search(principal, origin, account, chat, query, after, cancellation);
        return new { result.Messages, Next = result.Next is { } position ? scope.Encode(new(chat, position)) : null,
            result.Evidence, result.Coverage };
    }

    private static object ReadHistory(AssistantArchiveReader reader, Principal principal, Uri origin, Guid connection, long revision,
        JsonElement args)
    {
        var page = OptionalString(args, "direction") switch
        {
            null or "latest" => ReaderTimelinePage.Latest,
            "before" => ReaderTimelinePage.Before,
            "after" => ReaderTimelinePage.After,
            "around" => ReaderTimelinePage.Around,
            _ => throw new ArgumentException(),
        };
        long account = RequiredId(args, "account");
        long chat = RequiredId(args, "chat");
        long? message = OptionalId(args, "message");
        string? cursor = OptionalString(args, "cursor");
        var before = new ArchiveMcpPageCursor(connection, revision, account, chat, "before");
        var after = before with { Operation = "after" };
        var anchor = page switch
        {
            ReaderTimelinePage.Latest when message is null && cursor is null => null,
            ReaderTimelinePage.Around when message is { } id && cursor is null => new ReaderAnchor(chat, id),
            ReaderTimelinePage.Before when cursor is not null && message is null => before.Decode(cursor),
            ReaderTimelinePage.After when cursor is not null && message is null => after.Decode(cursor),
            _ => throw new ArgumentException(),
        };
        var result = reader.History(principal, origin, account, chat, page, anchor);
        return new { result.Messages, Older = result.Older is { } older ? before.Encode(older) : null,
            Newer = result.Newer is { } newer ? after.Encode(newer) : null, result.Coverage };
    }

    private static long RequiredId(JsonElement args, string name) => OptionalId(args, name) ?? throw new ArgumentException();

    private static long? OptionalId(JsonElement args, string name) => Get(args, name) switch
    {
        { ValueKind: JsonValueKind.Undefined } => null,
        { ValueKind: JsonValueKind.String } value when long.TryParse(value.GetString(), NumberStyles.None,
            CultureInfo.InvariantCulture, out long id) && id > 0 => id,
        _ => throw new ArgumentException(),
    };

    private static string? OptionalString(JsonElement args, string name) => Get(args, name) switch
    {
        { ValueKind: JsonValueKind.Undefined } => null,
        { ValueKind: JsonValueKind.String } value => value.GetString(),
        _ => throw new ArgumentException(),
    };

    private static McpTool Describe(string name, string description, string[] required, object properties) =>
        new(name, description, new McpInputSchema(JsonSerializer.SerializeToElement(properties), required),
            new { readOnlyHint = true, openWorldHint = false });

    internal sealed record McpTool(string Name, string Description, McpInputSchema InputSchema, object Annotations);

    internal sealed record McpInputSchema(JsonElement Properties, string[] Required)
    {
        public string Type => "object";
        public bool AdditionalProperties => false;
    }
}
