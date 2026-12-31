# Local archive MCP

## Purpose

Let authenticated local clients read named archive sources and cite exact observations through a single loopback connection.

## Requirements

### Requirement: Local connection

The MCP endpoint SHALL require a valid user token over loopback HTTP and check current authorization on each protected read.

#### Scenario: The owner replaces or revokes a token

- **WHEN** the owner replaces or revokes a token
- **THEN** requests with the previous token no longer return protected data.

### Requirement: Named sources

Default SHALL start disabled and include every currently authorized listed chat when enabled. Custom sources SHALL allow overlapping explicit selections.

#### Scenario: A chat is removed from one of two sources

- **WHEN** a chat is removed from one of two sources
- **THEN** old cursors and references cannot read it through the removed grant while the other authorized source still works.

### Requirement: Post evidence

MCP SHALL provide scoped search, history, Viewer citations, exact post revisions, links and associated media availability.

#### Scenario: A client requests an attachment by reference

- **WHEN** a client requests an attachment by reference
- **THEN** the server rechecks token, source and revision before returning verified bytes or reporting unavailability.

### Requirement: On-demand briefs

Briefs SHALL use only requested sources and attribute claims to source evidence, including corrections and known gaps.

#### Scenario: One of two named sources is unavailable

- **WHEN** one of two named sources is unavailable
- **THEN** the answer identifies the gap without silently querying a third source or creating a schedule.

### Requirement: Topic checkpoints

Tracking SHALL require explicit selection and store separate delivered positions per topic and source.

#### Scenario: A prepared comparison is interrupted before delivery confirmation

- **WHEN** a prepared comparison is interrupted before delivery confirmation
- **THEN** the previous delivered position remains active and the next read rechecks grants before recalling claims.

## Supporting detail

[archive-assistant](../../../docs/implementation/archive-assistant.md) · [archive-topics](../../../docs/implementation/archive-topics.md) · [265](../../history/issues/265.md)
