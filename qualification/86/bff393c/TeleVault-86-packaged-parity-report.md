# TeleVault #86 packaged Windows 11 x64 synthetic parity

The Taildrop candidate tested was commit bff393c82f305c14a7bd3d424975c0a6adaa4769. No build was performed. The task supplied the equivalence of the merged main tree and this candidate.

| Run | Result | Actual exit |
| --- | --- | ---: |
| VSTest 18.12.0 x64 | 69 expected, 69 executed, 69 passed, 0 failed, 0 skipped | 0 |
| Locked npm dependency install | 13 packages installed | 0 |
| Supplied unchanged Reader Playwright suite, Edge 158.0.4370.33 | 1 passed, 0 failed, 0 skipped | 0 |
| Offline restored-archive identity probe | All synthetic assertions passed | 0 |
| Separate synthetic Reader search check | The separate browser search check passed for both synthetic accounts. | 0 |

OPERON-BENCH, MAC 00-15-5D-E8-76-5A, Microsoft Windows 11 Pro 25H2 build 26200.9974, x64. Each execution preflight verified the active unlocked interactive session using the active input desktop, both original archives, the six DLL hashes and ProductVersions, and the persistent isolated .NET SDK. The SDK was 11.0.100 x64 via DOTNET_ROOT_X64 with .NET Core, Windows Desktop, and ASP.NET Core 11.0.0 x64. Working directories were disposable, owner-only, and on fixed NTFS.

| Preflight | UTC | Host | Build | Interactive session and input desktop |
| --- | --- | --- | --- | --- |
| vstest | 2026-11-21T22:43:25.1573388Z | OPERON-BENCH | 26200.9974 | 1 Active, Default |
| npm-ci | 2026-11-21T22:43:50.1142379Z | OPERON-BENCH | 26200.9974 | 1 Active, Default |
| browser | 2026-11-21T22:44:48.7987641Z | OPERON-BENCH | 26200.9974 | 1 Active, Default |
| identity | 2026-11-21T22:48:36.0018363Z | OPERON-BENCH | 26200.9974 | 1 Active, Default |
| search | 2026-11-21T22:46:41.7610682Z | OPERON-BENCH | 26200.9974 | 1 Active, Default |
| search-retry | 2026-11-21T22:47:19.4718263Z | OPERON-BENCH | 26200.9974 | 1 Active, Default |
| search-verified | 2026-11-21T22:48:36.0018363Z | OPERON-BENCH | 26200.9974 | 1 Active, Default |
| search-final | 2026-11-21T22:50:24.6768325Z | OPERON-BENCH | 26200.9974 | 1 Active, Default |
| search-complete | 2026-11-21T22:52:22.6682736Z | OPERON-BENCH | 26200.9974 | 1 Active, Default |

## Delivered inputs

| ZIP | SHA-256 |
| --- | --- |
| TeleVault-85-bff393c-win-x64-development.zip | 406d104c2b70696c8b1ffffc53955e1aab26c80ff742a8186146af3c2fc9439f |
| TeleVault-86-bff393c-parity-inputs.zip | 4c39fc211fbaa506d4856e34df4276ab7cae4b0ab68947db5c9225970f5839fd |

| DLL role | SHA-256 | ProductVersion |
| --- | --- | --- |
| Packaged app | ffa83c92ca6ec86a8cacb40fb6c4d66159ad63088380d6340333d519ded8655e | 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769 |
| Packaged Worker | 4db6dfa4bc0144805616ca4d5ce9658914dfe2bea9f8fe60a6406d2f36f556e9 | 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769 |
| Parity harness Worker copy | 4db6dfa4bc0144805616ca4d5ce9658914dfe2bea9f8fe60a6406d2f36f556e9 | 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769 |
| Browser fixture Worker copy | 4db6dfa4bc0144805616ca4d5ce9658914dfe2bea9f8fe60a6406d2f36f556e9 | 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769 |
| Parity harness | 689cfca8ce8231fbc1757b97d311173f08f2ba8cae0e1189ebfb8131c719641c | 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769 |
| Reader browser fixture | 7fc22c7e70e5e3b5c0f01ffce4b5dd68b3caeae2dfa2a51792f19e539b3b2ad5 | 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769 |

## Rust archive and source integrity

Verified SHA-256 for 360 delivered files. The full delivered-file snapshot was rechecked before and after VSTest, npm installation, the supplied Reader browser suite, the identity probe, and launched search attempts. The original ZIPs were independently rehashed at each preflight. The Rust fixture included a 1,862,272-byte WAL and the harness copied the WAL-backed archive into a disposable destination.

| Rust input | SHA-256 |
| --- | --- |
| Database | 89a2318c76452be80e1d743f163f3dd96623b2b05604aa06985c6b5501238362 |
| WAL | c2ad34f15fec471a2d8df8fb7c4291504a3a3f279a1d1e0f4e77910158c293d0 |
| SHM | 264147ca5e53ec6f1be11a941071a2718191a4c3ac93cebce756aba18876d9a2 |
| 52-byte original | ca1166d39be226792cfe695d8304073628e4f64feeb414a9c40a81cf44afcb0e |

## Restored-archive identity probe

Reviewed the embedded source before execution. The probe used the actual pinned Worker, WindowsArchiveProfile restore, SQLite, and a synthetic in-process account adapter. The fixture created its donor and recipient inside an unused owner-only test directory.

| Supplemental input | SHA-256 | ProductVersion |
| --- | --- | --- |
| Identity ZIP | 979d0563092a87800adeaa38ed2bde3cb69f43f598d77c84b4714f88c9e7c8d7 | |
| Identity Worker | 4db6dfa4bc0144805616ca4d5ce9658914dfe2bea9f8fe60a6406d2f36f556e9 | 1.0.0+bff393c82f305c14a7bd3d424975c0a6adaa4769 |
| Diagnostic probe DLL | 78df0d9d404b7a6b78c519142b0971cc8bc8b08bf537b7be68314de6e4064c1e | 1.0.0+dd75e1f2ee7f83f162b6f466ae4ee4df9b4d614c |
| Reviewed embedded source | a9488cd330bdd8c68315354d35bcb6496ca282bd625330ba032f8a2da471b87e | |

The diagnostic probe DLL has its own build identifier. It exercised the byte-identical candidate Worker.

The probe checked these outcomes.

- Synthetic restore fenced the prior session and preserved pause, selection, two revisions and checkpoint 2.
- Mismatched sign-in was revoked before capture and left the expected identity and sibling unchanged.
- Matching fresh sign-in restored the intended account only. Donor SHA-256 inventory unchanged.

Identity stdout SHA-256 6404b11492e0fab9bd619c859065bebf9880b01b22e385c97d8f3c90747c8729

The package and both supplements used synthetic inputs. The desktop app, Telegram services, browser handlers, reboot, and GitHub writes were outside these runs. Raw local logs and the original TRX were preserved. The transfer contains the sanitized summaries and any visually inspected synthetic crop.

