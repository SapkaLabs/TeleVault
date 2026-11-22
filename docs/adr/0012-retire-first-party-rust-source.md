# Remove first-party Rust source after persistence replacement

Accepted on 2026-11-22. Remove the first-party Rust source tree in a later overhaul part. The implementation sequence places removal in Part 3 after all .NET build and test inputs have been freed from the Rust tree and the new SQLite archive passes its contracts. Retain the historical revisions in Git for evidence and comparisons. The original [Windows Rust revision](https://github.com/SapkaLabs/TeleVault/tree/f108a002af943f5d6628ce8cdd85c2483a0ba91b) and [.NET MVP baseline](https://github.com/SapkaLabs/TeleVault/tree/4d52b754072e29ccdaa759b868950f50eee047cf) remain reproducible references.

The first-party tree decision is separate from the attributed third-party snapshot and the owner's external Telegram-Archive installation. The [baseline licensing policy](../specs/baseline.md#licensing-and-reuse-decision-2026-11-12) continues to protect the snapshot.
