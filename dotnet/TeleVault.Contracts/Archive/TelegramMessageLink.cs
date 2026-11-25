using System.Globalization;
using System.Web;

namespace TeleVault.Worker.Storage;

internal abstract record TelegramMessageLink(int Message, int? Thread)
{
    internal sealed record Public(string Alias, int Post, int? Thread = null) : TelegramMessageLink(Post, Thread);
    internal sealed record Channel(long TelegramId, int Post, int? Thread = null) : TelegramMessageLink(Post, Thread);

    internal static TelegramMessageLink? Parse(string? text)
    {
        if (text is null || text.Length is 0 or > 512)
            return null;
        text = text.Trim();
        if (text.StartsWith("t.me/", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("telegram.me/", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("telegram.dog/", StringComparison.OrdinalIgnoreCase))
            text = "https://" + text;
        if (text.StartsWith("tg:", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("tg://", StringComparison.OrdinalIgnoreCase))
            text = text.Insert(3, "//");
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            return null;

        var query = HttpUtility.ParseQueryString(uri.Query);
        var flags = query.GetValues(null);
        // A channel comment identifies a message in a different peer.
        if (query["comment"] is not null || flags?.Contains("comment", StringComparer.OrdinalIgnoreCase) == true ||
            flags?.Contains("thread", StringComparer.OrdinalIgnoreCase) == true)
            return null;
        int? thread = null;
        if (query["thread"] is { } requested)
        {
            if (!PositiveInt(requested, out int value))
                return null;
            thread = value;
        }
        if (uri.Scheme == "tg")
        {
            if (uri.AbsolutePath is not ("" or "/") || !PositiveInt(query["post"], out int appPost))
                return null;
            return uri.Host switch
            {
                "resolve" when TelegramAlias.Normalized(query["domain"]) is { } name => new Public(name, appPost, thread),
                "privatepost" when PositiveChannel(query["channel"], out long channel) => new Channel(channel, appPost, thread),
                _ => null,
            };
        }
        if (uri.Scheme is not ("https" or "http") || uri.Host is not ("t.me" or "telegram.me" or "telegram.dog"))
            return null;

        var parts = uri.AbsolutePath.Trim('/').Split('/');
        if (parts is ["c", var id, ..])
            return PositiveChannel(id, out long peer) && TryPathTarget(parts.AsSpan(2), thread, out int privatePost, out var privateThread)
                ? new Channel(peer, privatePost, privateThread) : null;
        int first = parts[0] == "s" ? 1 : 0;
        return parts.Length > first && TelegramAlias.Normalized(parts[first]) is { } alias && alias != "c" &&
            TryPathTarget(parts.AsSpan(first + 1), thread, out int post, out var publicThread) ? new Public(alias, post, publicThread) : null;
    }

    private static bool TryPathTarget(ReadOnlySpan<string> path, int? queryThread, out int post, out int? thread)
    {
        post = 0;
        thread = queryThread;
        if (path.Length is not (1 or 2) || !PositiveInt(path[^1], out post))
            return false;
        if (path.Length == 1)
            return true;
        if (!PositiveInt(path[0], out int pathThread) || queryThread is { } requested && requested != pathThread)
            return false;
        thread = pathThread;
        return true;
    }

    private static bool PositiveInt(string? text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;

    private static bool PositiveChannel(string? text, out long value) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;
}
