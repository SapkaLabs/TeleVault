# W1 · Launch to a durable message

Build with Rust 1.100.0 for `x86_64-pc-windows-msvc`, the MSVC x64 build tools and Windows SDK, and Node 24.12.0. The executable embeds the compiled React assets and SQLite. Node and browser automation are development tools.

```powershell
npm ci --prefix web
npm run --prefix web build
cargo build --locked --release
```

Open `target/release/TeleVault.exe` to start the archive and open the Windows default browser. A second launch requests a new browser tab from the existing backend. Closing or locking the tab leaves the backend running. Reopening the executable supplies a fresh tab grant. The archive resides under the current user's local application data, separate from the executable. First launch creates the private archive. Later starts check its recorded identity and require the expected files to be present.

```powershell
cargo fmt --check
cargo clippy --locked --all-targets -- -D warnings
cargo test --locked
npm run --prefix web test:browser
```

## Local evidence

The Windows test executable enters the same instance, private-storage and HTTP paths as the release build. The harness mounts its Rust synthetic source in a disposable NTFS directory and drives the reader in an isolated Microsoft Edge profile. Test control travels over child process pipes. The release executable excludes the fixture and hands launch links to the Windows default-browser handler.

On Windows 11 Pro x64 build 26300, Intel Core i9-14900K, local NTFS archive storage, Edge 157.0.4341.60 and Rust 1.100.0:

- Authorized a browser tab from a one-use launch link and verified fragment removal, both loopback listeners, missing authorization, wrong Host, wrong Origin, and foreign-workspace reads and writes. A second Windows process authenticated the running instance over its named pipe and reopened the archive on the same origin.
- Discovered Field Notes in the empty archive, selected it by name, and waited for the live connection. The browser displayed the committed message without a reload. The unselected chat stayed empty.
- Rolled back after writing the staged intake, observation and browser notification. The checkpoint stayed at 1, the notification cursor stayed fixed and the rejected text stayed absent. Terminated the first backend, reopened the same archive, read the earlier message and committed the next batch at position 2.
- The same startup code read back SQLite WAL, synchronous FULL and foreign key enforcement and created a disposable FTS5 table. Native tests covered one-use bootstrap and grant revocation, and refusal to replace a missing configured archive.

The [W3 browser qualification](https://github.com/SapkaLabs/TeleVault/issues/37) owns configured default-browser launch and restoration, secondary Windows user/elevation, blocked writes and the remaining browser security checks on the integrated candidate. Real Telegram qualification is tracked separately in [#40](https://github.com/SapkaLabs/TeleVault/issues/40). [Accepted W1–W3 specification](https://github.com/SapkaLabs/TeleVault/blob/e4c931d7abcdaf73960515685f39c2c93204bd6b/docs/planning/staged-delivery.md).
