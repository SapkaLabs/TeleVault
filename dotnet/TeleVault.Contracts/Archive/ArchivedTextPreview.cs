using System.Text.Json;

namespace TeleVault.Worker.Storage;

internal static class ArchivedTextPreview
{
    internal static string? Conceal(string? text, string? entities)
    {
        if (string.IsNullOrEmpty(text) || entities is null)
            return text;
        try
        {
            return Conceal(text, JsonSerializer.Deserialize<ArchivedTextEntity[]>(entities) ?? []);
        }
        catch (JsonException) { }
        return "Contains hidden text";
    }

    internal static string? Conceal(string? text, IReadOnlyList<ArchivedTextEntity> entities) =>
        !string.IsNullOrEmpty(text) && entities.Any(item => item is { Kind: ArchivedTextKind.Spoiler }) ? "Contains hidden text" : text;
}
