# Use Avalonia for the desktop control window

TeleVault uses Avalonia Desktop and Fluent theme 12.1.6. The desktop owns worker lifecycle, archive folder Settings, local tab approval and the tray. Reader and Telegram configuration remain in the browser. The project targets .NET 11.0. The Windows publish supplies the x64 apphost and native rendering dependencies. [Desktop toolkit requirement](0006-cross-platform-desktop-host.md) · [Development build](../implementation/dotnet11-development-build.md)

The throwaway prototype ran on OPERON-BENCH, Windows 11 Pro 25H2 x64 build 26200.9974, using the Part 3 merge `d52da95800091056788e4ba308d925ec41a33d29` and SDK 11.0.100. The prototype inputs had SHA-256 `caf4b579d0d088d23222dd93942a241793e238a5fc615a88e61c9298a0832db6`.

| Prototype check | Windows 11 x64 |
| --- | --- |
| One main window, Maximize disabled | Pass. One visible native window lacked the Maximize style. |
| Close hides the window | Pass. The same owner process stayed alive. |
| Minimize hides the window | Pass. The same owner process stayed alive. |
| Tray activation | Pass. Clicking the icon restored the same window from the tray and its overflow. |
| Owned confirmation | Pass. The prompt owned and disabled the main window until it closed. |
| Blocking modal progress | Pass. The progress dialog blocked the owner. A second launch foregrounded the existing dialog. |
| Native folder chooser | Pass. The picker returned the selected synthetic directory. |
| Second launch | Pass. The second process returned 0 and foregrounded the existing window. |
| End-session notification with time to drain | Pass for message delivery and drain. The hidden window returned from the injected notification after 217 ms with both drain markers. The prototype's native quit message left Avalonia running. Its managed lifetime shutdown exited 0 when exercised through the Exit button. The production adapter uses managed lifetime shutdown after bounded drain. |
| Application icon | Pass. The executable extraction matched the input pixels. The main window and tray rendered the same artwork. |
| Two in-process worker cycles | Pass. The original process recorded two complete starts and stops on a fresh private archive. |

Windows 11 x64 is the MVP desktop target. Linux and macOS desktop builds, native behavior and key custody qualification are scheduled after the MVP. The Linux job for platform-neutral build and tests remains in Part 4. [Qualification scope](0009-windows-only-mvp-desktop-qualification.md) · [Linux workflow](../../.github/workflows/dotnet-platform-neutral.yml)
