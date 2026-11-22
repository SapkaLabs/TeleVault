# TeleVault #86 packaged Reader browser summary

Installed Microsoft Edge Stable 158.0.4370.33. Playwright 1.65.1 launched the installed Edge executable headlessly with an isolated temporary user-data directory and background networking disabled. The Reader fixture source was inspected from the pinned binary, including replacement of TelegramAccounts with SyntheticSource, a disposable profile and the packaged Reader assets. The Worker listener binds IPv4 and IPv6 loopback using a generated .localhost origin.

Node 24.12.0 and npm 11.6.2. The exact install command was npm --prefix browser ci --no-audit and its exit was 0. The exact test command was npm --prefix browser run test:browser:dotnet and its exit was 0. The packaged lockfile and reader.test.cjs stayed byte-identical.

Browser lockfile SHA-256 dfaa64549bae00bdf88300b9148b7168b288348f7dc9bd9cf138a6bfdcf6b08a

Supplied browser suite SHA-256 9a16e39380462617bb7a29c277c3e4062e459c9dde76877bed6ccfc9c396556e

One test passed with zero failures or skips. Test name is ASP.NET reader supports protected setup, independent challenges, capture, media and browser reopen. The fixture resolved its shutdown with exit 0.

| Synthetic assertion | Observed outcome |
| --- | --- |
| Fresh setup and protected launch | Launch fragment was cleared, anonymous archive access returned 401, synthetic application registration saved, and two fixture accounts were created. |
| Independent challenges | Fixture A rejected an invalid code, reported code expiry, resent by SMS, requested a two-factor password, retained the challenge in a newly authorized tab, rejected a wrong password, then connected. Fixture B connected independently while A was in its password challenge. |
| Identity mismatch | The restored-archive offline probe observed account identity rejection and revocation before capture. The supplied browser fixture returned a fixed authorized identity per account. |
| Capture and tenant isolation | Discovered same-name chats and an additional discovery page, applied selections independently, and each conversation contained only that account's Pebble message. Fixture A also showed the historical synthetic message. |
| Original preview and download | Decoded Synthetic.png at natural width 1. Saved filename was Synthetic.png. Download SHA-256 a3ddde277d24c767cf92bc0c94b6af6a36652e760d3096aea896f111b356aafa. |
| Reader restart | Lock tab displayed the locked prompt, restarting the fixture produced a new origin, and both fixture accounts still showed connected after opening a new authorized tab. |
| Search contract | The packaged Worker test ReaderWireContractKeepsOverlappingAccountHistorySearchAndOriginalsScoped passed. The supplied browser test did not submit a search. |

## Separate synthetic Reader search check

The separate browser search check passed for both synthetic accounts.

The separate check reused the packaged Reader assets and fixture and installed stable Edge with a fresh profile. It limited page requests to the fixture origin. The check searched Pebble in each account, asserted one own-account result and zero sibling-account results. Actual exit 0.

- PASS: Fixture A search found only its Pebble result.
- PASS: Fixture B search found only its Pebble result.

Early supplemental runs stopped on the wrapper's hostname or locator checks. The packaged test and fixture remained unchanged. One preflight detected a session-name change. The next preflight verified the current active interactive session and unlocked desktop.

