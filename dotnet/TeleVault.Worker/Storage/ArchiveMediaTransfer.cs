using System.Collections.Immutable;
using TeleVault.Worker.Telegram;

namespace TeleVault.Worker.Storage;

internal sealed record ArchiveMediaTransfer(MediaPublication Claim, LiveCaptureAuthority Authority, MediaRecoveryPhase Phase,
    MediaTransferProgress Prefix, long Checked, MediaChunk? VerificationChunk, TelegramOriginalRequest Source);

internal sealed record MediaTransferProgress(MediaObjectKey Key, long Length, ImmutableArray<byte> Digest);

/// <summary>Moves one authorized original through staging or verified publication.</summary>
internal sealed class ArchiveMediaDownloader(SqliteArchiveMetadata archive, IBinaryStore store)
{
    internal async Task<bool> DownloadAsync(LiveCaptureAuthority authority, ITelegramOriginalSource source)
    {
        if (archive.TryClaimMediaTransfer(authority, store.AvailableBytes) is not { } transfer)
            return false;

        using var finished = new CancellationTokenSource();
        var renewal = archive.RenewBulkClaimUntilAsync(authority, transfer.Claim.JobId, transfer.Claim.AttemptId, finished.Token);
        try
        {
            if (transfer.Phase == MediaRecoveryPhase.Publish)
            {
                store.MoveVerifiedStage(transfer.Prefix.Key, transfer.Prefix.Length);
                archive.TryCommitMediaVerification(transfer);
                return true;
            }

            if (transfer.Phase is MediaRecoveryPhase.VerifyStage or MediaRecoveryPhase.VerifyPublished)
            {
                store.VerifyTransferChunk(transfer.Prefix.Key, transfer.Prefix.Length, transfer.VerificationChunk,
                    published: transfer.Phase == MediaRecoveryPhase.VerifyPublished);
                archive.TryCommitMediaVerification(transfer);
                return true;
            }

            var bytes = await source.ReadOriginalChunkAsync(transfer.Source, transfer.Prefix.Length);
            MediaChunk? chunk = null;
            if (bytes.Bytes.Length != 0)
            {
                chunk = MediaChunk.FromBytes(transfer.Prefix.Length, bytes.Bytes);
                store.Stage(transfer.Prefix.Key, chunk, bytes.Bytes);
            }
            var preview = transfer.Prefix.Length == 0 ? OriginalPreviewTypes.FromPrefix(bytes.Bytes) : null;
            archive.TryCommitMediaChunk(transfer, chunk, bytes.Complete, bytes.ProtectedReference, preview);
        }
        catch (TelegramOriginalUnavailableException)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.HistoricalBytes);
        }
        catch (TelegramCaptureUnavailableException delay) when (!delay.FloodWait)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.Offline, delay.RetryAt);
        }
        catch (TelegramCaptureUnavailableException delay)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.Telegram, delay.RetryAt);
            throw;
        }
        catch (TelegramSourceAuthorizationLostException)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.Authorization);
            throw;
        }
        catch (IOException error) when ((uint)error.HResult is 0x80070070 or 0x80070027)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.StoragePressure);
        }
        catch (DirectoryNotFoundException)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.StorageMissing);
        }
        catch (FileNotFoundException)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.IntegrityRepair);
        }
        catch (InvalidDataException)
        {
            archive.DeferMediaTransfer(transfer, ArchiveJobCondition.IntegrityRepair);
        }
        catch (IOException)
        {
            archive.DeferMediaTransfer(transfer, null);
        }
        finally
        {
            await finished.CancelAsync();
            await renewal;
        }
        return true;
    }
}
