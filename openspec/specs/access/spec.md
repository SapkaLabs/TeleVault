# Administrator and reader access

## Purpose

Resolve each action to the current user, workspace and effective account or chat grant.

## Requirements

### Requirement: Local bootstrap

TeleVault SHALL require administrator setup before Telegram configuration and store a password hash with replaceable recovery codes.

#### Scenario: An owner replaces recovery codes

- **WHEN** an owner replaces recovery codes
- **THEN** the previous set no longer grants recovery and the new set is shown once.

### Requirement: Local browser boundary

The Viewer and MCP SHALL use the same configured loopback address. The worker SHALL validate the requested host and any supplied origin before permitting protected operations.

#### Scenario: Another process owns the configured port

- **WHEN** the worker cannot bind the selected local address
- **THEN** startup reports the conflict without exposing the archive on a different network interface.

### Requirement: Named readers

TeleVault SHALL enforce current grants on every protected read, including links and downloads.

#### Scenario: A named reader follows a saved link after the chat grant is withdrawn

- **WHEN** a named reader follows a saved link after the chat grant is withdrawn
- **THEN** the server withholds both the message and its files.

### Requirement: Restricted media

A reader without download permission SHALL be limited to authorized text, metadata, thumbnails and transcripts.

#### Scenario: The reader asks for playback, an export, an original or a native file action

- **WHEN** the reader asks for playback, an export, an original or a native file action
- **THEN** the server denies the action even if another user can read the same file.

## Supporting detail

[local-access](../../../docs/specs/local-access.md) · [windows-mvp-threat-model](../../../docs/specs/windows-mvp-threat-model.md) · [0010-application-users-and-client-grants](../../../docs/adr/0010-application-users-and-client-grants.md) · [185](../../history/issues/185.md)
