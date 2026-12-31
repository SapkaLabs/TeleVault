# Deliver requested recurring archive briefs

## ADDED Requirements

### Requirement: Explicit recurring delivery

Scheduled briefs SHALL use only explicitly requested sources, cadence and private destination and recheck grants at delivery.

#### Scenario: A scheduled run is interrupted after preparation

- **WHEN** a scheduled run is interrupted after preparation
- **THEN** the next run resumes from confirmed delivery without duplicating a brief or delivering revoked evidence.
