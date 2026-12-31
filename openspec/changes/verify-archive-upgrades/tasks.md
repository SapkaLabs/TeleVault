# Verify archive upgrades and recovery

## 1. Work and evidence

- [ ] 1.1 Define rollback and evidence thresholds. Run the schema 30 to 31 procedure on authorized disposable archives and compare protected rows, search, warnings, replay, verified bytes, WAL and reusable space. ([#205](../../history/issues/205.md), [#210](../../history/issues/210.md), [#241](../../history/issues/241.md))
- [ ] 1.2 Resolve how to present legacy unknown outcomes and the next action. Verify access loss, offline restoration, retry limits and a stale client after reconnect. ([#236](../../history/issues/236.md), [#239](../../history/issues/239.md))
- [ ] 1.3 Measure post-upgrade cleanup, interrupted consolidation, concurrent readers and restart recovery on disposable copies. Record actual reclaimed bytes and integrity results separately from candidate counts. ([#241](../../history/issues/241.md), [#236](../../history/issues/236.md))
