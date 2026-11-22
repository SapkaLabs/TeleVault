using System.Collections.Immutable;

namespace TeleVault.Worker.Storage;

internal sealed record DiscoveredTelegramChat(TelegramPeer Peer, string Name);
internal sealed record TelegramPolicyRevisions(long Desired, long Applied);
internal sealed record TelegramCatalogChat(long Id, string Name, bool Selected, TelegramPeer? Peer);
internal sealed record TelegramCatalogPage(TelegramPolicyRevisions Revisions, IReadOnlyList<TelegramCatalogChat> Chats, long? Next);
internal sealed record TelegramSelectionEdit(long Chat, bool Selected);
internal sealed record TelegramLivePlan(LiveCaptureAuthority Authority, bool HasSelection, bool PolicyPending,
    IReadOnlyList<long> Channels);
