using TeleVault.Worker.Storage;

namespace TeleVault.Data;

internal sealed class GroupProfile : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public PeerId GroupId { get; init; }
    public SourcePeerId UserId { get; init; }
    public bool SeenInMessages { get; set; }
    public bool SeenInMembership { get; set; }
    public GroupMembership LastKnownMembership { get; set; }
    public long MembershipBatch { get; set; }
    public long MembershipEffectiveAt { get; set; }
    public bool ProfileHistoryStarted { get; set; }
    public string? Name { get; set; }
    public string? Username { get; set; }
    public string? Bio { get; set; }
    public long? PhotoId { get; set; }
    public byte[]? Thumbnail { get; set; }
}

internal sealed class GroupProfileChange : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public PeerId GroupId { get; init; }
    public SourcePeerId UserId { get; init; }
    public long Id { get; init; }
    public long ObservedAt { get; init; }
    public long? SourceAt { get; init; }
    public GroupProfileEvidence Evidence { get; init; }
    public GroupMembership? Membership { get; init; }
    public string? Name { get; init; }
    public string? Username { get; init; }
    public string? Bio { get; init; }
    public byte[]? Thumbnail { get; init; }
}

internal sealed class GroupRosterState : IAccountRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public TelegramAccountId AccountId { get; init; }
    public PeerId GroupId { get; init; }
    public GroupRosterCoverage Coverage { get; set; }
    public long Batch { get; set; }
    public int? Version { get; set; }
}
