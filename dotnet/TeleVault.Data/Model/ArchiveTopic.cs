namespace TeleVault.Data;

internal sealed class ArchiveTopic : IWorkspaceRow
{
    public WorkspaceId WorkspaceId { get; init; }
    public ApplicationUserId OwnerId { get; init; }
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public string Connections { get; init; } = "";
    public string Delivered { get; set; } = "[]";
    public string Confirmations { get; set; } = "[]";
}
