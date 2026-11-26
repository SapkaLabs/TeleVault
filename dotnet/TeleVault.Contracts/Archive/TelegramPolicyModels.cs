using System.Collections.Immutable;

namespace TeleVault.Worker.Storage;

internal sealed record DiscoveredTelegramChat(TelegramPeer Peer, string Name, string? Username = null,
    bool? Archived = null, IReadOnlyList<int>? Folders = null, bool? Forum = null, int? Participants = null,
    bool? Broadcast = null, DiscoveredPeerPhoto? Photo = null);
internal sealed record DiscoveredPeerPhoto(long Id, byte[]? Thumbnail);
internal sealed record DiscoveredTelegramFolder(int Id, string Name, string? Emoji);
internal sealed record TelegramFolderMembership(TelegramPeer Peer, IReadOnlyList<int> Folders);
internal sealed record TelegramFolderPage(IReadOnlyList<DiscoveredTelegramFolder> Folders, IReadOnlyList<TelegramFolderMembership> Memberships);
internal sealed record TelegramPolicyRevisions(long Desired, long Applied);
internal sealed record TelegramCatalogChat(long Id, string Name, bool Selected, TelegramPeer? Peer);
internal sealed record TelegramCatalogPage(TelegramPolicyRevisions Revisions, IReadOnlyList<TelegramCatalogChat> Chats, long? Next);
internal sealed record TelegramSelectionEdit(long Chat, bool Selected);
internal sealed record TelegramLivePlan(LiveCaptureAuthority Authority, bool HasSelection, bool PolicyPending,
    IReadOnlyList<long> Channels);
