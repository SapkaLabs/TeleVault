using System.Globalization;

namespace TeleVault.Worker.Storage;

internal abstract record TelegramMessageLink(int Message)
{
    internal sealed record Public(string Alias, int Post) : TelegramMessageLink(Post);
    internal sealed record Channel(long TelegramId, int Post) : TelegramMessageLink(Post);

    internal static TelegramMessageLink? Parse(string text)
    {
        if (text.Length is 0 or > 512)
            return null;
        text = text.Trim();
        if (text.StartsWith("t.me/", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("telegram.me/", StringComparison.OrdinalIgnoreCase))
            text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") ||
            uri.Host is not ("t.me" or "telegram.me") || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            return null;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts is ["c", var channel, ..] && parts.Length is 3 or 4 &&
            long.TryParse(channel, NumberStyles.None, CultureInfo.InvariantCulture, out long id) && id > 0 &&
            int.TryParse(parts[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int privatePost) && privatePost > 0)
            return new Channel(id, privatePost);
        if (parts is ["s", ..])
            parts = parts[1..];
        return parts.Length is 2 or 3 && TelegramAlias.Normalized(parts[0]) is { } alias && alias != "c" &&
            int.TryParse(parts[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int post) && post > 0
            ? new Public(alias, post) : null;
    }
}
