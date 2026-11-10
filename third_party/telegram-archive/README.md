# Telegram-Archive reference snapshot

Unmodified selected files from GeiserX/Telegram-Archive `v9.7.0`, commit `f12a676785f0b8dae75feab53ac1d4217cc27bfe`, retrieved on 2026-11-10.

This is a deliberately incomplete research snapshot. It is not a Python application dependency and its tests are not runnable as a standalone Dialog Vault test suite. Full imports and dependencies remain upstream.

| Included file | Why it was retained |
|---|---|
| `telegram_archive/media_errors.py` | Precise classification of refreshable Telegram file-location failures. |
| `telegram_archive/message_utils.py` | Atomic download completion, declared-size checks, safe filenames, content hashing, media classification, and Telegram metadata normalization. |
| `telegram_archive/folder_utils.py` | Explicit folder membership precedence and separation between admission and display membership. |
| `telegram_archive/transcription_contract.py` | Provider outcome normalization, timestamped webhook verification, and option-sensitive attempt identity. |
| `tests/test_atomic_download_helpers.py` | Behavioral examples for temporary files and attacker-controlled filenames. |
| `tests/test_folder_utils.py` | Behavioral examples for Telegram folder membership. |
| `LICENSE` | Original upstream license text. |

[manifest.json](manifest.json) records exact source URLs, byte lengths, and SHA-256 checksums. Files were extracted directly from Git objects rather than modified checkout text. Git attributes preserve their bytes.

The upstream README declares GPL-3.0-or-later; see [LICENSE](LICENSE) and [repository notices](../../THIRD_PARTY_NOTICES.md). Preserve original files here. Add design interpretations to [the reuse analysis](../../docs/research/telegram-archive.md), not to this snapshot.
