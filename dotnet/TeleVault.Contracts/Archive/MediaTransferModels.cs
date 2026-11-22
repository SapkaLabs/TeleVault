using System.Collections.Immutable;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Storage;

internal sealed record ArchiveMediaTransfer(MediaPublication Claim, LiveCaptureAuthority Authority, MediaRecoveryPhase Phase,
    MediaTransferProgress Prefix, long Checked, MediaChunk? VerificationChunk, TelegramOriginalRequest Source);

internal sealed record MediaTransferProgress(MediaObjectKey Key, long Length, ImmutableArray<byte> Digest);
