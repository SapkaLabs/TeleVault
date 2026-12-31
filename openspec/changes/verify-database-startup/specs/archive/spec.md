# Verify the archive before capture

## ADDED Requirements

### Requirement: Startup admission

Each service run SHALL check SQLite integrity and foreign keys before admitting archive or Telegram work.

#### Scenario: Verification fails, is cancelled or returns foreign-key violations

- **WHEN** verification fails, is cancelled or returns foreign-key violations
- **THEN** ordinary work stays blocked and a late success cannot release a later run.
