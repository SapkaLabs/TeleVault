# Working in TeleVault

This repository currently contains specifications, research, and an attributed upstream reference snapshot. No application or build system exists yet.

- Read `docs/specs/baseline.md` before changing product scope. Preserve the distinction between explicit user requirements, proposed acceptance criteria, and open decisions.
- For architecture work, read `docs/specs/architecture.md` and use the terms in `GLOSSARY.md`.
- For upstream reuse, read `docs/research/telegram-archive.md`, `THIRD_PARTY_NOTICES.md`, and the snapshot manifest. Keep pinned reference files unchanged; record derivative work and licensing explicitly.
- For Wayfinder, use the [decision map](https://github.com/SapkaLabs/TeleVault/issues/1) and `docs/planning/wayfinder-prompt.md`. Publish decision tickets only when Wayfinder is invoked.
- Relevant local skills and their trigger conditions are in `docs/planning/installed-skills.md`. Resolve paths on the current machine before use.
- Keep real sessions, account identifiers, chat content, credentials, and deployment addresses out of fixtures, logs, and committed examples. Use synthetic tenants and Telegram peers.
- Preserve the existing external Telegram-Archive installation. This repository does not authorize migration, deployment, or changes to that installation.
- Validate documentation links and reference hashes after edits. There are no application tests to run until an implementation is added; upstream sample tests are not TeleVault tests.

## Agent skills

### Issue tracker

GitHub Issues in SapkaLabs/TeleVault. Before tracker operations, read [tracker instructions](docs/agents/issue-tracker.md).

### Triage labels

For issue triage, use the [label mapping](docs/agents/triage-labels.md).

### Domain docs

Single-context: root `GLOSSARY.md` and `docs/adr/`. Before domain work, read [domain documentation rules](docs/agents/domain.md).
