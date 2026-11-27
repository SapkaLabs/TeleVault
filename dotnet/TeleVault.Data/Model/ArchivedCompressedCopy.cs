using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed class ArchivedCompressedCopy : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public MediaRevisionId MediaId { get; init; }
    public Guid Delivery { get; init; }
    public long InputBytes { get; init; }
    public long OutputBytes { get; init; }
    public long VerifiedAt { get; init; }
    public byte[] Content { get; init; } = [];
}
