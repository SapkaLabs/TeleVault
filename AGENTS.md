# Working in Dialog Vault

This repository currently contains specifications, research, and an attributed upstream reference snapshot. No application or build system exists yet.

- Read `docs/specs/baseline.md` before changing product scope. Preserve the distinction between explicit user requirements, proposed acceptance criteria, and open decisions.
- For architecture work, read `docs/specs/architecture.md` and use the terms in `GLOSSARY.md`.
- For upstream reuse, read `docs/research/telegram-archive.md`, `THIRD_PARTY_NOTICES.md`, and the snapshot manifest. Keep pinned reference files unchanged; record derivative work and licensing explicitly.
- For Wayfinder, use `docs/planning/wayfinder-prompt.md` and `docs/planning/issue-tracker.md`. The preparation request created a handoff, not a live map; only publish decision tickets when Wayfinder is invoked.
- Relevant local skills and their trigger conditions are in `docs/planning/installed-skills.md`. Resolve paths on the current machine before use.
- Keep real sessions, account identifiers, chat content, credentials, and deployment addresses out of fixtures, logs, and committed examples. Use synthetic tenants and Telegram peers.
- Preserve the existing external Telegram-Archive installation. This repository does not authorize migration, deployment, or changes to that installation.
- Validate documentation links and reference hashes after edits. There are no application tests to run until an implementation is added; upstream sample tests are not Dialog Vault tests.
