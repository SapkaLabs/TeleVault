# Original media and recovery

## Purpose

Make retained files verifiable and recoverable while keeping authorization tied to the requested attachment.

## Requirements

### Requirement: Verified publication

Acquisition SHALL persist verified progress and expose only complete verified originals. Storage pressure SHALL pause affected work.

#### Scenario: A download is interrupted after staging a chunk

- **WHEN** a download is interrupted after staging a chunk
- **THEN** the reader cannot open partial bytes as a complete original and recovery resumes from verified progress.

### Requirement: Access recovery

Acquisition SHALL distinguish loss of chat access, transient failures and a permanently unavailable revision.

#### Scenario: Read access returns after an offline rejoin

- **WHEN** read access returns after an offline rejoin
- **THEN** eligible waiting items for that account and chat resume once, while terminal outcomes and paused selections remain unchanged.

### Requirement: Shared originals

The archive SHALL share verified identical original bytes only within one workspace and account and retain independent attachment references.

#### Scenario: Two chats refer to identical bytes and one grant is revoked

- **WHEN** two chats refer to identical bytes and one grant is revoked
- **THEN** the authorized attachment remains readable and the revoked reference cannot be used.

### Requirement: Consolidation

Consolidation SHALL verify a survivor before durable reassignment and protect active readers and retained references during cleanup.

#### Scenario: The process stops after reassignment but before reclaiming a redundant file

- **WHEN** the process stops after reassignment but before reclaiming a redundant file
- **THEN** a retry rechecks safety and preserves retained originals and derivatives.

## Supporting detail

[windows-media](../../../docs/implementation/windows-media.md) · [windows-mvp-storage](../../../docs/specs/windows-mvp-storage.md) · [README](../../../qualification/245/README.md)
