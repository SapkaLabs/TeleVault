# Build and verify the Windows executable folder

This page records the historical Rust package. Run its commands in the [pinned Rust reference checkout](https://github.com/SapkaLabs/TeleVault/tree/f108a002af943f5d6628ce8cdd85c2483a0ba91b). The current package uses the [.NET development build](dotnet11-development-build.md).

TeleVault ships as an x64 Windows ZIP. It contains the executable, its launch instructions, the exact source and dependency manifest, and the included licenses. The browser reader and SQLite are embedded in the executable. The MSVC C runtime is statically linked and the package checks the Windows system DLL imports before writing the ZIP.

## Run TeleVault

Compare the downloaded ZIP's SHA-256 with the Windows release record. Extract the TeleVault folder and double-click `TeleVault.exe`. The control window opens, starts the service and opens the reader in your default browser. [Windows release record](https://github.com/SapkaLabs/TeleVault/issues/41)

**Close** and **Minimize** hide the control window in the Windows notification area. The service keeps its current state. Open the window from the TeleVault tray icon or run `TeleVault.exe` again. In a running instance, **Open browser** opens an authorized reader tab.

To take the reader, capture, backfill and downloads offline, select **Stop** and confirm. **Cancel** leaves the service running. The desktop window and tray stay available while stopped. Select **Start** to reopen the same archive, then **Open browser** for a newly authorized tab. Individual account pauses and chat selections carry over.

To close TeleVault before maintenance, right-click the tray icon and select **Exit TeleVault**. Windows sign-out, shutdown and restart close TeleVault automatically, including when it is hidden or a confirmation is open. Open `TeleVault.exe` after your next sign-in to start the service and recover from the last durable commit.

## Move the archive from Settings

1. Open **Settings** in the control window and check **Archive folder**. Select **Change folder** and choose a containing folder on a local NTFS drive. TeleVault shows the full proposed path ending in `TeleVault Archive`.
2. Review the current and new paths. **Cancel** keeps the selected archive and current service state. Confirming takes the service offline, then copies and verifies the archive. Keep the drive connected until the progress dialog finishes. The tray icon and executable relaunch return to the same dialog.
3. Check the new path and select **Start**. In browser **Settings**, verify the new archive path and open a retained message or original. Keep the former archive until verification is complete. Once the new folder receives writes, the former folder is an older copy.

If a move is interrupted before the new folder is selected, leave the service stopped and retry with the same destination. TeleVault verifies completed files before reusing them. Use a fresh destination if the source changed or a destination file fails verification. If a selected drive is unavailable later, reconnect it and select **Start**.

## Build tooling

Run the recipe from a checkout of the commit being qualified. It exports that commit to a temporary directory, installs from the npm lockfile, and builds the locked Rust release. The package uses Rust and Cargo 1.100.0 for `x86_64-pc-windows-msvc`, Node 24.12.0, npm 11.6.2, MSVC 14.51.36231 and Windows SDK 10.0.26100.0. Use PowerShell 7.4 or later. The manifest records its exact version along with the compiler and linker file versions. [The Cargo build artifact format](https://doc.rust-lang.org/cargo/reference/external-tools.html#json-messages) · [The esbuild metafile](https://esbuild.github.io/api/#metafile)

```powershell
$first = Join-Path $env:TEMP 'TeleVault-candidate-a'
$second = Join-Path $env:TEMP 'TeleVault-candidate-b'
pwsh -NoProfile -File scripts/windows/build-package.ps1 -OutputDirectory $first
pwsh -NoProfile -File scripts/windows/build-package.ps1 -OutputDirectory $second

$a = Get-ChildItem -LiteralPath $first -Filter '*.zip' -File
$b = Get-ChildItem -LiteralPath $second -Filter '*.zip' -File
$sha = (Get-FileHash -LiteralPath $a.FullName -Algorithm SHA256).Hash
if ($sha -ne (Get-FileHash -LiteralPath $b.FullName -Algorithm SHA256).Hash) {
    throw 'The two package builds differ.'
}
```

Use `-Offline` for a repeat build with warm dependency caches. Each build uses a fresh source and output tree. The ZIP writes file paths in ordinal order with a fixed timestamp, and its SHA-256 is written next to it. The packaged `manifest.json` lists the source commit, lockfile digests, exact built Rust crate units and features, embedded npm inputs, SQLite source version and digest, and executable hash and native imports. The [upstream notices](../../THIRD_PARTY_NOTICES.md) explain the provenance of the shipped code.

## Clean Windows launch

The automated clean-host check uses the Windows Sandbox CLI and a disposable Windows user profile. It disables networking and sets Edge's first-run policy inside the guest so the browser opens the archive directly. It records the default browser and profile, CPU, OS build and filesystem. The check verifies the ZIP and executable checksums in the guest, opens TeleVault in the Windows default browser, opens **SQLite runtime** in **Settings**, then locks and reopens the reader through the same backend. [Windows Sandbox CLI](https://learn.microsoft.com/en-us/windows/security/application-security/application-isolation/windows-sandbox/windows-sandbox-cli) · [Microsoft Edge first-run policy](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-browser-policies/hidefirstrunexperience)

```powershell
pwsh -NoProfile -File scripts/windows/test-clean-launch.ps1 -Package $a.FullName `
    -ExpectedSha256 $sha -EvidencePath (Join-Path $first 'clean-launch.json')
```

SQLite diagnostics read the live archive connection and exercise a query against the FTS5 index. The clean-host report identifies the actual SQLite version, WAL mode, synchronous FULL, foreign-key enforcement and loaded FTS5 support. The report records compile options and launch outcomes without the archive path, browser URLs, or credentials.

The candidate digest and clean-launch evidence belong to the exact tested commit. The staged archive walkthrough, browser protocol gates, storage recovery, and live Telegram interoperability remain later W3 checks.

## Packaged reader walkthrough

Run this variant on the Windows build host after producing the candidate ZIP. It builds an external Rust test executable with the static C runtime and passes it to the clean-host runner. The test executable seeds a fresh archive inside the disposable guest, using the archive writer. It creates two local accounts and a foreign workspace with overlapping message IDs and the same chat name. It also records repeated captured text and a source deletion. The guest opens the shipping executable through Windows and exercises the reader in the default Edge profile. The test executable stays outside the ZIP.

```powershell
npm ci --prefix web
npm run --prefix web build
$previousFlags = $env:CARGO_ENCODED_RUSTFLAGS
try {
    $env:CARGO_ENCODED_RUSTFLAGS = @('-C', 'target-feature=+crt-static') -join [char]31
    $artifacts = cargo test --locked --release --lib --no-run --message-format=json |
        ForEach-Object { $_ | ConvertFrom-Json }
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the reader fixture.' }
    $fixture = ($artifacts | Where-Object {
        $_.reason -eq 'compiler-artifact' -and $_.target.name -eq 'televault' -and $_.executable
    } | Select-Object -First 1).executable
    if (!$fixture) { throw 'The test executable was not emitted.' }
} finally {
    $env:CARGO_ENCODED_RUSTFLAGS = $previousFlags
}
pwsh -NoProfile -File scripts/windows/test-clean-launch.ps1 -Package $a.FullName `
    -ExpectedSha256 $sha -ReaderFixture $fixture `
    -EvidencePath (Join-Path $first 'packaged-reader.json')
```

The resulting report records both the ZIP and fixture digests. It checks account switching, history, deletion presentation, focus restoration, account-scoped search, lock/reopen, and recovery after stopping the backend. Record the timings from `npm run --prefix web test:browser` alongside the report. The commit timing starts when the Windows fixture receives the archive writer's commit result and ends when its Edge locator confirms the visible message. The restart timing starts before the new process launches and ends after the browser displays the retained chat. The two-account fixture reports the observed completed backfill jobs and their durable progress. Record the Windows build, Edge version and synthetic workload with those samples.

The final release record also includes the physical storage and separately authorized Telegram evidence. [Accepted walkthrough](https://github.com/SapkaLabs/TeleVault/blob/e4c931d7abcdaf73960515685f39c2c93204bd6b/docs/planning/staged-delivery.md#windows-acceptance-walkthrough)

## Offline archive copies and recovery

Choose a new folder on a local NTFS drive with `--archive-folder` at first launch. Later launches use the saved location. Use a private drive outside the TeleVault profile and executable folder. Avoid shared and cloud-synced folders.

Keep the executable folder and archive separate. If a previous build saved an archive inside the executable folder, leave both in place and use `--move-archive` to verify and select a new, separate location. Reopen the moved archive and check its retained history before replacing the program folder.

Pause capture for the affected accounts before stopping TeleVault. Use **Exit TeleVault** from the tray and close any other tools that have the archive open. Wait for the recovery command's confirmation before restarting the application. Use a new destination for each independent recovery copy.

```powershell
& .\TeleVault.exe --copy-archive 'X:\TeleVault Recovery'
& .\TeleVault.exe --move-archive 'Y:\TeleVault Archive'
& .\TeleVault.exe --restore-archive 'X:\TeleVault Recovery' 'Y:\Restored TeleVault'
```

`--copy-archive` leaves the active location unchanged. `--move-archive` selects the verified copy and keeps the former archive. If either operation is interrupted, leave the original stopped and repeat the command with the same destination. Completed files are checked before reuse. A changed source or a mismatched destination requires a fresh destination. The operation checks SQLite integrity, the archive identity, and the recorded checksums for referenced originals and incomplete transfers. It preserves matching WAL data and lets SQLite recreate its temporary shared-memory index. [SQLite WAL recovery](https://www.sqlite.org/wal.html#the_wal_file)

Check the archive location and retained history after opening the moved archive. Keep the former copy until verification is complete. When the selected drive is unavailable, reconnect it before reopening. Once the destination has received writes, treat the former folder as an older copy.

Use the restore command with a verified copy. Give your recovery Windows user access to the copy, including the lock file, and choose a separate private destination. The command keeps the input copy, preserves captured history, and clears the previous registration and account authorization state before selecting the restored archive. Configure Telegram registration again and verify the same Telegram identity for each recovered account. Restoring the archive does not revoke old Telegram sessions. Review those sessions through Telegram if the previous installation is unavailable.

Before replacing the executable folder for an upgrade, make a verified recovery copy. If the newer application rejects the format, keep the rejected archive and restore the pre-upgrade copy to a separate location. Recovery folders contain private archive content. The copy excludes Telegram authorization files and browser grants. [Storage qualification](https://github.com/SapkaLabs/TeleVault/issues/39)
