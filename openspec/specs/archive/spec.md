# Archive history and retention

## Purpose

Keep observed evidence and restart positions consistent while bounding redundant maintenance records.

## Requirements

### Requirement: Observation identity

The archive SHALL scope messages by workspace, account and peer and preserve distinct observed edits, media revisions and deletions.

#### Scenario: An edit is replayed twice and a deletion is observed

- **WHEN** an edit is replayed twice and a deletion is observed
- **THEN** the original and one edit remain readable with the deletion observation.

### Requirement: Atomic capture

The SQLite writer SHALL check authority and commit admitted observations, required work, events and restart position atomically.

#### Scenario: A capture transaction is interrupted before commit

- **WHEN** a capture transaction is interrupted before commit
- **THEN** restart cannot skip the uncommitted batch and retry does not duplicate logical history.

### Requirement: Durable work ownership

The worker SHALL verify the current attempt and control generation when publishing a result. A repeated successful completion SHALL return the recorded outcome without a second logical effect.

#### Scenario: A worker returns after losing ownership

- **WHEN** an expired attempt finishes after another attempt has taken over
- **THEN** the obsolete attempt cannot advance the checkpoint, attach an original or emit a completion event.

### Requirement: Bounded reconciliation

The worker SHALL limit routine reconciliation and preserve deeper recovery for interrupted history.

#### Scenario: A routine scan encounters unchanged observations

- **WHEN** a routine scan encounters unchanged observations
- **THEN** it avoids repeated per-message receipts and retains evidence needed for recovery.

### Requirement: Retention

Maintenance SHALL bound recent coverage records per account and globally without erasing unresolved uncertainty, referenced evidence or active work.

#### Scenario: Cleanup removes old coverage rows and expired completed jobs

- **WHEN** cleanup removes old coverage rows and expired completed jobs
- **THEN** the reader retains message history, original availability and outstanding gap warnings.

## Supporting detail

[windows-mvp-archive](../../../docs/specs/windows-mvp-archive.md) · [data-model](../../../docs/specs/data-model.md) · [windows-mvp-storage](../../../docs/specs/windows-mvp-storage.md) · [windows-mvp-jobs-events](../../../docs/specs/windows-mvp-jobs-events.md) · [dotnet11-archive-storage](../../../docs/implementation/dotnet11-archive-storage.md)
