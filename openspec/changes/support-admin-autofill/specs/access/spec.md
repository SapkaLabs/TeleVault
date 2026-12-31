# Verify administrator password saving

## ADDED Requirements

### Requirement: Administrator autofill

The administrator form SHALL support the browser password manager without persisting plaintext credentials in TeleVault.

#### Scenario: An owner accepts the save prompt and reopens the same archive at the same origin

- **WHEN** an owner accepts the save prompt and reopens the same archive at the same origin
- **THEN** the browser can fill the administrator credential and declining saving still permits ordinary sign-in.
