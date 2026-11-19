# W2 · Named chat discovery and live policy

Open **Discover chats**, choose a connected Telegram account and select **Find chats**. TeleVault reads a bounded page of dialogs from that account. **Load more from Telegram** continues discovery, and **Find by name** filters the saved catalog. Account and peer kind distinguish identical chat names. Discovery leaves new chats unselected.

Select a chat to schedule live capture and accessible-history backfill for all accessible text and media. The desired revision advances when the change commits. The backend reports the applied revision after reconciling stored capture eligibility. When another tab saved a newer change, TeleVault keeps the original choice as a draft and requires a deliberate reapply or discard.

Stopping capture fences outstanding source work for the chat and preserves its archive, verified work progress and Telegram authorization. Reselecting preserves the logical backfill, reopens live interest and adds reconciliation for the gap. Account pause still takes precedence. The capture and media tickets attach the Telegram intake and file workers to these durable intents.

## Windows verification

Run the [Windows build and test commands](windows-w1.md). The Rust fixture uses overlapping synthetic peer identifiers and chat names in separate accounts. It verifies empty-archive discovery, stable identity after a rename, revision conflicts, rejected stale discovery, a fenced backfill completion after deselection, and reselecting with verified progress intact. The Edge fixture goes through the normal account UI, finds same-name chats in two accounts, loads another Telegram page through the synthetic adapter, filters by name, and forces a real optimistic write conflict between authorized tabs. It then reapplies its draft and checks saved and applied revisions through deselection and reselection.

The fixture exercises the production Windows archive and HTTP policy paths with synthetic Telegram responses. Live dialog discovery, capture and recovery are part of [live Telegram qualification](https://github.com/SapkaLabs/TeleVault/issues/40).

[Accepted selection and policy specification](https://github.com/SapkaLabs/TeleVault/blob/e4c931d7abcdaf73960515685f39c2c93204bd6b/docs/specs/windows-mvp-policy.md)
