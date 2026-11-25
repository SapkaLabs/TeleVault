namespace TeleVault.Worker.Storage;

/// <summary>One account grant or a grant for one chat within that account.</summary>
internal sealed record LocalReaderGrant(long Account, long? Chat);

/// <summary>The current authorization settings for a named local reader.</summary>
internal sealed record LocalReaderAccount(long Id, string Name, long Revision, bool Active, IReadOnlyList<LocalReaderGrant> Grants);

internal sealed class LocalReaderConflictException(string message) : InvalidOperationException(message);
