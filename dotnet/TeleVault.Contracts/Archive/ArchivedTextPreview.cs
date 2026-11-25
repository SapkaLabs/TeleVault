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
            if (JsonSerializer.Deserialize<ArchivedTextEntity[]>(entities)?.Any(item => item is { Kind: ArchivedTextKind.Spoiler }) != true)
                return text;
        }
        catch (JsonException) { }
        return "Contains hidden text";
    }
}
