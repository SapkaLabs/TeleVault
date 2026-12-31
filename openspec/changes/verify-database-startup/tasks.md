# Verify the archive before capture

## 1. Work and evidence

- [ ] 1.1 Design a pre-sign-in progress view available during verification. Decide when the desktop opens it and how a second tab sees current progress. ([#217](../../history/issues/217.md), [#219](../../history/issues/219.md))
- [ ] 1.2 Define retry, cancellation and failure reporting for an inaccessible, slow or invalid database without exposing private data. ([#220](../../history/issues/220.md))
- [ ] 1.3 Run integrity_check and foreign_key_check for each run and gate all intake on success. Test stop, restart, late completion, corruption and foreign-key failure. ([#217](../../history/issues/217.md), [#220](../../history/issues/220.md))
