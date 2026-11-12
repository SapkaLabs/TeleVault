# Domain docs

TeleVault uses a single domain context: `GLOSSARY.md` at the repository root and `docs/adr/` for resolved architectural decisions.

## Before domain work

- Read the [glossary](../../GLOSSARY.md) before exploring or naming domain concepts. Use its vocabulary in issues, hypotheses, specifications and code.
- Read existing ADRs relevant to the area being discussed. If `docs/adr/` or a relevant ADR does not exist, proceed; create ADRs lazily when a real decision is resolved.
- Read the [baseline](../specs/baseline.md) for scope and requirement provenance, and the [architecture proposal](../specs/architecture.md) for candidate designs. Preserve the distinction between user requirements, proposals and resolved decisions.

## Consumer rules

- Keep workspace ownership, application-user access and Telegram account/session authorization distinct.
- If a needed domain concept is missing or conflicts with existing language, resolve it through domain-modeling before recording new terminology.
- Keep the glossary about domain meaning. Put implementation trade-offs in specifications or ADRs.
- Surface a conflict with an existing ADR explicitly; a new proposal does not silently replace an accepted decision.
- Update resolved terms when agreed. Record an ADR when a hard-to-reverse, non-obvious choice has a real trade-off; link the authoritative Wayfinder resolution rather than duplicating its discussion.
