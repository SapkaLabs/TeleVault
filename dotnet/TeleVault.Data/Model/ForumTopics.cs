namespace TeleVault.Data;

internal sealed class ArchivedForumTopic : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public long Id { get; init; }
    public PeerId PeerId { get; init; }
    public int Topic { get; init; }
    public CaptureBatchId BatchId { get; init; }
    public string? Title { get; init; }
    public int? IconColor { get; init; }
    public long? Emoji { get; init; }
    public bool? Closed { get; init; }
    public bool? Pinned { get; init; }
}
