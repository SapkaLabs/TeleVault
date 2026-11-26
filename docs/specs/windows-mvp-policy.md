# Windows MVP capture, live changes and retained history

Status: user-confirmed MVP policy, 2026-11-12. Resolution: [Choose policy precedence, live application and retention semantics](https://github.com/SapkaLabs/TeleVault/issues/10). The [Windows policy implementation](https://github.com/SapkaLabs/TeleVault/pull/48) exercises discovery, selection and live application with synthetic accounts.

## Selection and initial capture

A connected account initially captures no chats until the owner selects them by name. Persist selection using scoped account/chat identity; names are display data, not keys. Renaming a chat must not silently change its selection. Newly discovered chats remain unselected unless explicitly chosen.

The user accepted one narrow continuity exception on 2026-11-17: a selected chat's verified, accessible migration successor can inherit selection within the same connected account, provided no explicit successor policy conflicts. Record the relationship and policy revision; never infer continuity from names or auto-join a chat. See the [archive identity contract](windows-mvp-archive.md).

Selecting a chat starts both:
- immediate live capture of new accessible messages and observed changes;
- background backfill of all currently accessible older messages and media, with live work prioritized.

The viewer is usable while backfill progresses. Record progress and source-unavailable/gap conditions without inventing completeness or a numeric throughput/latency promise. Earlier edits, deletions or media that Telegram no longer exposes cannot be reconstructed simply by fetching older message history. A first captured snapshot may already be edited; do not synthesize its missing earlier versions.

The MVP capture policy includes all accessible senders, text and media in explicitly selected chats. Unknown sender metadata does not silently exclude an otherwise selected message. No universal MIME/size filter or automatic original-media retirement is introduced. Storage/source limits produce explicit waiting/unavailable/error states, not a false policy-excluded or complete result. Unsafe media is retained under the separate safe-preview rules, not executed.

## Live selection changes and account controls

Deselecting a chat stops new capture and pauses unfinished downloads for it, retaining archive observations, media, selections/progress needed to resume, and Telegram authorization. Reselecting resumes recoverable work and checks currently accessible gaps. It does not guarantee replay of every change during the unobserved interval.

Account pause/disconnect follows the [local access contract](local-access.md). These higher-level controls restrict source activity even if a chat remains selected. No capture or source download may bypass a paused/disconnected account or unavailable storage. Archive reads for the authorized owner remain separate from source activity.

Save changes as a new desired revision with optimistic concurrency. Reject stale edits with a visible conflict instead of silently overwriting another browser tab. Workers reconcile persisted desired state, acknowledge applied state and display applying/applied/failed status; a lost wake-up is not permission to remain stale forever. No container recreation, Telegram reauthorization or archive reset is required for normal selection changes.

Define the effective cutover at a durable policy/control revision. New capture/work publication checks the applicable current account/chat state; an old in-flight attempt cannot silently resume or publish as newly available after deselection. Durably captured observations remain part of the archive even if their read projection is still pending. Preserve safely staged bytes/progress while pausing downloads; the job/identity decisions define the precise fence and restart mechanics.

This gives the MVP a small rule: account permits capture **and** chat is explicitly selected **and** storage/work admission is safe. The security/ownership checks remain mandatory. Advanced inherited workspace/account/chat/sender/media precedence is a later decision, not an implicit hierarchy implemented by this choice.

## Full captured message and media history

The human requires the complete history of **distinct captured changes**, including source deletions, for text and media. Normal capture appends observations instead of overwriting earlier history. A current view is a derived read projection.

Synthetic example, for one scoped message identity:

| Observation time | Captured text/source state | Media history |
| --- | --- | --- |
| t1 | `abc` | media A, with its availability/retained original |
| t2 | `abc123` | media B if replaced; A remains referenced |
| t3 | source deleted | deletion observation; retained A/B bytes remain |

A logical message key must include the decided workspace/account/peer context; `id123` alone is not a global key. Record observation time separately from any source-provided creation/edit time and preserve unknown values. A source deletion observed at t3 is not proof of the exact time deletion occurred in Telegram.

Replayed delivery of one transition must be duplicate-safe; a genuinely later change back to an earlier payload remains a distinct history item. Do not deduplicate the history solely by text or content hash. Backfill/reconciliation snapshots must be distinguishable from claimed source edits, and older backfill must not overwrite a newer captured edit/deletion in the current projection. Precise identity, ordering and provenance rules belong to the [archive decision](https://github.com/SapkaLabs/TeleVault/issues/12), informed by the intake/checkpoint prototype.

Media revisions retain their own metadata, availability and immutable references. Once bytes are captured, a later replacement/deletion cannot overwrite them or make them cleanup candidates while retained history refers to them. If an older version's bytes were never acquired and are unavailable, retain that fact; do not attach newer media to the older observation.

The authoritative observations are protected archive content, **not operational logs**. Keep raw authorization and private content out of diagnostics. Use the selected SQLite store for the observation history and read/search projections; this requirement does not select a separate broker, another database or a system-wide event-sourcing framework.

## Retention, deletion and later scope

Retain captured history and its referenced originals through source edits/deletions, deselection, pause, disconnect and ordinary restart. Full-disk pressure does not authorize automatic pruning. The local owner may permanently erase a disconnected account’s archive through the separate [account settings action](local-access.md#account-controls). It removes that account’s history and managed files while preserving other accounts’ archives. TeleVault records interrupted file cleanup and lets the owner retry it before reconnecting the account.

Advanced sender/media selectors, inherited-rule precedence, date/MIME/size options, external processing permission, transcode/derivative retirement and configurable retention follow the MVP. Keep them in a later decision rather than treating them as selected defaults. Source-deletion retention and the required captured-history model are already decided; later automation must respect them or explicitly reopen the choice.

The relevant part of R20 now has an explicit user clarification. Preserve its original evidence-informed provenance and distinguish remaining proposed metadata/provider additions rather than retroactively marking everything user-required.

## Proposed acceptance evidence

Trace R06–R10/R15–R20 and applicable A01/A02/A04/A05/A06/A09/A11/A12. No checks have run against an application.

1. A fresh account discovers named chats without capture; selection starts live capture plus full accessible-history backfill. New chats do not auto-enroll.
2. Synthetic live edits/deletions arriving during backfill are retained and remain current where appropriate; a stale snapshot cannot erase them. Show inaccessible-history/gap states honestly.
3. `abc -> abc123 -> deleted` and a media A/B replacement/deletion preserve all captured observations/references. Returning later to `abc` creates a real new history item; retrying the same transition creates no fake edit.
4. Deselect during backfill/download, save a newer selection from another tab and restart workers. Retain committed history and safe progress, enforce current selection/account state and reject stale policy writes.
5. Reselect after a gap, resume eligible downloads and distinguish unavailable older bytes from the current media version. Never silently merge peer/account identities by names or message numbers alone.
6. Captured history stays authorized; operational logs contain no private payload/credentials. Current read/search projections and future cleanup preserve referenced historical media.
7. The owner can see saved/applying/applied/failure state without resetting Telegram authorization or the archive. Paused/disconnected accounts and missing/full storage cannot be bypassed by queued work.

## References and implementation ownership

- [Baseline](baseline.md), [glossary](../../GLOSSARY.md), [local storage](windows-mvp-storage.md), and [threat model](windows-mvp-threat-model.md).
- [Archive identity/revisions/checkpoints](https://github.com/SapkaLabs/TeleVault/issues/12) and [durable jobs/events](https://github.com/SapkaLabs/TeleVault/issues/13) own the concrete schema, fences and replay implementation.
- [CQRS guidance](https://learn.microsoft.com/en-us/azure/architecture/patterns/cqrs) and [event-sourcing guidance](https://learn.microsoft.com/en-us/azure/architecture/patterns/event-sourcing) are conceptual references. The selected requirement is the captured-history/read-projection contract above, not every infrastructure or application-wide trade-off described in those patterns.


## Later decision ownership

[Choose later advanced rule precedence, reprocessing and retention](https://github.com/SapkaLabs/TeleVault/issues/23) retains the deferred hierarchy, selectors and lifecycle automation. It does not block the selected MVP policy.
