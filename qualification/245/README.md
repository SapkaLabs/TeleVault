# Original consolidation qualification

Opening an existing archive with schema 35 schedules a single startup pass per Telegram account with retained originals. The worker verifies the existing files against their recorded checksums in the background, indexes verified originals, and shares byte-identical files within each account. It checkpoints progress in SQLite so a restart can resume an unfinished pass. Fresh archives have no startup backlog. New downloads use the shared-original index automatically.

Files that are temporarily unavailable or have active work are retried separately while the initial pass continues. The pass skips originals with confirmed missing or damaged bytes and keeps their archive records. Retired files that still have open readers are eligible for background cleanup after those readers close.

The archive owner can request an inventory or apply consolidation to one Telegram account using the local Viewer API. Both operations require a current owner session for the entire account. Use the Viewer origin and its normal authorization header.

| Method | Route | Effect |
| --- | --- | --- |
| GET | `/api/v1/work/accounts/{account}/original-consolidation` | Read candidate metadata and verify the retained files. |
| POST | `/api/v1/work/accounts/{account}/original-consolidation` | Recheck the files, update attachment references in batches, and remove eligible retired paths. |

The candidate totals group paths by length so that equal bytes acquired with different chunk boundaries are considered. They estimate possible savings. Consolidation checks every candidate against its recorded chunk checksums, then compares the SHA-256 digest and length of the complete files. Verified duplicate paths and bytes count only matching file contents. The report also counts verified, unverified or damaged, skipped, and active-work exclusions. Reclaimed bytes are the lengths of files unlinked by that request. Periodic cleanup can reclaim other retired paths concurrently. A repeat after an interrupted unlink may finish the metadata cleanup and report zero bytes for the already-absent file.

Inventory or apply returns HTTP 409 while another scan is in progress. An in-progress export or media processing operation can also return HTTP 409 on apply. An already-open original retains its path until the reader releases it. Later requests can reclaim deferred paths after open readers or file access problems clear. Inventory and apply page through only the selected account. The report contains counts and bytes. Apply records the initiating owner and operation outcome in the archive audit. Digest tallying uses bounded temporary SQLite storage outside the archive.

## Disposable qualification pending authorization

After the owner authorizes application-starting tests, run the consolidation fixtures in [ApplicationIsolationTests.OriginalConsolidation.cs](../../dotnet/TeleVault.Worker.Tests/ApplicationIsolationTests.OriginalConsolidation.cs).

```powershell
dotnet test dotnet/TeleVault.Worker.Tests/TeleVault.Worker.Tests.csproj -c Release --filter "FullyQualifiedName~Consolidation"
```

The fixtures use synthetic accounts and managed files. Record the candidate commit and the observed results from inventory, apply, interruption and retry. Verify that the startup pass resumes after reopening the archive and that subsequent starts leave the completed pass alone. Opening the live archive in the new build will start the pass there. [Consolidation #245](https://github.com/SapkaLabs/TeleVault/issues/245)
