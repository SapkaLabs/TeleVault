using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TeleVault.Worker.Storage;

internal enum ArchivedReactionKind { Emoji, CustomEmoji, Paid }

internal sealed record ArchivedReactionCount(ArchivedReactionKind Kind, string Value, int Count);

internal sealed record ArchiveReactionSet
{
    internal const int MaximumKinds = 128;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) },
    };

    internal ArchiveReactionSet(IEnumerable<ArchivedReactionCount> counts)
    {
        var items = counts.Take(MaximumKinds + 1).ToArray();
        if (items.Length > MaximumKinds || items.Any(row => row.Count < 0 || !ValidValue(row)) ||
            items.Select(row => (row.Kind, row.Value)).Distinct().Count() != items.Length)
            throw new ArgumentException("Invalid captured reaction counts.", nameof(counts));
        Counts = [.. items.Where(row => row.Count > 0).OrderBy(row => row.Kind).ThenBy(row => row.Value, StringComparer.Ordinal)];
    }

    internal ImmutableArray<ArchivedReactionCount> Counts { get; }

    internal string ToArchiveJson() => JsonSerializer.Serialize(Counts, Json);

    internal static ImmutableArray<ArchivedReactionCount> FromArchiveJson(string counts) =>
        JsonSerializer.Deserialize<ImmutableArray<ArchivedReactionCount>>(counts, Json);

    private static bool ValidValue(ArchivedReactionCount row) => row.Kind switch
    {
        ArchivedReactionKind.Emoji => row.Value is { Length: > 0 and <= 32 } &&
            Encoding.UTF8.GetByteCount(row.Value) <= 64 && !row.Value.Any(char.IsControl),
        ArchivedReactionKind.CustomEmoji => long.TryParse(row.Value, NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out var id) && id != 0 && id.ToString(CultureInfo.InvariantCulture) == row.Value,
        ArchivedReactionKind.Paid => row.Value == "star",
        _ => false,
    };
}
