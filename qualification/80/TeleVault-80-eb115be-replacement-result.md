# TeleVault #80 executable-folder replacement: PASS

- Bench: OPERON-BENCH, Windows 11 Pro 25H2 build 26200.9711, active interactive session 1, unlocked input desktop `Default`, not elevated. Both `DOTNET_ROOT_X64` and `DOTNET_ROOT` pointed at the installed isolated x64 .NET SDK 11.0.100 root. All test data was synthetic in fresh disposable NTFS scratch; no VHD, existing profile, real Telegram, or GitHub writes were used.
- Qualification bundle SHA-256: `47bc9b4bf02648e9bf2153a0c1d853ca07a76ebb8e14adead4ec96ff8e2ddf6b`
- `TeleVault-win-x64-development.zip` SHA-256: `9c3085cf0defba4867b3ba1653550c7e57e2bf750e4cd6e8069c9f482986536c`
- `TeleVault.dll` ProductVersion: `1.0.0+eb115be2d530011f7d28a8b687d145b8d341fc17`; DLL SHA-256: `79bf2bf29d6141630d0d2a4b8cb3c622e6192d5d032556395ca18460c1b79232` on both extractions. Host, build, desktop, both ZIP digests, and ProductVersion were checked immediately before each launch.

## Checkpoints (November 20, 2026, UTC+02:00)

1. **23:33:35 — CLI restore.** `--profile` selected a new synthetic profile; `--restore-archive` used the freshly extracted Rust fixture and a separate recovered destination. The CLI process exited and produced the recovered archive and v1 locator. The launcher did not retain the CLI exit code; the output files, locator target and identity, matching original and marker, and integrity check verified the restore.
2. **23:35:40 — Initial UI.** The same explicit profile reached `Archive worker running`. Closed via UI Automation `WindowPattern.Close`, exit code 0.
3. **Replacement while stopped.** Renamed only the disposable `app` directory to unused sibling `app-before-replacement`; confirmed the original path was absent and then extracted the identical verified ZIP into it. Profile and archive were not moved or copied for replacement.
4. **23:36:17 — Replacement UI.** The same explicit profile reached `Archive worker running`. Live WAL/SHM appeared at the recovered destination, the v1 locator still pointed to that destination and matched its store identity, and no fallback archive appeared in disposable scratch. The inspected window-only PNG shows the status and Stop button, with no account, message, filesystem-path, or desktop data. Closed via UI Automation `WindowPattern.Close`, exit code 0; no TeleVault process remained.

## SHA-256 comparison

| Artifact | SHA-256 | Comparison |
|---|---|---|
| Rust input SQLite | `89a2318c76452be80e1d743f163f3dd96623b2b05604aa06985c6b5501238362` | Unchanged from pre-restore to final close |
| Rust input WAL | `c2ad34f15fec471a2d8df8fb7c4291504a3a3f279a1d1e0f4e77910158c293d0` | Unchanged from pre-restore to final close |
| Original (52 bytes) | `ca1166d39be226792cfe695d8304073628e4f64feeb414a9c40a81cf44afcb0e` | Rust and recovered match at restore and after both UI closes |
| Store marker | `49e9ee0c765b141c36fa17846675c41e342399b5378de6f3fe3a1f14badc71e9` | Rust and recovered match; both unchanged |
| Synthetic profile locator | `92867b7fb3cd328e8cc1e200ee9f09b183af9ab073a5a07ad2ba325ffeee11cd` | Unchanged from restore through both UI runs and replacement |
| Recovered SQLite | `40e02e52e00d8a48056221457961a9379b327fa6e303f872082fb6a1a268744f` | Unchanged at all closed checkpoints; WAL absent after both closes |
| Post-replacement PNG | `135957d4024a047a4fbbcb42cdbb8937e53b21bb2eb3e77b0bcd07d9b287ac31` | Window-only capture, visually inspected |

## Logical SQLite verification

Opened only isolated copies with a read-only SQLite probe. The Rust fixture copy included its WAL. All four snapshots passed `integrity_check` and had zero foreign-key violations. The recovered database's schema and row fingerprints for all 45 tables matched across post-restore, initial close and replacement close. Retained records included 3 chats, 5 current messages, 5 reader documents, 1 captured media row, 1 retained original and 1 retained chunk; those rows also matched the Rust snapshot. The source SQLite base file and restored SQLite are not byte-identical: the source has a separate WAL and five tables already differed logically at the post-restore checkpoint (`browser_streams`, `capture_live`, `telegram_accounts`, `telegram_registration`, `work_account`). None of those changes arose during UI open or replacement. WAL/SHM appearing during the replacement UI run did not change the recovered database bytes at close.
