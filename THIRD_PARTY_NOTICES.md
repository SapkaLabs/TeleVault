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
- [actions/setup-node v6.3.0, MIT](https://github.com/actions/setup-node/blob/53b83947a5a98c8d113130e565377fae1a50d02f/LICENSE) selects the Node build toolchain for the Windows fixture job.

## Historical Rust W1 executable and embedded reader

[Cargo.lock at the Rust reference](https://github.com/SapkaLabs/TeleVault/blob/f108a002af943f5d6628ce8cdd85c2483a0ba91b/Cargo.lock) records exact crate versions and registry checksums. Use `cargo tree --locked --target x86_64-pc-windows-msvc --edges normal,build` in that checkout to reproduce the Windows dependency and build graph. The direct runtime dependencies are Axum 0.8.9, futures-util 0.3.34, getrandom 0.4.3, hex 0.4.3, rusqlite 0.43.0, serde 1.0.229, socket2 0.6.5, thiserror 2.0.21, Tokio 1.54.1 and windows-sys 0.61.2. The bundled SQLite source is supplied by libsqlite3-sys 0.40.0. Rust crate and SQLite licensing remain as distributed with their published sources.

[web/package-lock.json](web/package-lock.json) records the checked npm provenance. The embedded reader uses React 19.3.1, React DOM 19.3.1, Scheduler 0.28.0 and Zod 4.6.7, each MIT. TypeScript, esbuild and Playwright are build or test tools. The release qualification records the exact distributed artifact and includes its resolved dependency notices.

## Historical Rust W2 Telegram and protected account setup

[Grammers revision e61cf8585e1e9969ab81eda9fb4725a1500e2d86](https://codeberg.org/Lonami/grammers/src/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86) supplies its 0.12.0 client, sender, session, TL and crypto crates and the 2.0.0 TL parser. These upstream crates are available under [MIT](https://codeberg.org/Lonami/grammers/src/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/LICENSE-MIT) or [Apache-2.0](https://codeberg.org/Lonami/grammers/src/commit/e61cf8585e1e9969ab81eda9fb4725a1500e2d86/LICENSE-APACHE). TeleVault uses the public session interface with serialization and its own DPAPI protection. Grammers' optional SQLite session is excluded from the resolved graph.

The other direct additions are num-bigint 0.5.1, serde_json 1.0.154 and zeroize 1.9.2, each MIT or Apache-2.0. Windows DPAPI is called through the existing windows-sys dependency. [Cargo.lock at the Rust reference](https://github.com/SapkaLabs/TeleVault/blob/f108a002af943f5d6628ce8cdd85c2483a0ba91b/Cargo.lock) pins the exact dependency graph and Git source revision.

Windows capture uses sha2 0.11.1, MIT or Apache-2.0, for stable observation fingerprints. This version was already present in the locked Grammers dependency graph.

## Historical Rust Windows executable folder

The [package recipe](docs/implementation/windows-package.md) creates an artifact manifest from Cargo's compiled dependency units and the npm inputs that contributed to the browser bundle. It copies the corresponding notices, including the Rust standard library license inventory and the bundled SQLite source notice. The Windows build uses the MSVC C runtime statically and records the exact toolset in the manifest. [SQLite public-domain dedication](https://sqlite.org/copyright.html) · [Microsoft Visual C++ runtime terms](https://visualstudio.microsoft.com/license-terms/vs2026-ga-visualcpp-v14-redist-runtime/)

## .NET Telegram authorization

- WTelegramClient 4.4.11 calls Telegram through its public typed methods and supplies the client session serialization callback. The package pins source revision `3bc41d719e2d95c5432bab8cb1d8b75080cc1de6`. [Upstream MIT license](https://github.com/wiz0u/WTelegramClient/blob/3bc41d719e2d95c5432bab8cb1d8b75080cc1de6/LICENSE.txt) · [Packaged copy](scripts/windows/package/dotnet-licenses/WTelegramClient-LICENSE.txt)
- System.Security.Cryptography.ProtectedData 11.0.0 protects the session bytes under the Windows user account. The Windows package includes the NuGet runtime implementation. [Upstream MIT license](https://github.com/dotnet/dotnet/blob/297acf930fb0f5c07fd4e51d78e521b4ad2e5d1f/LICENSE.TXT) · [Packaged notice](scripts/windows/package/dotnet-licenses/ProtectedData-NOTICE.txt)

## Avalonia desktop host

- Avalonia 12.1.6 supplies the desktop platform adapters, Fluent theme, icon, tray and native folder picker. [Pinned Avalonia source and MIT license](https://github.com/AvaloniaUI/Avalonia/blob/cf8e564674700348947e93ab19105f27afe859a9/licence.md) · [Packaged license](scripts/windows/package/dotnet-licenses/Avalonia-LICENSE.txt)
- Avalonia.Angle.Windows.Natives 2.1.27548.20260419, SkiaSharp 3.119.4 and HarfBuzzSharp 8.3.1.3 provide rendering and text shaping. The ANGLE license and the shared SkiaSharp and HarfBuzzSharp license and notices come from the Windows native-asset NuGet packages. [ANGLE license](scripts/windows/package/dotnet-licenses/ANGLE-LICENSE.txt) · [SkiaSharp and HarfBuzzSharp license](scripts/windows/package/dotnet-licenses/SkiaSharp-HarfBuzzSharp-LICENSE.txt) · [Native notices](scripts/windows/package/dotnet-licenses/SkiaSharp-HarfBuzzSharp-NOTICE.txt)
- MicroCom.Runtime 0.11.6 and Tmds.DBus.Protocol 0.94.1 provide interop for the toolkit. [MicroCom MIT license](scripts/windows/package/dotnet-licenses/MicroCom-LICENSE.txt) · [Tmds.DBus MIT license](scripts/windows/package/dotnet-licenses/Tmds.DBus-LICENSE.txt)

## .NET archive storage

Entity Framework Core 11.0.0 and its relational extensions implement shared archive operations. The SQLite provider uses EF Core SQLite and Microsoft.Data.Sqlite 11.0.0. The EF Core design package is a build dependency for migration authoring. All use the same MIT notice included in the Windows package. [EF Core source license](https://github.com/dotnet/efcore/blob/v11.0.0/LICENSE.txt) · [Packaged copy](scripts/windows/package/dotnet-licenses/Microsoft.Data.Sqlite-LICENSE.txt)

## .NET diagnostic file writer

- NLog 6.2.2 uses its public MethodCallTarget to route typed application records. [Pinned source and BSD-3-Clause license](https://github.com/NLog/NLog/blob/d9ebf823ee8ba54977c336709928a96a58c6259/LICENSE.txt)
- Apache Log4j API, Core and JSON Template Layout 2.26.1 provide file rotation, retention and JSON formatting. JSpecify 1.0.0 supplies annotations in the resolved Maven graph. [Apache-2.0 license and Log4j sources](https://github.com/apache/logging-log4j2/tree/rel/2.26.1) · [JSpecify sources](https://github.com/jspecify/jspecify/tree/v1.0.0)
- IKVM 8.16.3 and its Windows runtime image run the Maven libraries in the .NET 11 process. The published image's `ikvm/win-x64/LICENSE.md` is identical to the IKVM package's license inventory. IKVM.Maven.Sdk 1.12.2 is a build dependency. [Pinned IKVM source and license](https://github.com/ikvmnet/ikvm/tree/0ba72f4545e40138ebf378f7abd56b89a60f179b) · [IKVM Maven SDK](https://github.com/ikvmnet/ikvm-maven/releases/tag/1.12.2)
