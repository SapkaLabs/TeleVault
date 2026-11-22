# TeleVault #80: native Windows qualification

**Status: both checks pending.** No candidate failure was observed; the disposable VHD was never mounted on this attempt.

## Bench and consent

- November 21, 2026 (UTC+02:00), OPERON-BENCH, Windows 11 Pro build `26200.9711`.
- The ordinary runner was not elevated. WTS session `1` was `WTSActive`, with unlocked `WinSta0 Default` confirmed before requesting consent and after it ended.
- One standard Windows PowerShell `RunAs` request was issued at `00:25:05`. Windows' consent process was observed in session `1`. At `00:27:08` `Start-Process` reported: `This command cannot be run due to the error: The operation was canceled by the user.` The PowerShell error was `InvalidOperationException,Microsoft.PowerShell.Commands.StartProcessCommand` (`0x80131509`, launcher exit `1`; no underlying native code was exposed). This does not distinguish manual dismissal from cancellation by timeout. No helper-start acknowledgement appeared, and no second request was made.
- The staged original VHD and fresh working copy were independently checked after cancellation: both `Attached=False`, both `16,783,872` bytes, both matching the pristine SHA-256 below. No non-test disks or system settings were modified. No TeleVault process was running afterward.

## Candidate identity

Source: `7de4f3f3d516f05adb61125a8d882bc62fd5cde3`. The app and test assembly both reported ProductVersion `1.0.0+7de4f3f3d516f05adb61125a8d882bc62fd5cde3`. Isolated .NET SDK `11.0.100` (`x64`) resolved locally. The bundled Rust reference was extracted with `media/staging` preserved.

| Verified artifact | SHA-256 |
| --- | --- |
| Qualification ZIP | `ad210bca0cbabcf05d4f52f075870a469b7158340b263c11c672ab3540ed5e6f` |
| App ZIP | `85653a8f6ddc97c17f63c807d6e4ad185fbc3c8eb0699b606b2d57e77584feef` |
| `TeleVault.dll` | `10544fe8d41f76ae133acee4e871e2bac26884b50746f43ec7fdf5c7085b18c3` |
| App and harness `TeleVault.Worker.dll` | `b799356013d0d05f6637d49e04debb20a264a9ed8fb3cd59acf775b81a0bee5e` |
| `TeleVault.Worker.Tests.dll` | `58f83852e0add538c9db41df5669c4aa05760e81496bbec6ebbdff99d1e61d1f` |
| Pristine VHD and untouched working copy | `da70bb467b5178e8f3b19b786cf545ee257b8e38e882e3ef0afda83a52dc74fc` |

## Outstanding checks

- **Native disk-full: not run.** Without the attached and verified NTFS workspace, the targeted VSTest and optional 30-case suite were not launched. No native NTFS HRESULT, free-byte measurement, staging/publication/retry observations, or test result were obtained. The earlier 29-pass/1-skip run is separate evidence.
- **Offline restore, native detach, and reattachment: not run.** Neither CLI restore nor the app was launched. No source SQLite/WAL or recovered-original assertion was exercised; no detached/refusal or recovered UI capture was made. There are no PNGs to inspect or send.
- A new attempt requires separately coordinated consent. The ordinary runner's local preparation also needs its PowerShell syntax check to pass before that attempt; its first inline draft did not execute. Windows' existing execution policy was left unchanged.
