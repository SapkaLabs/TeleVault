using System.Buffers;
using System.Globalization;
using System.Text;

namespace TeleVault.Worker.Storage;

internal static class ReaderTag
{
    internal static string? SearchPrefix(string token)
    {
        if (token.Length < 2 || token[0] is not ('#' or '$'))
            return null;

        var prefix = new StringBuilder();
        bool ended = false;
        foreach (var rune in token.AsSpan(1).EnumerateRunes())
        {
            if (!IsTokenCharacter(rune))
                return null;
            if (Rune.IsLetter(rune) || Rune.IsNumber(rune))
            {
                if (!ended)
                    prefix.Append(rune.ToString());
            }
            else if (prefix.Length != 0)
                ended = true;
        }

        return prefix.Length == 0 ? null : prefix.ToString();
    }

    internal static bool Contains(string body, string token)
    {
        int start = 0;
        while (start <= body.Length - token.Length)
        {
            int at = body.IndexOf(token, start, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
                return false;
            int end = at + token.Length;
            bool hasPrefix = at > 0 && Rune.DecodeLastFromUtf16(body.AsSpan(0, at), out var preceding, out _) == OperationStatus.Done
                && (IsTokenCharacter(preceding) || preceding.Value is '#' or '$');
            bool hasSuffix = end < body.Length && Rune.TryGetRuneAt(body, end, out var following) && IsTokenCharacter(following);
            if (!hasPrefix && !hasSuffix)
                return true;
            start = at + 1;
        }
        return false;
    }

    private static bool IsTokenCharacter(Rune rune) => rune.Value == '_' || Rune.IsLetter(rune) || Rune.IsNumber(rune) ||
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
}
