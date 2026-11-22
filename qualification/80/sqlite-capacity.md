# SQLite capacity check

The exact packaged TeleVault #80 worker refused a transaction with SQLite result code `SQLITE_FULL` (13). The preceding receipt and source position stayed committed. The refused batch left observation, media, work, notification and search counts unchanged. After reopening, retry committed the same batch once. The new receipt, search document, media job and SQLite integrity check all passed.

PCMAIN ran Windows 11 Pro x64 build 26300.9974 with .NET SDK 11.0.100 and VSTest 18.12.0. All 28 tests passed with zero skipped, including the original Rust fixture and this added capacity check.

- App source `eb115be2d530011f7d28a8b687d145b8d341fc17`
- App ZIP SHA-256 `9c3085cf0defba4867b3ba1653550c7e57e2bf750e4cd6e8069c9f482986536c`
- Tested worker SHA-256 `8f663cee4a952e004b70d318401861f0385965473e9ceeb254779ec3bfea1b35`

## Reproduce

In a disposable checkout of the app source commit, apply [the test patch](sqlite-capacity-test.patch) with `git apply --unidiff-zero` and build `dotnet/TeleVault.Worker.Tests/TeleVault.Worker.Tests.csproj` in Release. Verify the app ZIP and use the worker DLL extracted from it in the test output directory. Run the selected test with the installed SDK.

```powershell
dotnet vstest dotnet/TeleVault.Worker.Tests/bin/Release/net11.0/TeleVault.Worker.Tests.dll /TestCaseFilter:FullyQualifiedName~SqliteCapacityFailure '/Logger:console;verbosity=detailed'
```

The test sets `PRAGMA main.max_page_count` to the current 89 pages on the production writer's SQLite connection in a synthetic fixture. An eligible 1 MiB checkpoint forces allocation inside normal intake. The app ZIP and worker source stay intact. [SQLite page limit](https://sqlite.org/pragma.html#pragma_max_page_count) · [SQLite result codes](https://sqlite.org/rescode.html#full)

This tests database growth exhaustion and atomic retry. The native NTFS full-disk and VHD detach checks on OPERON-BENCH remain pending. [Bench evidence](README.md)
