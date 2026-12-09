using System.Security.Cryptography;
using System.Text.Json;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Assistant;

internal sealed record ArchiveMcpPageCursor(Guid Token, Guid Source, long Revision, long Account, long Chat, string Operation,
    string? QueryDigest = null, long? Message = null, long? Observation = null)
{
    private static readonly byte[] SigningKey = RandomNumberGenerator.GetBytes(32);

    internal static ArchiveMcpPageCursor For(ArchiveSourceIdentity source, string operation, long account = 0, long chat = 0,
        string? queryDigest = null, long? message = null, long? observation = null) =>
        new(source.Token.Id, source.Id, source.Revision, account, chat, operation, queryDigest, message, observation);

    internal string Encode(long position) => Encode(new Page(this, position, null));
    internal string Encode(ReaderAnchor anchor) => Encode(new Page(this, anchor.Message, anchor.Chat));
    internal string Encode(AssistantEvidenceWindow window) => Encode(new Page(this, window.Before, null, window.Through));

    private static string Encode(Page page)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(page);
        return Convert.ToBase64String(bytes) + "." + Convert.ToHexStringLower(HMACSHA256.HashData(SigningKey, bytes));
    }

    internal long DecodePosition(string cursor) => Decode(cursor) is { AnchorChat: null, Through: null } page
        ? page.Key : throw new ArgumentException("Invalid archive page cursor.");

    internal ReaderAnchor DecodeAnchor(string cursor) => Decode(cursor) is { AnchorChat: { } chat, Through: null } page
        ? new ReaderAnchor(chat, page.Key) : throw new ArgumentException("Invalid archive page cursor.");

    internal AssistantEvidenceWindow DecodeWindow(string cursor) => Decode(cursor) is { AnchorChat: null, Through: { } through } page
        ? new AssistantEvidenceWindow(through, page.Key) : throw new ArgumentException("Invalid archive page cursor.");

    private Page Decode(string cursor)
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
                return page;
        }
        catch (FormatException)
        {
            // Malformed tokens have the same response as tokens from other scopes.
        }
        throw new ArgumentException("Invalid archive page cursor.");
    }

    private sealed record Page(ArchiveMcpPageCursor Scope, long Key, long? AnchorChat, long? Through = null);
}
