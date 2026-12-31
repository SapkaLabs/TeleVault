# Verify the archive before capture

## Why

A successful open alone cannot establish database integrity. The owner selected full verification on every service start.

## What Changes

Run integrity_check and foreign_key_check for each run and gate all intake on success. Test stop, restart, late completion, corruption and foreign-key failure.

## Capabilities

### Modified Capabilities

- `archive` — Startup admission

## Impact

The SQLite provider owns verification. Keep status available before archive-backed sign-in. The [integrity decision](../../history/issues/218.md) specifies a full check at each start. Browser behavior and retry policy remain open.

[Tasks and original criteria](tasks.md)
