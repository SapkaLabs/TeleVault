# .NET 11 archive storage evidence

This records the storage work for [#80](https://github.com/SapkaLabs/TeleVault/issues/80). The SQLite writer uses the first-party schema from the pinned Rust reference. The Windows media adapter uses the existing `media/staging`, `media/originals`, archive identity markers and rolling SHA-256 chunk manifest.

The live capture commit checks authority and the previous receipt inside the write transaction. It records each input outcome, eligible observations, media jobs, replay links, FTS5 projection changes and the checkpoint together. An interrupted intake can retain gap evidence and enqueue reconciliation while keeping the last eligible recovery vector.

An original is staged and verified before a write-through rename on the same NTFS volume. Committing its available reference also completes the current job and records the browser notification. Reads resolve the workspace, account and media revision before opening the file, then verify the chunks they serve.

Offline copy requires the stopped source writer lock. It hashes the database, matching WAL and managed media, resumes a matching private staging directory, verifies SQLite integrity and stored chunk manifests, and publishes the verified directory by rename. Restored authorization can be fenced independently of the captured data. The desktop mounts the saved archive on each start. Copy leaves the saved selection in place. Move selects the verified copy. Restore fences the copied account before saving the new selection.

## Repeatable checks

1. Build the frozen [Rust Windows reference](https://github.com/SapkaLabs/TeleVault/tree/f108a002af943f5d6628ce8cdd85c2483a0ba91b) using its pinned Rust and Windows toolchain.
2. Set `TV_WALKTHROUGH_PROFILE` to a fresh path on a local NTFS volume. Run `cargo test --locked --lib windows::tests::seed_recovery_walkthrough -- --ignored --exact`. Keep the synthetic checkpoint WAL beside the resulting database.
3. Set `TELEVAULT_RUST_REFERENCE_ARCHIVE` to the fixture's `archive` directory and run `dotnet test dotnet/TeleVault.Windows.Tests/TeleVault.Windows.Tests.csproj -c Release` with SDK 11.0.100.

The local Windows tests compared archive identities, selections, pause state, checkpoints, history, media provenance, work and FTS5 results before and after copying. The restore check also verified that the source database and WAL hashes stayed the same, that the original bytes could be read only through the owning account, and that copied authorization did not permit capture.

Local tests also exercise first-run selection, worker restart, offline copy and move, and an unavailable selected folder. OPERON-BENCH and actual low-space or missing-volume qualification remain open. [Storage contract](../specs/windows-mvp-storage.md) · [Archive contract](../specs/windows-mvp-archive.md)
