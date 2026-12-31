# Support independently deployed archive storage

## Purpose

Larger deployments need transactional metadata and searchable history with a separately operated durable media store.

## ADDED Requirements

### Requirement: Independent providers

The worker SHALL support PostgreSQL metadata and a separately configured media provider while preserving scoped references and verified publication.

#### Scenario: A transfer stops after upload but before metadata commit

- **WHEN** a transfer stops after upload but before metadata commit
- **THEN** recovery verifies or reclaims the object without exposing partial media or losing the retained copy.
