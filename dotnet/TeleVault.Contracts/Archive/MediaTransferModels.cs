using System.Collections.Immutable;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Storage;

internal sealed record MediaChatTarget(long Chat, TelegramPeer Peer, ImmutableArray<byte> ProtectedPeers);

internal readonly record struct MediaClaimResult(ArchiveMediaTransfer? Transfer, bool Parked = false);

internal sealed record ArchiveMediaTransfer(MediaPublication Claim, LiveCaptureAuthority Authority, MediaRecoveryPhase Phase,
    MediaTransferProgress Prefix, long Checked, MediaChunk? VerificationChunk, TelegramOriginalRequest Source);

internal sealed record MediaTransferProgress(MediaObjectKey Key, long Length, ImmutableArray<byte> Digest);
