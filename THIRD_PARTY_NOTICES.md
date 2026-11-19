# Third-party references

## Telegram-Archive

Project: GeiserX/Telegram-Archive and its upstream contributors.

Repository: https://github.com/GeiserX/Telegram-Archive

Reference release: `v9.7.0`, commit `f12a676785f0b8dae75feab53ac1d4217cc27bfe`.

License declaration: GPL-3.0-or-later in the [pinned upstream README](https://github.com/GeiserX/Telegram-Archive/blob/f12a676785f0b8dae75feab53ac1d4217cc27bfe/README.md). The complete upstream license is retained at [third_party/telegram-archive/LICENSE](third_party/telegram-archive/LICENSE).

Selected source and test files are included unmodified for research, attributed by their original path and pinned URL in the [manifest](third_party/telegram-archive/manifest.json). Their license is separate from the MIT license for original TeleVault material. The snapshot is incomplete and is not installed, executed, or included in a TeleVault runtime.

TeleVault is implemented independently. The snapshot is research material, and its code and tests are kept under their original terms.

## Other researched projects

The [alternative-project report](docs/research/alternatives.md) links original sources and records observed licenses. No code from those other projects was imported. FFmpeg's actual distributed build, enabled codecs, and transitive dependencies need their own inventory when packaging begins.

## Original TeleVault material

Original TeleVault code and documentation use the root [MIT license](LICENSE), except material carrying its own license or third-party notice.

## GitHub-hosted development automation

- [actions/github-script v8.0.0, MIT](https://github.com/actions/github-script/blob/ed597411d8f924073f98dfc5c65a23a2325f34cd/LICENSE.md) supplies the GitHub API client for the ticket closure workflow.
- [actions/checkout v6.0.2, MIT](https://github.com/actions/checkout/blob/de0fac2e4500dabe0009e67214ff5f5447ce83dd/LICENSE) checks out the read-only fixture job. Neither action is part of the Windows executable folder.
