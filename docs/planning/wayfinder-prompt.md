# Wayfinder handoff prompt

Use the following prompt in an agent session opened at `D:/src/dialog-vault` (or another clone of `SapkaLabs/dialog-vault`). This file was prepared for the user; Wayfinder has not yet been launched.

---

Use **$wayfinder** to chart the decision map for **Dialog Vault** in `SapkaLabs/dialog-vault`.

Read the installed skill at `C:/Users/Bonda/.agents/skills/wayfinder/SKILL.md` and follow its charting workflow. If this machine differs, resolve the skill by name first. Use the GitHub tracker configured in `docs/planning/issue-tracker.md`; this invocation authorizes creation of the Wayfinder map and decision tickets in this repository.

## Destination

Find the route to an implementation-ready specification and staged delivery plan for a Rust-first Telegram archive with browser administration. Resolve the architectural and product choices necessary to build it reliably in native-local and Docker/server deployments. The destination is a sufficiently decided design and its acceptance criteria, not a completed application.

## Read first

1. `AGENTS.md` and `README.md` for repository status and workflow.
2. `docs/specs/baseline.md` for requirements R01–R21, provenance, journeys, acceptance scenarios, and scope.
3. `GLOSSARY.md` for workspace, application user, Telegram account, original, derivative, and policy meanings.
4. `docs/specs/architecture.md` for candidate modules, consistency/security contracts, and seed questions D01–D12.
5. `docs/research/telegram-archive.md` and `docs/research/alternatives.md` for the inspected prior art, limits, and reusable behavior.
6. `THIRD_PARTY_NOTICES.md` and `third_party/telegram-archive/manifest.json` before deciding source reuse. Inspect individual reference files only when their behavior bears on a decision.
7. `docs/planning/installed-skills.md` for verified local skills and conditional triggers.

## Standing requirements and preferences

The baseline already records the user's answers: Rust as much as practical; browser UI without a native desktop shell; native-local and Docker operation; secure local/distributed blobs; independent tenants and multiple connected Telegram accounts; browser-driven server-side login/configuration and chat selection; granular chat/sender/media rules; immediate browser updates; MCP; external media-to-text connectors; and built-in transcoding. A React UI is acceptable, and Telegram-like visual fidelity is secondary.

All media in explicitly selected chats must remain a supported policy. Storage should be expandable. Routine policy changes should apply live without losing authorization or archive state. Users must be able to select chats by name before any archive exists.

Treat explicit `U` requirements as constraints. Preserve the `D` and `E` provenance markers: proposed technical choices and research additions need decisions, not retroactive claims that the user specified them. The proposed framework, databases, codecs, providers, operating systems, license and numerical performance targets are not locked.

The user values direct, focused discussion. Consult the provided material before asking a question; do not ask them to repeat settled requirements or offer unrelated tools/workarounds. Ask only questions that affect a real decision. Let the human answer human-in-the-loop tickets.

## Skills

Use `wayfinder`, and its required `grilling` and `domain-modeling` skills for destination/frontier discussion. Consult `codebase-design` for module interfaces. Use `research` for missing external facts and `prototype` for a narrowly bounded experiment that resolves a decision.

When a decision involves Rust types, state machines or external-input validation, load the respective `principle-type-system-discipline`, `principle-model-the-domain`, or `principle-boundary-discipline` skill. Use `frontend-design` and `typescript-best-practices` only when working on relevant UI/TypeScript artifacts. Use `cybersecurity` for the explicit threat-model/security-design decision. Read each skill's actual file when applying it; the registry is not a substitute. `tdd` and `code-review` are available for later appropriate work, not mandatory planning ceremony.

## Charting expectations

- Confirm the destination from the recorded baseline, then surface unresolved choices breadth-first. Use D01–D12 as seed questions, refining rather than mechanically creating every row as a ticket.
- Create one map and specific decision tickets, with native parent/dependency relationships and only Wayfinder labels. Create issues first and wire real IDs second. Follow the installed skill's charting stop condition and research delegation workflow.
- Address release scope/platforms and scale; license/reuse; Telegram library/session ownership; tenant/auth/MCP model; threat model/encryption/key recovery; local/server metadata and blob implementations; policy precedence and retention; archive identity/revisions/checkpoints; durable jobs/events/replay; media/provider contracts; and export/backup/restore guarantees.
- Distinguish decision questions from implementation tasks. A research result can narrow choices; a human preference is not resolved by an agent guessing an answer.
- Each resolved choice must name alternatives, reasoning, operational/security implications, relevant requirement IDs, and observable evidence or acceptance scenarios. Record assumptions and unsupported claims explicitly.
- Validate the full workflow: browser login → discover chats → select policy → capture text/media → live UI → apply policy change → restart/recover. Preserve tenant isolation throughout, including jobs, callbacks, blobs, search and MCP.
- Keep the first release coherent and incrementally deliverable while retaining the foundational tenant/session/job/configuration contracts. Broader milestones must trace to baseline requirements.

## Boundaries

Produce the decision map, evidence and eventual implementation-ready design. Production application implementation and deployment are outside this planning invocation. Focused prototypes may be created only to resolve a decision under the installed workflow. Preserve the existing external Telegram-Archive installation and its data.

Use synthetic examples. Do not import real credentials, Telegram sessions, private messages, home-network addresses or production configuration. Read the GPL source inventory before proposing a port; do not relabel upstream code under a different license.

At the end of the charting session, report the map link, frontier tickets by linked title, the remaining decisions needing human input, and active research. Follow Wayfinder's per-session limits rather than trying to resolve the entire product in one turn.
