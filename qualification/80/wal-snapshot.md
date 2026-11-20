# Windows SQLite WAL read concurrency

On PCMAIN, Windows 11 Pro x64 build 26300.9974, a supplemental test pinned a read-only WAL transaction after a synthetic archive commit. While that reader remained open, the packaged archive writer committed the next receipt and changed the indexed message. The pinned reader saw receipt 1, browser high-water 1, and only the prior full-text match. A fresh read transaction saw receipt 2, browser high-water 2, and only the new full-text match. The writer also read back the new durable position, 32.

- Source `eb115be2d530011f7d28a8b687d145b8d341fc17`
- App ZIP SHA-256 `9c3085cf0defba4867b3ba1653550c7e57e2bf750e4cd6e8069c9f482986536c`
- Packaged worker SHA-256 `8f663cee4a952e004b70d318401861f0385965473e9ceeb254779ec3bfea1b35`
- Packaged SQLite 3.53.4 x64 DLL SHA-256 `6ad8e149f8ce3ed3716402b4b3a2268ebbdc7b64391b5fafed747e03bb1b9418`
- SDK 11.0.100 and VSTest 18.12.0 x64

The focused test passed in 133 ms. The supplemental suite passed 29/29 with zero skipped after extracting the verified Rust fixture to local NTFS. The first suite attempt extracted the fixture to a ReFS work drive and the restore refused it as required. The original 27 tests and the supplemental large-range test ran alongside the WAL snapshot test.

Apply the [test-only patch](wal-snapshot-test.patch) with `git apply --unidiff-zero` in a disposable checkout at the specified commit. Build the worker test project in Release, use the worker and SQLite DLLs from the verified app ZIP, then run the focused test.

```powershell
dotnet vstest dotnet/TeleVault.Worker.Tests/bin/Release/net11.0/TeleVault.Worker.Tests.dll /TestCaseFilter:FullyQualifiedName~WalReaderKeepsAConsistentSnapshotDuringAnArchiveCommit '/Logger:console;verbosity=detailed'
```

[OPERON-BENCH archive recovery results](README.md) · [Native storage test preparation](native-verification.md)
