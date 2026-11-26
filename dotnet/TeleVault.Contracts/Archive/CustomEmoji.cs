using System.Collections.Immutable;
using System.Globalization;

namespace TeleVault.Worker.Storage;

internal sealed record CapturedEmojiOriginal(long Document, ImmutableArray<byte> ProtectedReference)
{
    internal const int PerObservation = 32;
    internal const int MaximumBytes = 128 * 1024;

    internal static long? ReadId(string? value) =>
        long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long id) &&
        id != 0 && id.ToString(CultureInfo.InvariantCulture) == value ? id : null;

    internal static bool IsValid(ImmutableArray<CapturedEmojiOriginal> items) =>
        items.IsDefaultOrEmpty || items.Length <= PerObservation && items.All(item =>
            item.Document != 0 && !item.ProtectedReference.IsDefaultOrEmpty && item.ProtectedReference.Length <= 4096);
}

internal enum ReaderCustomEmojiFormat { Image, Video, Tgs }
internal sealed record ReaderCustomEmoji(long Media, ReaderCustomEmojiFormat Format, string? Fallback);
