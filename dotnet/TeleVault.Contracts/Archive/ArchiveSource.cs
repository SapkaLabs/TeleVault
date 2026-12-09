using TeleVault.Contracts;

namespace TeleVault.Worker.Storage;

internal readonly record struct ArchiveSourceId(Guid Value)
{
    internal static readonly ArchiveSourceId Default = new(new Guid("d4065ad0-6d0a-4c78-92a9-0fd49b548291"));
    internal const string DefaultName = "Default";
}

internal sealed record ArchiveSource(Guid Id, string Name, long Revision, IReadOnlyList<GrantedChat> Chats);
internal sealed record ArchiveSourceSettings(bool HasToken, bool DefaultEnabled, IReadOnlyList<ArchiveSource> Sources)
{
    public Guid DefaultSourceId => ArchiveSourceId.Default.Value;
}
internal sealed record ArchiveSourceSummary(Guid Id, string Name);
internal sealed record ArchiveSourceChatSummary(long Account, long Chat, string Name, string AccountName, ReaderPeerKind PeerKind);
internal sealed record AssistantAttachmentData(string? Filename, string? Mime, ReaderTranscriptSummary? Transcript, long? CompressedBytes);
internal sealed record ArchiveMcpToken(Guid Id, long Workspace, long User);
internal sealed record ArchiveSourceIdentity(ArchiveSourceId Source, ArchiveMcpToken Token, string Name, long Revision)
{
    internal Guid Id => Source.Value;
    internal long Workspace => Token.Workspace;
    internal long Owner => Token.User;
}
internal sealed class ArchiveConnectionConflictException : InvalidOperationException;
internal sealed class ArchiveConnectionUnavailableException : InvalidOperationException;
