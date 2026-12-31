# Support independently deployed archive storage

## Why

Larger deployments need transactional metadata and searchable history with a separately operated durable media store.

## What Changes

Implement PostgreSQL migrations, transactions, search and remote media publication. Verify provider parity, interrupted copy and checksum-based cutover before removing old bytes.

## Capabilities

### New Capabilities

- `remote-storage` — Independent providers

## Impact

The provider must satisfy the [archive](../../specs/archive/spec.md) and [media](../../specs/media/spec.md) guarantees. Coordinate [key custody](../define-remote-access/proposal.md) and [restore checks](../define-portable-restore/proposal.md) before enabling remote writes.

[Tasks and original criteria](tasks.md)
