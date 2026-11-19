# W2 · Protected Telegram login

Open **Telegram accounts** after launching TeleVault. Enter the application API ID and hash supplied by Telegram, then add a label for each account and request a code using its international phone number. The browser shows the delivery method and when Telegram allows a resend. Enter the Telegram two-factor password if requested. Reopen TeleVault after closing a tab to continue the same attempt.

Use **Pause capture** to retain authorization while suspending source work. Use **Disconnect** to stop source work and revoke TeleVault’s session. The archive remains readable. A failed or unconfirmed revocation stays visible and can be retried. Telegram application registration can be replaced after dependent attempts and sessions have been resolved. The following W2 tickets use these controls for chat discovery and live capture.

## Persistence and access

- SQLite stores the account identity and control state with the workspace. Schema version 2 adds authorization records and preserves version 1 archive rows.
- The Windows current-user DPAPI store keeps Telegram application credentials, transient login challenge metadata needed for cancellation or recovery, and the actual Grammers data-center authorization keys outside the archive. It binds records to the expected archive and workspace and, for a session, to its account, generation, registration and attempt.
- A normal restart verifies the remote account identity before marking a recovered account connected. Missing protected data returns the account to fresh login. A cancelled attempt loses the right to publish authorization immediately. The backend keeps unconfirmed remote outcomes pending instead of treating them as successful logout.
- The login adapter uses the pinned Grammers session and typed Telegram requests. The code screen supports codes delivered through Telegram, numeric SMS, or a voice call. Out-of-scope challenges show an explicit status. The browser does not retain registration secrets, login codes or passwords in application storage.

## Evidence

Run the [Windows build and test commands](windows-w1.md) from the repository root. On Windows 11 Pro x64 build 26300, NTFS, Rust 1.100.0 and Edge 157.0.4341.60, the Windows fixtures cover:

- One application registration, independent accounts, invalid and expired code, resend, two-factor challenge, wrong password and an unsupported delivery path. A relaunched browser resumed the existing challenge while the other account stayed connected.
- Pause and restart, a late successful response after cancellation, a failed revocation followed by an explicit retry, and fresh login with the protected store absent. The other account stayed connected during revocation.
- Actual DPAPI round trip, missing-scope and stale-generation rejection, ciphertext tamper rejection, and verification that files contained no synthetic plaintext registration or data-center key. A schema migration test preserved a W1 message.
- An offline typed SRP request with a public fixture group and rejection of an out-of-range server public value. The checkout’s Grammers crates are pinned in the lockfile. [Third-party notices](../../THIRD_PARTY_NOTICES.md)

Browse flows in the fixture use synthetic transport responses and the production Windows, archive, access and account interfaces. [Live Telegram qualification](https://github.com/SapkaLabs/TeleVault/issues/40) owns actual Telegram authorization, identity, discovery, revocation and media interoperability. [Fresh Windows profile recovery](https://github.com/SapkaLabs/TeleVault/issues/39) verifies an independent Windows protection context on the shipment candidate.

[Telegram authorization specification](https://github.com/SapkaLabs/TeleVault/blob/e4c931d7abcdaf73960515685f39c2c93204bd6b/docs/specs/windows-mvp-telegram.md)
