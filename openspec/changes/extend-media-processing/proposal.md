# Define capture rules and media processing

## Why

Synthetic outputs demonstrate the worker boundary. Production transcoding and external transcription still require policy and provider choices.

## What Changes

Verify playable derivatives, actual savings, failed conversions and out-of-order callbacks on synthetic files before enabling provider processing.

## Capabilities

### Modified Capabilities

- `media` — Policy-driven processing

## Impact

Affects capture policy, durable jobs, derived files and provider callbacks. Resolve [provider egress](../define-remote-access/proposal.md) before sending any media externally. Keep synthetic output tests separate from production provider support.

[Tasks and original criteria](tasks.md)
