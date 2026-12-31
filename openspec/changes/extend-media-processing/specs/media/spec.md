# Define capture rules and media processing

## ADDED Requirements

### Requirement: Policy-driven processing

Configured transformations SHALL preserve the original on failure and accept only verified outputs for the authorized revision.

#### Scenario: A conversion fails or a duplicate callback arrives for a superseded job

- **WHEN** a conversion fails or a duplicate callback arrives for a superseded job
- **THEN** the original remains available and no stale result can replace a newer revision.
