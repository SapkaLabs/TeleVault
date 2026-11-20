# WTelegramClient qualification for TeleVault

The Windows 11 probe selects the WTelegramClient public session callback and raw Telegram operations as the transport for #81. TeleVault owns the durable position and account lease. The stock `UpdateManager` is unsuitable as the authority for archive progress. It advanced from PTS 10 to 12 after both archive callbacks threw. Replaying the same inbound updates produced no more callbacks. [Version 4.4.11 package](https://www.nuget.org/packages/WTelegramClient/4.4.11) · [Pinned UpdateManager](https://github.com/wiz0u/WTelegramClient/blob/3bc41d719e2d95c5432bab8cb1d8b75080cc1de6/src/UpdateManager.cs)

## Run the synthetic probe

```powershell
dotnet run --project dotnet/qualification/TelegramAdapter -c Release
```

The probe ran on Windows 11 Pro x64 build 26300 with SDK 11.0.100 and .NET 11.0.0. It uses WTelegramClient 4.4.11 (MIT), Microsoft.Data.Sqlite 11.0.0 (MIT, including the packaged SQLite native dependency) and System.Security.Cryptography.ProtectedData 11.0.0 (MIT). It creates a disposable archive and synthetic session and makes no Telegram requests.

| Scenario | Observation |
| --- | --- |
| Session persistence | The public callback received serialized WTelegramClient bytes containing a synthetic authorization key. Current-user DPAPI sealed the bytes with owner-bound entropy. A fresh process restored the session and loaded the synthetic key. A different account binding failed to decrypt. The probe used package internals solely to seed and inspect the fake session. |
| Session write failure | The callback threw on a simulated failure. The package swallowed the exception. A production callback must latch the failure separately and block activation or further capture as appropriate. |
| Commit and restart | A synthetic typed difference carried three successive observations, including a return to the original text. Process exit before commit left PTS 10 and zero observations. Exit after commit left PTS 13 and three observations. Stale generation, noncontiguous input and replay did not advance the archive. The SQLite fixture used caller-owned state and no SDK cursor. |
| Typed coverage gaps | Both common and channel too-long replies request reconciliation. A channel reply that includes messages still has incomplete coverage. |
| Account continuity | An authorization reply for the archived Telegram identity acquires a new generation. A stale attempt or a different identity is rejected. |
| Media identity | A typed lookup accepted changed file-reference bytes for the intended revision. A changed peer, edit date or document prevented reuse. |

## Integration and live verification

Use public `OnUpdates` and caller-controlled `Updates_GetDifference` and `Updates_GetChannelDifference` operations. Obtain the starting positions from the committed archive, and advance them in the same transaction as accepted observations, explicit policy decisions and required peer recovery state. In #81, exercise cancellation, packet arrival during a difference, and the browser code/2FA flow against synthetic transport fixtures. The probe uses typed Telegram replies as synthetic inputs. Actual sign-in, server difference responses and media renewal against Telegram remain part of the separately authorized #40 run. Renew from the same observed revision and return unavailable when a lookup no longer proves the original identity. [Session callback and save implementation](https://github.com/wiz0u/WTelegramClient/blob/3bc41d719e2d95c5432bab8cb1d8b75080cc1de6/src/Session.cs) · [Telegram qualification requirements](../specs/windows-mvp-telegram.md)

If the raw seam cannot preserve these invariants, evaluate another transport. TDLib would require proving that its internal authorization database and update delivery can satisfy current-user protection and independent archive progress before it could replace the raw path.
