# Windows MVP metadata, search and local media storage

The November 24 owner decision selects one data directory and manual offline relocation. The SQLite and managed media contracts continue. [Current scope](baseline.md#local-desktop-decisions-2026-11-24) · [Earlier storage qualification](https://github.com/SapkaLabs/TeleVault/pull/55)

## Selected implementation

Use embedded SQLite for authoritative archive records, configuration and durable-work/event records; use FTS5 for basic text search. Store media bytes as managed local files, not database BLOBs. The executable package includes its needed database support; no separately installed database/search server or SQLite shell is required.

SQLite/FTS5 and managed local files are required for the desktop MVP. PostgreSQL and independently configured durable remote media storage are later implementations of the same contracts. Qualify their transactions, search, ranges and crash recovery on actual providers. [Independent provider contracts](architecture.md#metadata-and-binary-storage)

## Data location and ownership

Use the platform application-data directory, `%LOCALAPPDATA%\TeleVault` on Windows, or an absolute path supplied with `--data-dir`. Accept a new folder, an existing empty folder or an initialized TeleVault directory. Reject unrelated non-empty directories. The owner manages filesystem permissions and encryption.

Keep `config.json`, `database/`, `media/`, `logs/` and `secrets/` together. The configured archive identity must match the database and media markers. Writer leases prevent two live writers from changing the same archive. The database and media paths are fixed relative to the root.

### Relocate the data directory

Desktop and browser Settings display the active folder. Exit TeleVault from the tray, move the entire directory and start with its new absolute path. Use the same offline procedure to make a backup. Include SQLite sidecars, media, configuration and protected secrets. DPAPI-protected material requires the original Windows user keys. [Run guide](../implementation/dotnet11-development-build.md)

## SQLite and search contract

- Keep one authoritative SQLite database per archive and one writable application instance per archive identity. Use short bounded write transactions, read connections as needed and bounded busy handling; do not hold database locks across Telegram/network/file transfers.
- Use WAL with synchronous FULL and foreign-key enforcement. Set and read back connection/database settings rather than assuming defaults or that an unknown PRAGMA fails. Checkpoint/WAL growth and temporary-space budgeting are application responsibilities.
- Pin a maintained SQLite build with relevant fixes, record the actual runtime version/compile options, and demonstrate FTS5 availability in the Windows package before claiming support. No database version/performance guarantee was accepted here.
- Commit related archive changes, durable source position, required job intent and committed-event intent together. Account/peer/message identity and event ordering are refined by their existing decisions; SQLite transactionality does not supply source replay or filesystem transactions.
- The search index is a rebuildable projection of owned archive records. Maintain it transactionally with changes or expose a clearly tracked rebuild. Parameterize SQL, bound queries/results and authorize workspace/account scope before returning content, counts or snippets. Escape snippets as untrusted display content.
- Version schema migrations. Refuse unsupported newer data formats without modifying them; failed migrations must preserve the usable archive. Document supported upgrade paths and take a consistent recovery copy before destructive changes rather than silently resetting data.

WAL/read concurrency, single-writer behavior, storage synchronization and build features must be exercised in the selected implementation. This choice does not claim power-loss immunity or multi-host SQLite support.

## Local media publication and reads

The local blob module owns staging, verification, immutable publication, range reading and safe cleanup behind a small interface. Its implementation hides Windows file mechanics from archive/policy/HTTP callers. Do not build a generic multi-backend framework before another supported adapter is selected.

1. Persist owned work identity and a unique intended object key; stage bytes on the destination volume. Do not publish a temporary path as an available original.
2. Stream with bounded memory, count bytes and compute a recorded checksum such as SHA-256. Require source-reported transfer completion and compare a declared length when known; distinguish unknown source length from a verified length match.
3. Close/flush staged bytes and use same-volume publication that does not overwrite an existing immutable object. Never silently substitute cross-volume copy/delete or an in-place visible partial write for the selected publication rule.
4. Verify the published object/reference and commit the available-media reference, work outcome and corresponding committed event together in SQLite. The database and file operation are not one transaction.
5. Recover crashes before/after publication by reconciling durable work, expected object identity and actual bytes. Completed bytes without committed references are tracked orphans; a referenced missing/corrupt object is unavailable/repair-needed, never falsely served as complete. A hash proves a recorded byte identity, not source availability or original-media authenticity by itself.

Validate actual Windows rename/no-overwrite and flush behavior on supported storage; generic POSIX assumptions and a successful rename do not prove power-loss durability. No such tests have run here.

Media reads resolve an authorized archive reference, pin immutable bytes, validate ranges and use bounded streaming. A filename/hash alone never authorizes a read. Safe preview types, nosniff and attachment-only handling of active/unknown files follow the threat model; all-media capture does not authorize execution.

Cleanup requires the correct healthy store plus proof that no archive reference or active work needs the candidate. Missing roots, failed enumeration or stale snapshots are not mass-deletion authority. The MVP does not automatically delete retained originals to make room.

## Storage pressure, larger drives and recovery

Check and budget space for database/WAL, staged media, final bytes, verification and recovery work. Free-space observations race with other writers; still handle disk-full errors without publishing success. Pause affected work visibly before consuming required operating reserve, retain recoverable progress and resume after capacity is restored. Exact reservations and queue behavior belong to the durable-work contract, not a numerical capacity/SLA promise.

When moving to a larger drive, close the application before copying. Opening the destination verifies the archive and media identity markers. Whole-archive export, import and verification remain later work.

## Observable evidence required

These checks cover R02/R04/R05/R10/R15/R17/R19 and applicable A03/A05/A06/A09/A10/A11/A14. Recorded Windows results cover storage pressure, interrupted publication, drive relocation and recovery. [Qualification record](https://github.com/SapkaLabs/TeleVault/pull/55)

- A fresh executable package opens the selected data directory, records its actual SQLite/FTS5 support and survives executable-folder replacement without losing data.
- Search results/snippets/counts remain account/workspace-scoped; a derived index rebuild preserves authoritative messages and safely renders hostile text.
- Crash/error injection around staging, flush/publication and metadata commit exposes no partial object as complete and recovers tracked work/orphans.
- Large synthetic media is streamed/range-read without whole-file memory requirements; unsafe names and active/mislabeled attachments cannot escape storage roots or execute as the UI.
- Full/missing storage and a conflicting writable instance fail visibly without resetting the archive, deleting retained data or claiming completed work.
- Move a stopped synthetic data directory and reopen it using its new path. Verify the archive identity and retained account metadata.
- Protected Telegram sessions remain bound to their Windows user keys.

Detailed schema/source identity, job/event ordering and local protocol evidence remain in their existing decisions. Server backends, SQL/search portability, concrete S3-compatible targets and online relocation remain later choices; they do not block this local storage implementation choice.

## Primary evidence

Inspected 2026-11-12. Documentation supports candidate mechanisms; it does not certify TeleVault's eventual Windows package.

- [SQLite usage guidance](https://www.sqlite.org/whentouse.html), [WAL](https://www.sqlite.org/wal.html) and [synchronous settings](https://www.sqlite.org/pragma.html#pragma_synchronous).
- [FTS5](https://www.sqlite.org/fts5.html) and [SQLite Backup API](https://www.sqlite.org/backup.html).
- [Windows MoveFileExW](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-movefileexw) and [FlushFileBuffers](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-flushfilebuffers).
- [Completed metadata/blob research](https://github.com/SapkaLabs/TeleVault/issues/5) distinguishes local publication, durability and remote-backend guarantees.


## Later decision ownership

[Choose later server metadata, search and remote blob backends](https://github.com/SapkaLabs/TeleVault/issues/22) retains the concrete server/remote engine and adapter choices. It follows staged delivery and the later security requirements, and does not block local MVP delivery.
