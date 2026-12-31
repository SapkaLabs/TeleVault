# Host the worker as a service

## Why

Unattended deployments need the same archive operations and browser administration without a desktop session.

## What Changes

Implement service and Docker startup for the shared worker. Test headless login, shutdown, ownership fencing and persistent volumes without a desktop session.

## Capabilities

### New Capabilities

- `headless-host` — Service lifecycle

## Impact

Reuse the archive worker and web administration. Resolve the [server access decision](../define-remote-access/proposal.md) before deployment. Preserve independent state volumes and account ownership.

[Tasks and original criteria](tasks.md)
