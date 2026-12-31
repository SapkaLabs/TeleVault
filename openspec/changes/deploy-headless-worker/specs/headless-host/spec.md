# Host the worker as a service

## Purpose

Unattended deployments need the same archive operations and browser administration without a desktop session.

## ADDED Requirements

### Requirement: Service lifecycle

The service SHALL run without a display and preserve independently configured state across container replacement.

#### Scenario: A worker loses account ownership during restart

- **WHEN** a worker loses account ownership during restart
- **THEN** only the new generation may commit and the browser can resume administration.
