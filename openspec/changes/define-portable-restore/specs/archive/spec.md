# Define portable archive restoration

## ADDED Requirements

### Requirement: Recoverable archive copies

A portable restore SHALL verify metadata, referenced files and access scope before switching the active archive.

#### Scenario: A required file is damaged or a protected key is unavailable

- **WHEN** a required file is damaged or a protected key is unavailable
- **THEN** verification identifies incomplete recovery and leaves the active archive unchanged.
