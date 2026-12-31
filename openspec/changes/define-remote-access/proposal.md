# Define remote access and key custody

## Why

Local named readers and loopback MCP exist. Server identity, share links, external processing and key recovery need separate decisions.

## What Changes

Define server key custody, recovery and provider egress controls. Record an isolation and recovery test matrix before remote rollout.

## Capabilities

No contract changes are proposed in this investigation.

## Impact

The [current access rules](../../specs/access/spec.md) apply locally. Identify a server trust boundary before extending sharing, storage or external processing. Do not relax local reader restrictions.

[Tasks and original criteria](tasks.md)
