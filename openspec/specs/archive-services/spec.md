# Download reporting and archive queries

## Purpose

Keep dashboard and Viewer reads independent of Telegram execution and durable download ownership.

## Requirements

### Requirement: Download status

The Download service SHALL combine durable work with reports from the current agent generation.

#### Scenario: A retired agent submits progress after restart

- **WHEN** a retired agent submits progress after restart
- **THEN** the report cannot overwrite the current attempt or its status.

### Requirement: Isolated reads

Archive queries SHALL use bounded, cancellable read snapshots and recheck access before delivery.

#### Scenario: A grant is removed during a search

- **WHEN** a grant is removed during a search
- **THEN** delivery withholds newly unauthorized results without taking over capture execution.

### Requirement: Worker outputs

Derived outputs SHALL remain associated with their original revision and access scope.

#### Scenario: A transcript or verified compressed copy is published

- **WHEN** a transcript or verified compressed copy is published
- **THEN** the original keeps its availability state and unauthorized readers cannot retrieve the output.

## Supporting detail

[windows-viewer-services](../../../docs/implementation/windows-viewer-services.md) · [module-interfaces](../../../docs/specs/module-interfaces.md) · [221](../../history/issues/221.md)
