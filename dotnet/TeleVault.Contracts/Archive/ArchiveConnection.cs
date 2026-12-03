using TeleVault.Contracts;

namespace TeleVault.Worker.Storage;

internal sealed record ArchiveConnection(Guid Id, string Name, long Revision, bool Active, IReadOnlyList<GrantedChat> Chats);
internal sealed record CreatedArchiveConnection(ArchiveConnection Connection, string Credential);
internal sealed record ArchiveConnectionIdentity(Guid Id, long Workspace, long Reader, long Owner, string Name);
internal sealed class ArchiveConnectionConflictException : InvalidOperationException;
internal sealed class ArchiveConnectionUnavailableException : InvalidOperationException;
