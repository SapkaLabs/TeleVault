# TeleVault

A Rust-first Telegram archive with browser-managed accounts and policies, multiple tenants, local or distributed blob storage, live updates, media processing, and MCP access.

**Status: specification and research.** There is no runnable application yet. This repository records the product baseline and the decisions needed before implementation.

## Start here

1. [Baseline requirements and acceptance scenarios](docs/specs/baseline.md) — authoritative product scope, with requirement provenance.
2. [Architecture proposal](docs/specs/architecture.md) — candidate design, alternatives, and unresolved decisions.
3. [Upstream feature and logic inventory](docs/research/telegram-archive.md) — pinned Telegram-Archive source references and reuse guidance.
4. [Alternative projects](docs/research/alternatives.md) — six archive/client projects and related components, researched on 2026-11-10.
5. [Wayfinder decision map](https://github.com/SapkaLabs/TeleVault/issues/1) — ongoing planning, with the [handoff prompt](docs/planning/wayfinder-prompt.md) as baseline context.
6. [Windows reader and settings specification](docs/specs/windows-mvp-ui.md) — selected navigation and acceptance scenarios, informed by the [Telegram-style UI research](docs/research/telegram-style-ui.md).
7. [Module interfaces and deployment roles](docs/specs/module-interfaces.md) — Windows runtime, ownership, transaction boundaries and later server roles.
8. [Staged delivery and release gates](docs/planning/staged-delivery.md) — first runnable slice, Windows MVP walkthrough, later milestones and requirement coverage.

[Glossary](GLOSSARY.md) defines domain vocabulary. [Installed skills](docs/planning/installed-skills.md) records relevant skills on the preparation machine. [Agent configuration](docs/agents/issue-tracker.md) defines GitHub tracker operations, with [triage labels](docs/agents/triage-labels.md) and [domain documentation rules](docs/agents/domain.md).

## Intended experience

Run locally and open a browser, or deploy with Docker. Sign into Telegram through the browser, select chats by name, configure capture and media rules, and watch the archive update. Changes are stored server-side and applied without recreating containers. Multiple Telegram accounts belong to explicitly isolated workspaces.

## Source references and licensing

The small [Telegram-Archive reference snapshot](third_party/telegram-archive/README.md) contains unmodified upstream source and tests under their original GPL-3.0-or-later declaration, with the upstream license and a SHA-256 manifest. It is research material, not an application dependency or a complete upstream installation. No Rust port has been made.

Original TeleVault code and documentation are licensed under [MIT](LICENSE). The application will be independently implemented; the upstream GPL source and tests are research references, not code to copy, adapt or translate into the application. Third-party material retains its own license. See [third-party notices](THIRD_PARTY_NOTICES.md) and the [licensing decision](https://github.com/SapkaLabs/TeleVault/issues/6).
