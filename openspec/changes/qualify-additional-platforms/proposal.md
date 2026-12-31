# Qualify additional desktops and long-running diagnostics

## Why

Windows is the first desktop target. Other platforms and production-duration logging require their own evidence.

## What Changes

Exercise production-duration retention, size limits and actual UTC rollover with sanitized diagnostic evidence.

## Capabilities

No contract changes are proposed in this investigation.

## Impact

Keep these checks separate from the [Windows release](../qualify-windows-release/proposal.md). Record platform-specific failures against the exact package and environment tested.

[Tasks and original criteria](tasks.md)
