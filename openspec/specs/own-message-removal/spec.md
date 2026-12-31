# Own-message removal

## Purpose

Allow a local administrator to remove confirmed Telegram messages without losing captured archive history.

## Requirements

### Requirement: Discovery

Discovery SHALL bind one account and peer to a fixed UTC window and exclude ambiguous authorship.

#### Scenario: The administrator requests All or Now

- **WHEN** the administrator requests All or Now
- **THEN** the server fixes the cutoff at discovery and excludes later sends, other peers and ambiguous senders.

### Requirement: Informed confirmation

The Viewer SHALL report matching counts, incomplete coverage and backup totals before removal. Discovery alone SHALL never delete.

#### Scenario: The administrator declines after seeing missing backups

- **WHEN** the administrator declines after seeing missing backups
- **THEN** no source removal is submitted and the prior capture state is restored.

### Requirement: Scoped execution

The worker SHALL restrict removal to confirmed IDs, recheck authority and membership, and preserve retained archive history.

#### Scenario: A batch has an uncertain result after restart

- **WHEN** a batch has an uncertain result after restart
- **THEN** only submitted IDs are reconciled and retained messages, revisions and media remain available.

## Supporting detail

[own-message-removal-preview](../../../docs/implementation/own-message-removal-preview.md) · [192](../../history/issues/192.md)
