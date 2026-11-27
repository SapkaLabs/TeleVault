# Windows Viewer service qualification

Use the [Windows development package](dotnet11-development-build.md). The focused fixture uses disposable data directories, synthetic Telegram peers and local sample bytes. It does not need Telegram credentials, an external media provider or an existing archive.

Run the worker and Windows checks from the repository root:

```powershell
dotnet test dotnet/TeleVault.Worker.Tests --filter 'FullyQualifiedName~GroupProfile|FullyQualifiedName~GroupRoster|FullyQualifiedName~GroupMessageProfiles|FullyQualifiedName~SqliteArchiveMetadataTests|FullyQualifiedName~ArchiveSearch|FullyQualifiedName~TranscriptReadsAndSearch'
dotnet test dotnet/TeleVault.Windows.Tests --filter 'FullyQualifiedName~ArchiveMediaTransferTests'
dotnet build dotnet/qualification/ReaderBrowserFixture -c Release
$fixture = Resolve-Path 'dotnet/qualification/ReaderBrowserFixture/bin/Release/net11.0-windows/TeleVault.ReaderBrowserFixture.dll'
dotnet $fixture service-contract
$env:TELEVAULT_READER_FIXTURE_DLL = $fixture.Path
$env:TELEVAULT_READER_ASSETS = (Resolve-Path 'scratch/dotnet-development/publish/reader').Path
$env:DOTNET_ROOT_X64 = Split-Path (Get-Command dotnet.exe).Source
node --test web/tests/dotnet/group-profiles.test.cjs
```

- The SQLite test occupies all four Viewer slots. It checks that a writer commit and a runtime read finish within a three-second window, that callers can cancel a running query, and that held snapshots keep a consistent view.
- The isolated agent writes framed reports on a redirected stream. The fixture advances its clock by 31 seconds to check staleness. It then checks reconnection, replay rejection, verification by the archive writer and reconstruction of the dashboard sample after reopening the archive.
- The Windows original-transfer tests cover paused work, original verification and recovery. A held transcription runs alongside another capture and download, then becomes searchable on commit. The compression case checks retained original bytes, verified savings, duplicate results, the outcome for an output that would grow and original-byte permissions.
- The browser test opens the group profile table and history via the packaged Viewer assets before and after a worker restart.

## Reopen or restore an archive

This package applies additive migrations through SQLite schema 30. Exit TeleVault from the tray and back up the entire data directory before opening an existing archive with this package. To return to an older executable, use a separate copy of the pre-upgrade backup. Restarting the new worker rebuilds the download status snapshot and clears the Viewer metadata cache.

Benchmarks, bulk workloads and live Telegram qualification are separate from these checks.
