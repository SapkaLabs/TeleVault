# TeleVault

TeleVault archives selected Telegram chats and media and serves a browser reader with account and capture administration.

The Windows application runs on .NET 11 with native desktop controls and a web reader. It starts a fresh archive in the EF Core SQLite format. The Rust parity reference remains available at its pinned Git revision. [Implementation status](docs/specs/baseline.md#windows-implementation-status) · [Development build](docs/implementation/dotnet11-development-build.md) · [Rust reference](https://github.com/SapkaLabs/TeleVault/tree/f108a002af943f5d6628ce8cdd85c2483a0ba91b)

## Run on Windows

Install the x64 .NET 11 and ASP.NET Core 11 runtimes, extract the development ZIP and start `TeleVault.exe`. On first launch, set the administrator password in the browser and save the recovery codes. Sign in to open the dashboard. The reader listens only on this PC.

The default data folder is `%LOCALAPPDATA%\TeleVault`. To use another folder, start `TeleVault.exe --data-dir "D:\TeleVault"`. To relocate it, choose **Exit TeleVault** from the tray, move the whole folder and supply its new path on each launch. [Build and run](docs/implementation/dotnet11-development-build.md)

## Start here

1. [OpenSpec](openspec/README.md) — current behavior, proposed changes, release tasks and [requirement provenance](docs/specs/baseline.md).
2. [Architecture proposal](docs/specs/architecture.md) — candidate design, alternatives, and unresolved decisions.
3. [Upstream feature and logic inventory](docs/research/telegram-archive.md) — pinned Telegram-Archive source references and reuse guidance.
4. [Alternative projects](docs/research/alternatives.md) — six archive/client projects and related components, researched on 2026-11-10.
5. [Migrated issue history](openspec/history/README.md) — decisions, acceptance criteria, dependencies and discussions.

[Glossary](GLOSSARY.md) defines domain vocabulary. [Installed skills](docs/planning/installed-skills.md) records relevant skills on the preparation machine. Use the [OpenSpec workflow](openspec/README.md#working-agreement) for new work.

## Intended experience

Run locally and open a browser, or deploy with Docker. Sign into Telegram through the browser, select chats by name, configure capture and media rules, and watch the archive update. Changes are stored server-side and applied without recreating containers. Multiple Telegram accounts belong to explicitly isolated workspaces.

## Source references and licensing

The small [Telegram-Archive reference snapshot](third_party/telegram-archive/README.md) contains unmodified upstream source and tests under their original GPL-3.0-or-later declaration, with the upstream license and a SHA-256 manifest. The snapshot is research material.

TeleVault is independently implemented under the [MIT license](LICENSE). Third-party sources retain their own terms. See [third-party notices](THIRD_PARTY_NOTICES.md).
