namespace TeleVault.Data;

internal sealed class ArchivedPeerProfile : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public PeerId PeerId { get; init; }
    public long Id { get; init; }
    public long ObservedAt { get; init; }
    public string? Bio { get; init; }
    public int? Participants { get; init; }
}

internal sealed class ArchivedPeerPhoto : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public PeerId PeerId { get; init; }
    public long Id { get; init; }
    public long SourcePhoto { get; init; }
    public long ObservedAt { get; init; }
    public byte[]? Thumbnail { get; init; }
}
