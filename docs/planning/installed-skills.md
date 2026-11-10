# Skills available on the preparation machine

Verified on 2026-11-10 by reading the filesystem. Root: `C:/Users/Bonda/.agents/skills`. Exact paths and SHA-256 hashes are recorded in [installed-skills.json](installed-skills.json). These are personal installed skills, not bundled project dependencies. Resolve them again on another machine; do not assume a catalog entry alone proves a file exists.

## Wayfinder planning

| Skill | Local SKILL.md path | When to use |
|---|---|---|
| wayfinder | `C:/Users/Bonda/.agents/skills/wayfinder/SKILL.md` | Explicitly invoke to chart or work the decision map. Planning is its default; the handoff prompt does not run itself. |
| grilling | `C:/Users/Bonda/.agents/skills/grilling/SKILL.md` | Wayfinder's required live discussion for genuinely unresolved product/architecture choices; ask focused questions, treating recorded requirements as answers already given. |
| domain-modeling | `C:/Users/Bonda/.agents/skills/domain-modeling/SKILL.md` | Clarify workspace/account/peer/policy terminology and update glossary or record a resolved architectural tradeoff. |
| research | `C:/Users/Bonda/.agents/skills/research/SKILL.md` | Resolve unknown facts against primary sources; follow its delegated research workflow without treating source claims as tested behavior. |
| prototype | `C:/Users/Bonda/.agents/skills/prototype/SKILL.md` | A throwaway experiment answers a particular decision; distinguish prototype evidence from production implementation. |
| codebase-design | `C:/Users/Bonda/.agents/skills/codebase-design/SKILL.md` | Define deep Rust modules with small interfaces and testable seams. |
| writing-for-agents | `C:/Users/Bonda/.agents/skills/writing-for-agents/SKILL.md` | Edit AGENTS.md or agent-facing handoffs; use concise context pointers and checkable completion criteria. |

## Conditional design and later implementation

| Skill | Local SKILL.md path | When to use |
|---|---|---|
| principle-type-system-discipline | `C:/Users/Bonda/.agents/skills/principle-type-system-discipline/SKILL.md` | Design Rust types and interfaces, semantic IDs, exhaustive states, and boundary parsing. |
| principle-model-the-domain | `C:/Users/Bonda/.agents/skills/principle-model-the-domain/SKILL.md` | Model login, job, policy application, synchronization and retention state. |
| principle-boundary-discipline | `C:/Users/Bonda/.agents/skills/principle-boundary-discipline/SKILL.md` | Wire validation, external provider/Telegram inputs, configuration and error handling. |
| frontend-design | `C:/Users/Bonda/.agents/skills/frontend-design/SKILL.md` | Prototype or implement the browser experience after its behavioral requirements are established. |
| typescript-best-practices | `C:/Users/Bonda/.agents/skills/typescript-best-practices/SKILL.md` | Read/write TypeScript or TSX, including a React prototype. |
| tdd | `C:/Users/Bonda/.agents/skills/tdd/SKILL.md` | A later task explicitly calls for test-first development or integration tests. |
| code-review | `C:/Users/Bonda/.agents/skills/code-review/SKILL.md` | A later review evaluates an actual diff against a fixed baseline and specification. |
| cybersecurity | `C:/Users/Bonda/.agents/skills/cybersecurity/SKILL.md` | Deliberate security architecture/threat-model review; select the narrow workflow, not a generic unsolicited pentest. |

No Rust-specialist skill was found in the enumerated `.agents/skills` or `.codex/skills` SKILL.md files. Use the installed type/domain/module skills and primary Rust/library documentation. This statement concerns the inspected directories, not every marketplace or skill installation on the machine.

Read only the skills needed for the current decision. Installing skills, running security scans, starting implementation, or deploying the app are not prerequisites to preparing the map. The registry is a verified set of useful options, not an instruction to run all of them.
