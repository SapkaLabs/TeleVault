# Dialog Vault

A Rust-first Telegram archive with browser-managed accounts and policies, multiple tenants, local or distributed blob storage, live updates, media processing, and MCP access.

**Status: specification and research.** There is no runnable application yet. This repository records the product baseline and the decisions needed before implementation.

## Start here

1. [Baseline requirements and acceptance scenarios](docs/specs/baseline.md) — authoritative product scope, with requirement provenance.
2. [Architecture proposal](docs/specs/architecture.md) — candidate design, alternatives, and unresolved decisions.
3. [Upstream feature and logic inventory](docs/research/telegram-archive.md) — pinned Telegram-Archive source references and reuse guidance.
4. [Alternative projects](docs/research/alternatives.md) — six archive/client projects and related components, researched on 2026-11-10.
5. [Wayfinder handoff prompt](docs/planning/wayfinder-prompt.md) — ready to use from this repository.

[Glossary](GLOSSARY.md) defines domain vocabulary. [Installed skills](docs/planning/installed-skills.md) records relevant skills on the preparation machine. [Tracker instructions](docs/planning/issue-tracker.md) configure GitHub for a future Wayfinder run.

## Intended experience

Run locally and open a browser, or deploy with Docker. Sign into Telegram through the browser, select chats by name, configure capture and media rules, and watch the archive update. Changes are stored server-side and applied without recreating containers. Multiple Telegram accounts belong to explicitly isolated workspaces.

## Source references and licensing

The small [Telegram-Archive reference snapshot](third_party/telegram-archive/README.md) contains unmodified upstream source and tests under their original GPL-3.0-or-later declaration, with the upstream license and a SHA-256 manifest. It is research material, not an application dependency or a complete upstream installation. No Rust port has been made.

The license for future original Dialog Vault application code has not been selected. Reusing or translating reference code must retain attribution and be evaluated against the chosen distribution/license model. See [third-party notices](THIRD_PARTY_NOTICES.md).
