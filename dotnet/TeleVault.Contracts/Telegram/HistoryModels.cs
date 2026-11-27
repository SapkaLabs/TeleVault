using System.Collections.Immutable;
using TeleVault.Worker.Storage;

namespace TeleVault.Worker.Telegram;

internal sealed record TelegramHistoryRequest(TelegramPeer Peer, int Before, int UpperBound);

internal sealed record TelegramHistoryPage(TelegramHistoryRequest Request, int NextBefore, int UpperBound,
    ImmutableArray<CaptureInput> Inputs, CapturedPeerProfile? Profile = null, ImmutableArray<CapturedForumTopic> Topics = default,
    DiscoveredPeerPhoto? Avatar = null, GroupRosterObservation? Roster = null);

internal static class TelegramHistoryLimits
{
    internal const int PageSize = 64;
}
