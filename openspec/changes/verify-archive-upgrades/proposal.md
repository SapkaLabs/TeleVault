# Verify archive upgrades and recovery

## Why

The retention and shared-original implementations have fixtures. Evidence from controlled upgrades and interruption tests remains outstanding.

## What Changes

Measure post-upgrade cleanup, interrupted consolidation, concurrent readers and restart recovery on disposable copies. Record actual reclaimed bytes and integrity results separately from candidate counts.

## Capabilities

No contract changes are proposed in this investigation.

## Impact

Use disposable fixtures and the [retention](../../../qualification/241/README.md) and [consolidation](../../../qualification/245/README.md) procedures. Separate logical row removal, reusable pages and physical reclamation. Preserve a verified predecessor copy.

[Tasks and original criteria](tasks.md)
