# .NET 11 archive storage

TeleVault creates the fresh archive through the SQLite provider's EF Core migrations. The shared Data project owns the scoped entities, context and archive operations. SQLite owns the migrations, writer lease, connection settings and FTS5. The provider checks the archive header, migration ledger and identity read-only before opening a writer. The Windows owner uses WAL, synchronous FULL and foreign-key enforcement with a bounded busy timeout. [Data model](../specs/data-model.md) · [Fresh archive decision](../adr/0011-fresh-overhaul-archive.md)

SQLite schema version 2 has 34 application tables and two FTS5 indexes. The table explorer shows the columns, primary keys and incoming and outgoing references. Paste the DBML into the dbdiagram.io editor to view the full relationship diagram. The generated SQL applies both EF Core migrations to an empty SQLite database for inspection. TeleVault initializes the archive identity, matching `store.id` and browser stream epoch at startup. [Table explorer](archive-schema.html) · [DBML](archive-schema.dbml) · [Generated SQL](archive-schema.sql) · [Source migrations](../../dotnet/TeleVault.Data.Sqlite/Migrations)

The capture commit checks ownership generation, control and policy revision, delivery identity and previous receipt in the same transaction as input outcomes, observations, jobs, browser notifications and the checkpoint. Media acquisition records staged and verified chunk facts. File transfers happen outside database transactions. Publication fences the attempt before attaching the verified original and committing the work and browser state. [Archive contract](../specs/windows-mvp-archive.md) · [Work and replay contract](../specs/windows-mvp-jobs-events.md)

Offline copy requires the stopped source writer lock. It hashes the database, matching WAL and managed media, resumes matching private staging, checks database integrity and foreign keys, and verifies the chunk manifests. Copy retains the selected archive. Move selects the verified copy. Restore fences the copied authorization before selecting the recovered archive. The offline rebuild command refreshes the account's current conversation and search projections. [Development build and commands](dotnet11-development-build.md)

## Repeatable checks

Run the following with SDK 11.0.100 on Windows. The platform-neutral solution also builds and runs the worker tests and SQLite provider contract on Linux.

    dotnet test TeleVault.slnx -c Release
    dotnet test dotnet/TeleVault.Worker.Tests -c Release --filter FullyQualifiedName~SqliteArchiveProviderContractTests
    dotnet list dotnet/TeleVault.Data/TeleVault.Data.csproj package --include-transitive

The provider contract covers an empty database, ordering, replay across reopen, scoped search before and after rebuild, revision conflicts and stale attempt/generation rejection. SQLite-specific tests check production settings, rejection of newer archives and transactional recovery from a simulated migration failure. Windows tests cover archive copy, writer ownership, media staging and recovery, and loopback reader and setup. [Part 3 measurements](part3-archive-performance.md)

## Part 3 verification

| Completion criterion | Evidence |
| --- | --- |
| Migrations alone create a working database from an empty file. | The empty-file contract opens, captures, closes and reopens a SQLite file using the production settings. The migration fault test aborts FTS creation, observes schema rollback and successfully retries the same file. |
| The contract tests pass on SQLite, and a second provider needs one new test fixture. | All five inherited cases passed in the SQLite fixture. Its two overrides prepare the empty database and open it through the provider. |
| The shared data-access project references no SQLite package. | The shared direct and transitive package list contains EF Core Relational and six provider-neutral dependencies. SQLite and EF migration authoring dependencies are in the provider project. |
| No .NET project reads a file under the Rust `src/` folder. | The Rust tree is absent. The Release solution, standalone reader and diagnostic fixtures, and the Windows x64 desktop publish built with zero warnings and errors. The Release solution ran 110 tests without failures or skips. |
| Your report gives the statement count and both timings for each archive operation, before and after. Each slower operation has a fix or a stated reason. | The before/after table covers the measured MVP operations and their new paths. It links both synthetic SQL logs and records the reason for each slower median or P95. [Measurements](part3-archive-performance.md) |

The Windows profile smoke opened a synthetic archive, captured a message, closed it, ran the offline projection rebuild and reopened it to verify search and the retained checkpoint.

Earlier Rust-format conversion evidence is preserved at the [Part 2 revision](https://github.com/SapkaLabs/TeleVault/blob/0f47fc31528fdea510bee38ce3b6080e0af518db/docs/implementation/dotnet11-archive-storage.md). The [source retirement decision](../adr/0012-retire-first-party-rust-source.md) identifies both historical source revisions.
