# Retained originals on Windows

TeleVault keeps each downloadable attachment with the message observation that captured it. An edit, deletion, account pause, or chat deselection leaves any original already retained available to the authorized reader. An expired Telegram file reference is refreshed only after the account, peer, message, attachment position, source identity, and byte rendition agree. When the revision no longer matches, the job shows the original as unavailable.

## Transfer and recovery

The archive saves an opaque object key and reserves storage before requesting bytes. A media job transfers at most 512 KiB per scheduling turn. Known sizes reserve the remaining space. An unknown size reserves one chunk, and a short source reply marks the end. The local NTFS store keeps 512 MiB for archive operations and requires an additional 128 MiB to resume a storage wait. The worker checks storage every 30 seconds and the owner can recheck from Archive work.

A successful write flushes the staging file before recording the durable offset and SHA-256 chunk checksum. A retry discards any suffix beyond that offset. A separate pass verifies the staged chunks. Publication uses a same-volume Windows rename with write-through and without replacement. The worker then verifies the published chunks before the archive commits the original reference, completed job, and notification together.

The archive records the intended object before the rename. If the process exits before the final transaction, the next attempt locates the file by that recorded key and verifies it again. An unavailable media root is left in place for recovery. A missing or corrupt original in a reachable store is marked as needing repair. These paths keep existing archive references and leave retained files for the owner’s recovery procedure.

## Browser access

The work panel offers **Save original** and previews the supported JPEG, PNG, WAV, Ogg, and MP4 formats once their bytes have been checked. Other or mismatched files use attachment headers. Telegram filenames are never used as local paths. The browser receives content headers controlled by the backend and `nosniff`.

A same-origin service worker requests each native media grant from the initiating tab through a message channel. The service worker keeps no grant store. The backend checks the authorized workspace and connected-account reference, supports a single byte range per request, and verifies each bounded chunk before admitting it to the response. Locking the tab stops new chunks from being admitted. Bytes already delivered to the browser remain within its control.

## Evidence

```powershell
npm run --prefix web build
cargo fmt --check
cargo clippy --locked --all-targets -- -D warnings
cargo test --locked
npm run --prefix web test:browser
cargo build --locked --release
```

The Windows tests check no-overwrite publication, hard-link rejection, same-length corruption, an unavailable media root, a saved original surviving source deletion, transaction fencing, recovery of a published file after a writer restart, and storage admission with controlled free space. The Edge fixture checks native audio ranges, an ordinary attachment link, a large synthetic attachment, wrong-account access, a second ungranted tab, malformed ranges, and revocation during transfer.

Real Telegram transfer qualification and the full Windows drive, upgrade, and recovery matrix remain in their release issues. [Storage qualification](https://github.com/SapkaLabs/TeleVault/issues/39) · [Telegram interoperability](https://github.com/SapkaLabs/TeleVault/issues/40)
