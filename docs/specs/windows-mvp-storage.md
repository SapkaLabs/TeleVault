# Windows MVP metadata, search and local media storage

Status: selected on 2026-11-12 in [Choose native and server metadata, search and blob implementations](https://github.com/SapkaLabs/TeleVault/issues/11). The human agreed to SQLite/FTS5 plus managed media files and a selectable private local data directory. The rules below define the storage contract. The [Windows recovery qualification](https://github.com/SapkaLabs/TeleVault/pull/55) records which paths were exercised.

## Selected implementation

Use embedded SQLite for authoritative archive records, configuration and durable-work/event records; use FTS5 for basic text search. Store media bytes as managed local files, not database BLOBs. The executable package includes its needed database support; no separately installed database/search server or SQLite shell is required.

SQLite/FTS5 and managed local files are required for the desktop MVP. PostgreSQL and independently configured durable remote media storage are later implementations of the same contracts. Qualify their transactions, search, ranges and crash recovery on actual providers. [Independent provider contracts](architecture.md#metadata-and-binary-storage)

## Data location and ownership

Default to a private per-user Windows archive directory, separate from the portable executable folder. During setup, allow a suitable local folder/drive. The first validation envelope is local NTFS storage with the required owner permissions; network/shared and cloud-synced database folders are unsupported. Document those restrictions, reject known unsupported destinations and verify permissions; do not claim a heuristic can detect every sync product.

### Change the folder in native desktop Settings

The owner requires the database location to be configurable in **Settings** in the single native desktop window. Show the active archive folder even while the service is stopped. **Change folder** opens a Windows folder chooser and previews the destination. The same flow works immediately after first launch with an empty archive and later with a populated archive. The CLI options `--archive-folder` for initial setup and `--move-archive` for relocation remain supported. [Implementation ticket](https://github.com/SapkaLabs/TeleVault/issues/65)

Before applying a move, show the current and proposed paths. If the service is running, explain that confirming stops the reader, capture and downloads. Cancelling the chooser or confirmation preserves the active folder and service state. On confirmation, open a modal progress dialog immediately. Stop the whole local service, drain writes, and close database and media handles before copying the database, matching WAL and managed media. If shutdown fails, report the failure and leave the source selected.

Keep the dialog visible through stopping, copying, verification and switching the active folder. Block ordinary desktop actions, including Start, Open browser, Settings, hiding the window and cancelling the confirmed move. Activating the tray icon or launching the executable again brings the same dialog forward. The dialog must repaint and show the current phase throughout. OS end-session still follows the shutdown and interruption recovery contract. Keep the service offline until the owner explicitly starts it after the move.

Once verification succeeds, save and display the new active folder and keep the service stopped with **Start** available. Keep the source copy. If the move fails before cutover, display the error, keep the source selected and allow a safe retry. Starting from the new folder retains account authorization and individual pauses. Browser **Settings → Capture and storage** continues to report the active folder when the service is running.

The archive root contains metadata, a media area, same-volume staging and an archive/store identity marker. Keep persistent Telegram authorization and transient browser/launcher credentials in separate protected per-user state, outside archive recovery copies. Follow the [security policy](windows-mvp-threat-model.md): current-user DPAPI for persisted Telegram authorization; no whole-archive application encryption.

Validate configured roots, expected identities and schema compatibility before use. A missing drive/root is storage unavailable, not permission to create a fresh empty archive and lose the prior location. Reject traversal or directory redirection outside approved roots. Replacing the executable preserves the archive.

Workspace/account ownership remains explicit in database records and blob references. Generated object keys are storage identity, not Telegram filenames or read capabilities. Retain supplied names as metadata only. No cross-workspace deduplication or global hash-based access is permitted; deduplication is not required for this MVP.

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

Both the desktop GUI and CLI use the **offline** move procedure. Stop the backend, close database and file handles, create a consistent copy, verify metadata and referenced media, then change the approved root. Preserve matching WAL state. The owner can complete the desktop flow without opening a console.

For a larger drive, keep the source until the destination is verified and cutover is recorded. The copy procedure should be restartable by checking already-copied bytes. After new writes begin at the destination, do not automatically fall back to an older source copy. A disconnected destination pauses work with a clear reason.

For recovery under a new Windows owner context, apply the security policy's authorization reset: verify destination permissions, preserve archive/account provenance, block restored source jobs/flags until fresh Telegram identity is verified and establish a new authorization generation. Ordinary same-owner restarts retain valid protected authorization. Live-session export and a full portable import/backup product remain deferred.

## Observable evidence required

These checks cover R02/R04/R05/R10/R15/R17/R19 and applicable A03/A05/A06/A09/A10/A11/A14. Recorded Windows results cover storage pressure, interrupted publication, drive relocation and recovery. [Qualification record](https://github.com/SapkaLabs/TeleVault/pull/55)

- A fresh executable package opens the selected private local archive, records its actual SQLite/FTS5 support and survives executable-folder replacement without losing data.
- Search results/snippets/counts remain account/workspace-scoped; a derived index rebuild preserves authoritative messages and safely renders hostile text.
- Crash/error injection around staging, flush/publication and metadata commit exposes no partial object as complete and recovers tracked work/orphans.
- Large synthetic media is streamed/range-read without whole-file memory requirements; unsafe names and active/mislabeled attachments cannot escape storage roots or execute as the UI.
- Full/missing storage and a conflicting writable instance fail visibly without resetting the archive, deleting retained data or claiming completed work.
- A disposable stopped-archive copy to another supported local drive verifies DB/media identity and checksums before cutover; interruption can resume and missing destinations do not trigger stale-source fallback.
- Recovery on a fresh owner context preserves archive content while requiring new Telegram authorization and rejecting stale source/job/control authority.

Detailed schema/source identity, job/event ordering and local protocol evidence remain in their existing decisions. Server backends, SQL/search portability, concrete S3-compatible targets and online relocation remain later choices; they do not block this local storage implementation choice.

## Primary evidence

Inspected 2026-11-12. Documentation supports candidate mechanisms; it does not certify TeleVault's eventual Windows package.

- [SQLite usage guidance](https://www.sqlite.org/whentouse.html), [WAL](https://www.sqlite.org/wal.html) and [synchronous settings](https://www.sqlite.org/pragma.html#pragma_synchronous).
- [FTS5](https://www.sqlite.org/fts5.html) and [SQLite Backup API](https://www.sqlite.org/backup.html).
- [Windows MoveFileExW](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-movefileexw) and [FlushFileBuffers](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-flushfilebuffers).
- [Completed metadata/blob research](https://github.com/SapkaLabs/TeleVault/issues/5) distinguishes local publication, durability and remote-backend guarantees.


## Later decision ownership

[Choose later server metadata, search and remote blob backends](https://github.com/SapkaLabs/TeleVault/issues/22) retains the concrete server/remote engine and adapter choices. It follows staged delivery and the later security requirements, and does not block local MVP delivery.
