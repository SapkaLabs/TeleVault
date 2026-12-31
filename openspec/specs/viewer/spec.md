# Dashboard, Viewer and search

## Purpose

Browse authorized account archives with live status, search, profile evidence and portable chat exports.

## Requirements

### Requirement: Account navigation

The dashboard SHALL show capture health and current work separately and the Viewer SHALL scope chats, folders, topics, galleries and search to the selected account.

#### Scenario: A user switches between accounts with overlapping peer identifiers

- **WHEN** a user switches between accounts with overlapping peer identifiers
- **THEN** results, message links and account provenance remain scoped to the new selection.

### Requirement: History inspection

The Viewer SHALL expose captured revisions, replies, deletion observations and media availability without overwriting earlier evidence.

#### Scenario: A user opens a revised post with a missing original

- **WHEN** a user opens a revised post with a missing original
- **THEN** the Viewer shows retained history and distinguishes unavailable media from a verified download.

### Requirement: Group profiles

The Viewer SHALL distinguish captured senders, roster observations and observed membership changes.

#### Scenario: The latest roster check is incomplete

- **WHEN** the latest roster check is incomplete
- **THEN** the Viewer reports coverage and does not infer departure solely from absence.

### Requirement: Browser recovery

The reader SHALL resume committed changes from its cursor or request a fresh snapshot.

#### Scenario: A disconnected browser reconnects after replay history expires

- **WHEN** a disconnected browser reconnects after replay history expires
- **THEN** it resynchronizes rather than silently displaying stale work or messages.

### Requirement: Chat exports

The Viewer SHALL restrict JSON and offline HTML exports to authorized chat data and the requested time interval.

#### Scenario: A permitted reader exports a date range

- **WHEN** a permitted reader exports a date range
- **THEN** the result excludes other chats and out-of-range messages.

## Supporting detail

[account-dashboard-viewer](../../../docs/specs/account-dashboard-viewer.md) · [windows-mvp-ui](../../../docs/specs/windows-mvp-ui.md) · [windows-reader](../../../docs/implementation/windows-reader.md) · [account-dashboard-viewer-tickets](../../../docs/planning/account-dashboard-viewer-tickets.md)
