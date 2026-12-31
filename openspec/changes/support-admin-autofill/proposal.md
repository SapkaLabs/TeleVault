# Verify administrator password saving

## Why

The local address is now stable. Browser recognition after a full restart still needs an acceptance check.

## What Changes

Correct any form issues and verify save, decline and autofill across relaunch while preserving loopback access and hash-only storage.

## Capabilities

### Modified Capabilities

- `access` — Administrator autofill

## Impact

Affects the browser administrator form and stable worker origin. Keep Telegram provisioning separate. Test a clean browser profile and an existing profile.

[Tasks and original criteria](tasks.md)
