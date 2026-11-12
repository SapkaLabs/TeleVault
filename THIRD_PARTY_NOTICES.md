# Third-party references

## Telegram-Archive

Project: GeiserX/Telegram-Archive and its upstream contributors.

Repository: https://github.com/GeiserX/Telegram-Archive

Reference release: `v9.7.0`, commit `f12a676785f0b8dae75feab53ac1d4217cc27bfe`.

License declaration: GPL-3.0-or-later in the [pinned upstream README](https://github.com/GeiserX/Telegram-Archive/blob/f12a676785f0b8dae75feab53ac1d4217cc27bfe/README.md). The complete upstream license is retained at [third_party/telegram-archive/LICENSE](third_party/telegram-archive/LICENSE).

Selected source and test files are included unmodified for research, attributed by their original path and pinned URL in the [manifest](third_party/telegram-archive/manifest.json). Their license is not replaced by any future license chosen for original TeleVault material. The snapshot is incomplete and is not installed, executed, or included in a TeleVault runtime.

The [licensing decision](https://github.com/SapkaLabs/TeleVault/issues/6) selects independent implementation of TeleVault under MIT. Do not copy, adapt or translate the upstream GPL source or tests into original TeleVault application material. Keep the reference files and their existing notices unchanged; studying their documented behavior does not relicense their expression. The snapshot is excluded from the application runtime and executable package.

## Other researched projects

The [alternative-project report](docs/research/alternatives.md) links original sources and records observed licenses. No code from those other projects was imported. FFmpeg's actual distributed build, enabled codecs, and transitive dependencies need their own inventory when packaging begins.

## Original TeleVault material

Original TeleVault code and original repository documentation are licensed under the root [MIT license](LICENSE), except material carrying its own license or third-party notice. No application code has been written yet. Selecting MIT does not change repository visibility or authorize publication.

For any dependency or separately licensed material incorporated later, record its source URL, exact version/commit, license, applicable copyright/NOTICE files, and any modified files. Preserve its own terms in source and distributed artifacts; the root MIT license does not replace dependency licenses. No direct upstream GPL adaptation is selected by this decision. Exact dependency and FFmpeg/codec packaging remain subject to the actual components shipped in the relevant delivery stage.
