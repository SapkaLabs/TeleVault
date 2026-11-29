using TeleVault.Contracts;
using TeleVault.Worker.Browser;
using TeleVault.Worker.Storage;

namespace TeleVault.Application;

internal sealed class OriginalConsolidation(IArchiveMetadata archive, IBinaryStore store, MediaProcessingService processing,
    PreparedChatExports exports)
{
    private const int PageSize = 32;
    private const int ReferenceBatchSize = 64;
    private int _activeScan;

    internal OriginalConsolidationReport Run(Principal principal, AccountArchive scope, bool apply, CancellationToken cancellation)
    {
        AccessAdmission.InAccount(principal, scope, () => true, WorkspaceRole.Owner);
        if (Interlocked.CompareExchange(ref _activeScan, 1, 0) != 0)
            throw new OriginalConsolidationBusyException();
        try
        {
            return apply
                ? exports.DuringArchiveFileMaintenance(scope, () => Scan(principal, scope, apply, cancellation))
                : Scan(principal, scope, apply, cancellation);
        }
        finally { Volatile.Write(ref _activeScan, 0); }
    }

    private OriginalConsolidationReport Scan(Principal principal, AccountArchive scope, bool apply, CancellationToken cancellation)
    {
        T Admit<T>(Func<T> operation) => AccessAdmission.InAccount(principal, scope, operation, WorkspaceRole.Owner);
        using var grant = principal.OpenStream();
        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(cancellation, grant.Revoked);
        var token = stopped.Token;
        if (apply && !processing.TryBeginOriginalMaintenance())
            throw new OriginalConsolidationBusyException();
        OriginalConsolidationAudit? audit = null;
        var outcome = OriginalConsolidationOutcome.Interrupted;
        try
        {
            if (apply)
                audit = Admit(() => archive.BeginOriginalConsolidation(scope, principal.ApplicationUser));
            var exclusions = Read(() => archive.CountOriginalConsolidationExclusions(scope, token));
            using var identities = archive.OpenOriginalDigestTally();
            long groups = 0, paths = 0, candidateBytes = 0, verified = 0, damaged = exclusions.UnverifiedOrDamaged;
            long verifiedDuplicates = 0, verifiedDuplicateBytes = 0;
            long skipped = 0, repointed = 0, deferred = 0, reclaimed = 0, reclaimedBytes = 0;
            OriginalDuplicateGroup? cursor = null;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var page = Read(() => archive.ReadOriginalDuplicateGroups(scope, cursor, PageSize, token));
                if (page.Count == 0)
                    break;
                foreach (var group in page)
                {
                    groups++;
                    paths += group.Paths - 1;
                    candidateBytes += (group.Paths - 1) * group.Length;
                    identities.Clear();
                    long after = 0;
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        var objects = Read(() => archive.ReadOriginalDuplicatePaths(scope, group, after, PageSize, token));
                        if (objects.Count == 0)
                            break;
                        foreach (long id in objects)
                        {
                            var candidate = Read(() => archive.ReadConsolidationCandidate(scope, id, group, token));
                            if (candidate is not { Manifest: { } source })
                            {
                                if (candidate is not null)
                                    damaged++;
                                skipped++;
                                continue;
                            }

                            SharedOriginals.VerifiedOriginalFile original;
                            try { original = SharedOriginals.Verify(store, source, token); }
                            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                            {
                                damaged++;
                                skipped++;
                                continue;
                            }
                            using (original)
                            {
                                verified++;
                                if (!identities.Add(original.Content.Sha256.AsSpan()))
                                {
                                    verifiedDuplicates++;
                                    verifiedDuplicateBytes += original.Content.Length;
                                }
                                if (apply)
                                {
                                    var result = Consolidate(principal, scope, id, source, original.Content, token);
                                    repointed += result.Attachments;
                                    if (result.State is OriginalConsolidationState.SourceChanged or OriginalConsolidationState.SurvivorChanged)
                                        skipped++;
                                }
                            }
                        }
                        after = objects[^1];
                    }
                }
                cursor = page[^1];
            }

            if (apply)
            {
                var originals = new SharedOriginals(archive, store);
                long after = 0;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    var page = originals.Reclaim(scope, after, PageSize, token, principal);
                    deferred += page.Deferred;
                    reclaimed += page.ReclaimedPaths;
                    reclaimedBytes += page.ReclaimedBytes;
                    if (page.Considered < PageSize)
                        break;
                    after = page.After;
                }
            }
            outcome = deferred > 0 ? OriginalConsolidationOutcome.CleanupDeferred : OriginalConsolidationOutcome.Completed;
            return Admit(() => new OriginalConsolidationReport(groups, paths, candidateBytes, verified, verifiedDuplicates,
                verifiedDuplicateBytes, damaged, exclusions.Active, skipped, repointed, deferred, reclaimed, reclaimedBytes));
        }
        catch (OperationCanceledException) when (grant.Revoked.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            throw new BrowserAccessExpiredException();
        }
        finally
        {
            try
            {
                if (audit is not null)
                    archive.FinishOriginalConsolidation(audit, outcome);
            }
            finally
            {
                if (apply)
                    processing.EndOriginalMaintenance();
            }
        }

        T Read<T>(Func<T> read)
        {
            Admit(() => true);
            token.ThrowIfCancellationRequested();
            return read();
        }
    }

    private OriginalConsolidationCommit Consolidate(Principal principal, AccountArchive scope, long id, MediaManifest source,
        OriginalContentIdentity content,
        CancellationToken cancellation)
    {
        int repointed = 0;
        for (int canonicalChanges = 0; canonicalChanges < 3;)
        {
            cancellation.ThrowIfCancellationRequested();
            var canonical = Admit(() => archive.FindCanonicalOriginal(scope, content));
            var alternate = canonical is not null && canonical.Key != source.Key ? canonical : null;
            var survivor = alternate?.Manifest;
            if (alternate is not null && survivor is null)
            {
                Reject(alternate, missing: false);
                canonicalChanges++;
                continue;
            }
            SharedOriginals.VerifiedOriginalFile? verified = null;
            try
            {
                if (survivor is not null)
                    verified = SharedOriginals.Verify(store, survivor, cancellation);
            }
            catch (Exception error) when (error is FileNotFoundException or InvalidDataException or EndOfStreamException &&
                OriginalOperations.VolumeAvailable(store))
            {
                Reject(alternate!, missing: error is FileNotFoundException);
                canonicalChanges++;
                continue;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return new(OriginalConsolidationState.SurvivorChanged, repointed);
            }

            using (verified)
            {
                if (verified is not null && !verified.Content.Matches(content))
                {
                    Reject(alternate!, missing: false);
                    canonicalChanges++;
                    continue;
                }
                OriginalConsolidationCommit result;
                do
                {
                    cancellation.ThrowIfCancellationRequested();
                    result = Admit(() => archive.ConsolidateVerifiedOriginal(scope, id,
                        new(source, content, survivor), ReferenceBatchSize));
                    repointed += result.Attachments;
                }
                while (result.State == OriginalConsolidationState.Repointed && result.Attachments == ReferenceBatchSize);
                if (result.State == OriginalConsolidationState.SourceChanged && repointed > 0)
                    return new(OriginalConsolidationState.Repointed, repointed);
                if (result.State != OriginalConsolidationState.SurvivorChanged)
                    return new(result.State, repointed);
            }
            canonicalChanges++;
        }
        return new(OriginalConsolidationState.SurvivorChanged, repointed);

        T Admit<T>(Func<T> operation) => AccessAdmission.InAccount(principal, scope, operation, WorkspaceRole.Owner);

        void Reject(CanonicalOriginal expected, bool missing) => Admit(() =>
        {
            cancellation.ThrowIfCancellationRequested();
            archive.RejectCanonicalOriginal(scope, content, expected, missing);
            return true;
        });
    }
}

internal sealed class OriginalConsolidationBusyException : InvalidOperationException;
