# Schema 31 archive retention qualification

The retention migration under qualification was merged at `72b04680c3f742984381d6eec027f89b1040cdda`. The tests construct a synthetic schema 30 archive whose ledger ends at `20261126211823_VerifiedCompressedCopy`. Record the candidate commit alongside the results when executing the procedure. [Retention qualification #241](https://github.com/SapkaLabs/TeleVault/issues/241)

## Execution pending authorization

The tests create their own temporary archive directories and run the real SQLite migrator. Run this from the candidate checkout after the owner authorizes disposable migrations and application-starting tests.

```powershell
git rev-parse HEAD
dotnet test dotnet/TeleVault.Worker.Tests/TeleVault.Worker.Tests.csproj -c Release --filter "FullyQualifiedName~ExistingArchiveRetentionDrains|FullyQualifiedName~InterruptedRetentionUpgrade|FullyQualifiedName~PeriodicRetentionResumes" --logger "console;verbosity=detailed"
```

- Record counts before upgrade, immediately after, after each maintenance sweep and after an extra sweep. The fixture exceeds one cleanup batch to verify that subsequent sweeps drain it. The test prints SQLite query plans for the coverage and completed-work predicates introduced in schema 31.
- Record reusable SQLite pages, SQLite page size, physical database size and WAL size separately at each phase. A reusable page can be allocated to future writes inside the existing database file.
- Check the scoped timeline, revisions, search, grant-filtered replay, unresolved coverage warning, checkpoint, backfill cursor, verified WAV original, repair and exact publication acknowledgement. Check that repeated reconciliation keeps the receipt count stable.
- Confirm a failed upgrade rolls back to the predecessor ledger and retries, the SQLite backup and copied original restore successfully, and an interrupted maintenance transaction rolls back before the periodic worker drains the remaining jobs.

The candidate has source and compile-only validation. The assertions, SQLite plans, backup/restore, interruption behavior and storage measurements above remain unexecuted.
