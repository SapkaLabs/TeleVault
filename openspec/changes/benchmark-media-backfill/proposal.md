# Measure verified media backfill

## Why

The scheduler already refills slots during recovery. Choose further changes using time to verified availability and live capture latency.

## What Changes

Compare slot wake-up with bounded bursts under equal limits. Check fairness, pause, checkpoints and restart before recommending a change.

## Capabilities

No contract changes are proposed in this investigation.

## Impact

Use the same synthetic workload and machine for both runs. Preserve provider waits, global limits and per-account admission. Any scheduler change needs a separate measured proposal.

[Tasks and original criteria](tasks.md)
