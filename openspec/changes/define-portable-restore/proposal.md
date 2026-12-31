# Define portable archive restoration

## Why

Chat exports and offline directory moves do not establish a portable backup and restore guarantee.

## What Changes

Exercise interrupted copy, corruption and isolated restoration of representative messages and media with separately protected keys.

## Capabilities

### Modified Capabilities

- `archive` — Recoverable archive copies

## Impact

The current offline data-directory move remains supported. Decide how protected keys and identity-bound sessions move before promising cross-machine restore.

[Tasks and original criteria](tasks.md)
