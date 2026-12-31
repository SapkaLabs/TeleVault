# Telegram accounts and capture

## Purpose

Archive chosen chats with independent authorization, capture and recovery for each connected account.

## Requirements

### Requirement: Provisioning

The browser SHALL support Telegram registration, login challenges and chat discovery by name. Windows SHALL protect saved sessions with DPAPI.

#### Scenario: An authorized account is added before selection

- **WHEN** an authorized account is added before selection
- **THEN** discovery is available and no chat is automatically admitted to capture.

### Requirement: Selection and backfill

Capture SHALL use scoped peer identity and prioritize live updates while backfilling accessible text and media from selected chats. Only a verified migration successor in the same account may inherit selection without an explicit choice, subject to its own policy.

#### Scenario: Two chats have the same name

- **WHEN** the owner selects one chat and that chat is later renamed
- **THEN** live intake and backfill continue for the same peer and the other chat remains unselected.

### Requirement: Live policy changes

The worker SHALL apply saved selection revisions without reauthorization, reject stale edits and respect account pause or disconnect regardless of chat selection.

#### Scenario: A chat is deselected during download

- **WHEN** deselection takes effect while a transfer is in flight
- **THEN** new capture and publication stop for the chat, retained data remain readable and reselecting can resume eligible work.

#### Scenario: Two browser tabs edit the same policy

- **WHEN** one tab submits a revision superseded by the other tab
- **THEN** the stale edit reports a conflict without overwriting the newer selection.

### Requirement: Account independence

The worker SHALL keep sessions, selected chats, pause state, waits and checkpoints scoped to the connected account.

#### Scenario: One account loses authorization while another is healthy

- **WHEN** one account loses authorization while another is healthy
- **THEN** the affected account requests sign-in and the other can keep capturing.

### Requirement: Capture recovery

The worker SHALL fence retired clients, back off repeated failures and respect provider waits across restarts.

#### Scenario: A client repeatedly disconnects with valid authorization

- **WHEN** a client repeatedly disconnects with valid authorization
- **THEN** recovery uses the saved session, reports the next retry and preserves checkpoint and pause state.

### Requirement: Contact and change

The dashboard SHALL distinguish successful contact, committed changes and unresolved coverage gaps.

#### Scenario: A recovered client receives an empty poll

- **WHEN** a recovered client receives an empty poll
- **THEN** last contact advances without inventing a message or clearing historical uncertainty.

## Supporting detail

[windows-mvp-telegram](../../../docs/specs/windows-mvp-telegram.md) · [windows-mvp-policy](../../../docs/specs/windows-mvp-policy.md) · [windows-telegram-login](../../../docs/implementation/windows-telegram-login.md) · [windows-capture](../../../docs/implementation/windows-capture.md)
