# W2 · Durable work and browser replay

Open **Archive work** from the Windows reader to see queued, running, waiting and completed work. **Retry** starts a fresh retry episode for the same eligible job. An account pause or a condition such as missing authorization still blocks source reads.

## Behavior

- SQLite records one logical job for each scoped operation and target. The writer can commit required work with archive intake, its checkpoint and its browser notification. Publication checks the current process, account generation, policy revision and unexpired attempt. The same successful attempt returns its recorded result without a second event.
- Unexpected failure or interruption spends one attempt. Four increasing delays precede the fifth failure, which leaves the job needing attention. Verified progress starts a new retry episode. Known conditions and deliberate pauses preserve the unexpected-failure budget.
- The scheduler supports two active work quanta, one per account and one backfill quantum globally. Claims last 30 seconds and are renewed every 10 seconds. A one-second scan reconciles eligible work after a lost wake-up. Account state from the protected login module fences source jobs immediately when authorization or controls change.
- Snapshot and replay cursors carry the archive, stream epoch, workspace and committed high-water mark. A healthy process restart preserves the epoch. A pruned or rotated stream causes the browser to refresh its authorized snapshot and retain the open conversation where it remains available.
- At most 10,000 notifications or 24 hours of notifications are retained per workspace. Fixed fields keep logged payloads below 16 MiB. The event feed yields one frame at a time with bounded wake hints. Eight streams are allowed per backend, four per tab grant, and a pending transport write times out after 15 seconds without progress.

## Evidence

Run the [Windows build and test commands](windows-w1.md). Windows tests cover admission rollback, duplicate and stale completion, scoped Retry, durable backoff across reopening, known waits and pauses, claim capacity, notification pruning, epoch rotation, migration and a stalled write. The Windows Edge fixture terminates the backend while a fixture job is running. It reauthorizes, replays from the original cursor, verifies that the job is scheduled for retry, rotates the epoch, and observes an automatic resnapshot with the earlier message intact. The fixture also exercises foreign, future and malformed cursors, the per-grant stream limit, and revocation of open streams.

The W2 capture and media tickets connect the scheduler to Telegram history and retained-original workers. The [Windows access gate](https://github.com/SapkaLabs/TeleVault/issues/37) measures blocked TCP writes and the supported browser and profile configuration on the shipment candidate. The [storage qualification](https://github.com/SapkaLabs/TeleVault/issues/39) exercises actual reservations, removable storage, and interrupted publication.

[Accepted durable work and notification contract](https://github.com/SapkaLabs/TeleVault/blob/e4c931d7abcdaf73960515685f39c2c93204bd6b/docs/specs/windows-mvp-jobs-events.md)
