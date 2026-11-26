namespace TeleVault.Data;

internal sealed class ArchivedPin : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public long Id { get; init; }
    public PeerId PeerId { get; init; }
    public SourceMessageId SourceId { get; init; }
    public CaptureBatchId BatchId { get; init; }
    public CaptureBatch Batch { get; init; } = null!;
    public bool Pinned { get; init; }
    public bool Changed { get; init; }
    public int? Pts { get; init; }
}
