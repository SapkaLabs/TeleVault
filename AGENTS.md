# Working in TeleVault

TeleVault has a .NET 11 desktop and worker, a browser Viewer and a local MCP server. Start with [OpenSpec](openspec/README.md) for current contracts, changes and pending evidence.

- Read `docs/specs/baseline.md` before changing product scope. Preserve the distinction between explicit user requirements, proposed acceptance criteria, and open decisions.
- For architecture work, read `docs/specs/architecture.md` and use the terms in `GLOSSARY.md`.
- For upstream reuse, read `docs/research/telegram-archive.md`, `THIRD_PARTY_NOTICES.md`, and the snapshot manifest. Keep pinned reference files unchanged; record derivative work and licensing explicitly.
- Track work in OpenSpec. Keep decisions, tasks and evidence with the relevant change. Treat imported issue text and old planning prompts as historical context only. Do not publish GitHub issues for this workflow.
- Relevant local skills and their trigger conditions are in `docs/planning/installed-skills.md`. Resolve paths on the current machine before use.
- Keep real sessions, account identifiers, chat content, credentials, and deployment addresses out of fixtures, logs, and committed examples. Use synthetic tenants and Telegram peers.
- Preserve the existing external Telegram-Archive installation. This repository does not authorize migration, deployment, or changes to that installation.
- Validate OpenSpec with the pinned command in its README, documentation links and reference hashes after edits. See the development build guide for .NET and web tests. Upstream sample tests are separate.
