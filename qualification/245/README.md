# Original consolidation qualification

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

The fixtures use synthetic accounts and managed files. Record the candidate commit and the observed results from inventory, apply, interruption and retry. Applying consolidation to a live archive is a separate owner action. [Consolidation #245](https://github.com/SapkaLabs/TeleVault/issues/245)
