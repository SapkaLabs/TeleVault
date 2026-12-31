# Windows desktop and diagnostics

## Purpose

Operate a local archive from a .NET 11 Avalonia window and retain useful diagnostics across service restarts.

## Requirements

### Requirement: Worker lifetime

The desktop SHALL run one writer for the selected data directory and dispose the worker on stop.

#### Scenario: The operator stops and starts the service

- **WHEN** the operator stops and starts the service
- **THEN** the old listener and worker release their resources and a fresh run opens the selected archive.

### Requirement: Offline relocation

The desktop SHALL keep configuration, archive data, media, protected sessions and logs under the selected data directory.

#### Scenario: The owner exits, moves the complete directory and starts with --data-dir under the same Windows identity

- **WHEN** the owner exits, moves the complete directory and starts with --data-dir under the same Windows identity
- **THEN** the desktop opens the moved archive without creating a replacement in the default location.

### Requirement: Diagnostic privacy

The application SHALL correlate rotating logs with the launch and version and allow severity changes without writing credentials or message content.

#### Scenario: The operator selects trace logging during sign-in

- **WHEN** the operator selects trace logging during sign-in
- **THEN** diagnostics identify the run and phase without exposing a login code or Telegram session.

## Supporting detail

[desktop-lifecycle](../../../docs/specs/desktop-lifecycle.md) · [windows-diagnostic-logging](../../../docs/specs/windows-diagnostic-logging.md) · [dotnet11-development-build](../../../docs/implementation/dotnet11-development-build.md) · [windows-owner-runbook](../../../docs/implementation/windows-owner-runbook.md)
