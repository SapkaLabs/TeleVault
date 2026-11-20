# Windows MVP archive identity and captured observations

Status: user-approved product choices, 2026-11-17; technical invariants below are derived design obligations. See the [Windows capture implementation and synthetic evidence](https://github.com/SapkaLabs/TeleVault/pull/49). Authority: [Choose archive identity, observed revisions and checkpoint invariants](https://github.com/SapkaLabs/TeleVault/issues/12).

The human accepted separate account archive views, visible “Deleted in Telegram” markers with retained history, and continued capture through verified accessible chat migrations. Existing [capture policy](windows-mvp-policy.md), [transport ownership](windows-mvp-telegram.md), [storage](windows-mvp-storage.md) and [security](windows-mvp-threat-model.md) contracts remain binding. This decision refines R05/R06/R08/R17/R18/R20 and A02/A03/A06/A11–A13 without changing their original provenance.

## Identity and independent account archives

Use a stable internal workspace identifier and stable internal connected-account identifier. Bind the latter to the authenticated Telegram user identity when login succeeds; a phone number, display name, username, authorization key or session filename is not the account's archive identity. Within a workspace, reconnecting that verified Telegram identity resumes its existing account archive with a new authorization/ownership generation. Do not create a second active owner for the same connection. A different Telegram identity cannot be attached to the former account archive as a replacement. A source identity verified in another workspace does not grant access to this workspace.

Authorization can expire or be revoked without changing archive identity. Preserve account provenance, selected chats, observations and coverage through pause, disconnect and fresh login. Restore follows the existing fresh-login/identity-verification contract; it does not blindly reactivate restored jobs or control state.

| Record | Identity and ownership rule |
|---|---|
| Source peer/chat | Workspace + connected account + protocol peer kind + source peer ID; maintain a stable internal reference for callers |
| Source message | Scoped peer reference + source message ID; never use the numeric message ID alone |
| Captured observation | Immutable internal observation identity, owning message/account/workspace, origin, payload/source state and provenance |
| Media revision | Owning observation + attachment position/role and versioned source metadata; file-reference refresh is distinct from a new revision |
| Retained blob | Managed immutable stored bytes with authorized workspace/account observation references; a hash or Telegram file ID alone grants no access |
| Source checkpoint | Workspace/account + synchronization stream/domain + versioned source position and ownership generation |
| Backfill cursor | Workspace/account/chat + scan identity and durable page progress; independent of live source checkpoints |

The concrete C# types, storage schema and source-position encoding follow the pinned client interface. Validate external identifiers and tagged variants at the transport boundary; never flatten different peer kinds or optional source identities into interchangeable integers. If an incoming deletion or other update omits enough context to identify one message safely, retain its scoped unresolved evidence for reconciliation. Do not fan it out to every matching message number. Any adapter inference from protocol context must be documented and exercised before it can mutate a current message view.

Two accounts observing one source chat retain separate message identities, histories, capture policies and coverage. The MVP viewer is account-specific. It does not silently deduplicate messages across accounts or use one account's greater visibility to fill the other's gaps. Physical storage reuse, if later supported within the accepted storage boundary, cannot merge observation ownership or alter authorization. Global cross-workspace deduplication is not selected here.

## Observation history, repeated delivery and current views

Durably retain each distinct captured text/media change and source deletion. Each observation records:

- its stable internal identity and complete owning scope;
- origin: live source update, backfill snapshot or reconciliation snapshot;
- source message/media/sender data as observed, including missing/unknown fields;
- source creation/edit/deletion timestamp only when actually supplied, and observation time separately;
- available source ordering/transition evidence, delivery provenance and the policy/control revision under which capture was admitted;
- any ambiguity about identity, order or historical coverage.

Use durable local intake order to explain when TeleVault learned something; it is not proof of Telegram event order. Retain historical sender references and observed display metadata. A later rename/profile change must not rewrite what the old observation recorded; updated directory metadata can be displayed separately. Unknown or inaccessible senders remain explicit and do not silently exclude selected-chat capture.

Separate **delivery replay identity** from **source transition evidence**. Replaying a committed intake record uses its saved identity and cannot append another observation or publish another logical outcome. When the adapter supplies sufficient scoped source evidence to establish that two network deliveries represent the same transition, persist that deduplication evidence and link the deliveries to one observation. Do not assume every Telegram event has a globally unique event ID or that a timestamp alone distinguishes transitions.

Equal content alone is not a duplicate rule: `abc → abc123 → abc` retains three captured transitions. Repeated identical history snapshots need not create another edit; they are repeat sightings of the same observed state unless evidence establishes a distinct transition. If two inputs cannot be proved to be a retry or a new transition, retain the evidence as an unresolved/repeated observation with explicit uncertainty, not a fabricated confirmed edit and not silently discarded evidence. No universal content hash, message ID or “largest timestamp wins” rule meets the contract.

The current conversation and search are rebuildable projections of retained observations plus their resolutions. Apply source ordering only where the adapter establishes comparable order. Preserve an older backfill snapshot as historical evidence without replacing a newer live edit/deletion. A reconciliation response can establish a newer accessible current state only under a documented request/response synchronization rule; its later arrival time alone is insufficient. An unresolved ordering conflict remains visible and cannot silently change the confirmed current state. Resolutions append provenance rather than rewriting original captured evidence.

This contract chooses conservative ambiguity handling instead of inventing missing source facts. The [Grammers experiment](https://github.com/SapkaLabs/TeleVault/issues/24) observed two difference messages sharing an endpoint and an account-wide deletion without a peer. Preserve each admitted revision and leave ambiguous deletions unresolved. A completed receiver batch can advance the archive checkpoint only after every outcome is durable.

## Deletion and loss of access

An attributable source-deletion observation produces a visible “Deleted in Telegram” marker in the current conversation. Its historical text/media remain available to the authorized owner through history. If deletion is the first captured evidence, show that no earlier version was captured; do not fabricate one. The observation timestamp does not imply an exact source deletion time.

Unavailable history, permission loss, leaving a chat, revoked authorization or a temporarily empty result is not by itself a confirmed deletion. Represent access/availability separately from content state and retain previously captured content. A later snapshot must not silently resurrect a confirmed deletion; conflicting source evidence needs reconciliation with explicit provenance. Search must label deletion status and never present a retained old version as current live source content. Whether search offers a dedicated all-revisions mode is later UI design, not a reason to discard history.

Source deletion, message media replacement and ordinary account controls never erase retained originals. Only a separately confirmed archive-deletion lifecycle can remove retained archive content under its own future contract.

## Verified migration continuity

Persist a directed predecessor/successor relationship with scoped source evidence and observation time. Keep each peer/message identity and its history intact; a migration link is not a rewrite of source keys or automatic equivalence between message IDs. Present linked history as a continuing conversation with the transition identified. A matching chat title, sender set or copied text is not migration evidence.

Continue capture onto the successor only when all conditions hold: the predecessor was selected; migration evidence is verified; both sides belong to the same connected account/workspace; the successor is accessible; no explicit successor policy conflicts; and current account/storage admission permits capture. Do not auto-join a chat. Record the inherited selection as a durable policy revision with the migration evidence; apply optimistic concurrency so a simultaneous explicit owner change wins or produces a visible conflict. Previously queued work must honor the resulting current controls.

If the successor is already explicitly selected, retain that selection and link history without resetting capture. If it is explicitly deselected, leave it deselected and request the owner's choice. If continuity is uncertain or access is absent, expose the reason and require a decision when appropriate; never guess from names. Keep the predecessor's accessible backfill/progress separate and do not invent a cursor translation into the successor. Each account verifies its own relationship and continuity; another account's evidence cannot silently enroll it.

This is the accepted narrow exception to “newly discovered chats remain unselected.” Unrelated newly discovered chats still require explicit selection. No general rule inheritance engine is introduced for the MVP.

## Durable checkpoints, backfill and fencing

The account owner receives updates into bounded work and controls durable admission. Within one SQLite transaction, verify workspace/account ownership generation and applicable control/policy revision, then record either accepted observation/intake evidence or a legitimate policy outcome, and advance only the associated recoverable source progress. Include durable required follow-up work/publication intent in that transaction so a crash cannot leave content with a lost required action; the [jobs/events decision](https://github.com/SapkaLabs/TeleVault/issues/13) chooses that representation and replay lifecycle.

Do not advance past a selected-chat input that has not been durably retained, past an unresolved stream hole, or on failed/full storage. It is valid to advance protocol progress for an out-of-policy update only after its applicable outcome is durable; that does not claim content was archived. A bounded unresolved envelope can count as durable intake, but its projection/coverage must remain unresolved and recoverable. Once admitted durably, its projection completes even if the chat is subsequently deselected; source work and new publications still obey current control revisions.

Live source checkpoints, history-page cursors, SDK receiver/session state, browser event cursors and media byte offsets have different meanings. A backfill page cursor commits only with all required outcomes for that page. Preserve its scan bounds and pagination evidence; retry an interrupted page without inventing edits or skipping outcomes. History scans cannot certify unobserved historical revisions. Repeated discovery and bulk SDK state sync must not move the archive's durable source position. The selected library may have an independent persistence boundary; no atomic transaction across that boundary is presumed.

Ownership generations increase durably on takeover/replacement. A worker must check the current generation in the transaction that changes records or checkpoints, not only at task start. Losing ownership prevents commits, and a timed-out old worker cannot regain ownership using an old generation. The Windows MVP uses local process/archive ownership rather than a distributed coordinator. Later server deployment must preserve the same invariant.

Live capture is prioritized while background backfill progresses. On recovery, first reconstruct committed intake/projection/work intent, then resume source work from the supported checkpoint under a new owner generation. Record known gaps and uncertainty when replay availability or the receipt-to-commit window is unverified. Reconciliation may add evidence but cannot erase a known missed-revision interval just because current content matches. UI progress distinguishes backfill progress, current capture state and coverage limitations; no single “100% complete history” claim is inferred from reaching a page boundary.

## Media revisions and publication

Retain per-observation media metadata and the original bytes when acquired. A pending/unavailable media record is valid historical evidence, not a completed download. An expired download reference can be refreshed only for the same verified intended media revision; if the source now supplies a different revision, record old bytes unavailable and attach the new revision to its own observation. A physical byte hash can verify storage equality without proving message/event identity.

Stage/verify/publish media under the [storage contract](windows-mvp-storage.md), then atomically attach the authorized immutable blob reference and durable completion intent. SQL and filesystem publication do not form one transaction: recover orphan staging/publication explicitly. Old-worker or deselected work cannot attach bytes or advance a transfer result without satisfying current generation/control rules. Safe staged bytes can remain resumable; retained old observation references prevent ordinary garbage collection of their originals.

## Acceptance scenarios and limits

The checks below define the archive contract. The Windows capture fixtures exercise committed batches, retained history and recovery with synthetic inputs. [Capture implementation and results](https://github.com/SapkaLabs/TeleVault/pull/49)

| Scenario | Required observation |
|---|---|
| Pine and Cedar capture the same chat; another workspace has identical source numbers | Independent histories, policies and coverage; no cross-account fill or cross-workspace reads |
| Different peer kinds/chats contain message 123; deletion lacks a peer | Only attributable targets change; ambiguity is retained for reconciliation |
| Same verified Telegram user reconnects after session loss; a different user is supplied instead | First reuses the account archive with a fresh generation; second cannot inherit it |
| `abc → abc123 → deleted`, media A → B; then source references expire | Every captured revision remains; deletion marker is visible; captured A/B stay retained; missing old bytes are explicit |
| Retry a committed input, redeliver a known source transition, then observe a later return to `abc` | Retries do not invent revisions; the later transition remains; insufficient evidence is labeled uncertain |
| An old backfill snapshot arrives after a live deletion; two non-comparable source states arrive | Old snapshot cannot overwrite deletion; unresolved ordering does not masquerade as confirmed current state |
| A selected group migrates; separately try same-name unrelated chat and an explicitly deselected successor | Only verified non-conflicting accessible continuity inherits selection; original identities/history remain |
| Rename a sender, lose chat access, receive an absent history result | Historical sender metadata remains; access loss does not synthesize deletion |
| Crash before/after intake commit, between a backfill page and its cursor, and after media publication before SQL reference | Atomic durable outcomes/cursors, duplicate-safe replay, tracked orphan recovery and honest coverage |
| Old owner finishes after takeover; owner deselects while a migration or media operation is in flight | Stale transaction rejected; explicit policy preserved; no implicit resumed capture |

Alternatives rejected for the MVP are cross-account logical merging, silent disappearance of deleted rows, identity-by-name, rewriting history across migrations, hash-only revision deduplication and maximum-ID/arrival-time checkpoint rules. They obscure provenance or can corrupt independent control/history. The accepted separate views and explicit evidence cost some duplicate metadata and visible uncertainty, while keeping later combined views possible without weakening ownership.

No new performance limits, platform support, session portability or complete source-history promise is implied. Broker choice, durable job/event representation, client public-seam feasibility and browser authorization remain separate decisions. There is no production schema or Rust implementation in this artifact. Previously loaded domain/type/state principles inform the invariants; their former local files were unavailable on recheck, so this document does not claim a new skill-file review or substitute for the implementation's required type/state design review.
