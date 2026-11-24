namespace TeleVault.Worker.Storage;

internal static class TelegramAlias
{
    internal static string? Normalized(string? value) =>
        value is { Length: >= 1 and <= 32 } && value.All(character => char.IsAsciiLetterOrDigit(character) || character == '_')
            ? value.ToLowerInvariant() : null;
}
