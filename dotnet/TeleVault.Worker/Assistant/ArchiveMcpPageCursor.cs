using System.Security.Cryptography;
using System.Text.Json;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Assistant;

internal sealed record ArchiveMcpPageCursor(Guid Connection, long Revision, long Account, long Chat, string Operation, string? QueryDigest = null)
{
    private static readonly byte[] SigningKey = RandomNumberGenerator.GetBytes(32);

    internal string Encode(ReaderAnchor position)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Page(this, position));
        return Convert.ToBase64String(bytes) + "." + Convert.ToHexStringLower(HMACSHA256.HashData(SigningKey, bytes));
    }

    internal ReaderAnchor Decode(string cursor)
    {
        int separator = cursor.IndexOf('.');
        if (cursor.Length is > 2_048 || separator < 1 || cursor.Length - separator != 65)
            throw new ArgumentException("Invalid archive page cursor.");
        try
        {
            byte[] bytes = Convert.FromBase64String(cursor[..separator]);
            byte[] signature = Convert.FromHexString(cursor[(separator + 1)..]);
            if (CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(SigningKey, bytes), signature) &&
                JsonSerializer.Deserialize<Page>(bytes) is { } page && page.Scope == this)
                return page.Position;
        }
        catch (FormatException)
        {
            // Malformed tokens have the same response as tokens from other scopes.
        }
        throw new ArgumentException("Invalid archive page cursor.");
    }

    private sealed record Page(ArchiveMcpPageCursor Scope, ReaderAnchor Position);
}
