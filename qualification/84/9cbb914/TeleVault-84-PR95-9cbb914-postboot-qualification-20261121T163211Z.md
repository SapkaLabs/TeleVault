# TeleVault #84 / PR #95 graceful shutdown recovery

**PASS for the staged running-state case.** TeleVault was visible with the idle synthetic archive worker running before PCMAIN shut down the Hyper-V guest. After a separate boot, the original synthetic profile reopened the same archive, and a normal tray Exit released the worker resources. The two offline checks matched the pre-shutdown baseline, including the committed database bytes, seeded logical rows, media metadata, and original.

## Host, guest, and T3 recovery

- PCMAIN reported VM `b7f38823-b80a-4415-acf0-c7f9dc08b4b0` with OPERON-BENCH MAC `00-15-5D-E8-76-5A`. The bench independently matched the hostname and active Ethernet MAC and identified itself as a Microsoft virtual machine running Windows 11 Pro 25H2 build `26200.9974` x64.
- The durable running marker was `2026-11-21T16:27:49.4651836Z`. PCMAIN issued ordinary Hyper-V guest `Stop-VM` at `16:29:31.2866446Z`, observed Off at `16:29:37.0783545Z`, and reported that the separate `Start-VM` returned Running at `16:29:46.9280651Z`. The host action used neither Force nor TurnOff.
- The guest logged User32 1074 (record 1901, `16:29:31.3212007Z`, `svchost.exe`, shutdown), Local Session Manager 23 (record 142, session 1 logoff, `16:29:32.3132423Z`), EventLog 6006 (record 1905, `16:29:34.9790050Z`), and Kernel-General 13 (record 1921, `16:29:36.6695911Z`). A provider-scoped check found zero unexpected-shutdown records (Kernel-Power 41 and EventLog 6008).
- Kernel-General 12 boot record 1922 (`16:29:44.6094916Z)) advanced from pre-shutdown record 1801. EventLog 6005 (record 1915) was stamped `16:29:52.1773421Z`. Kernel-General 1 recorded a minor adjustment during shutdown (record 1907, +0.86 ms) and a forward clock correction after boot (record 1972, +3,256.70 ms). WMI reported last boot `16:29:47.7567030Z`. The guest and host timestamps are recorded as observed.
- Local Session Manager 21 and 22 (records 151 and 152, `16:29:54.5996687Z` and `16:29:54.6398425Z`) show session 1 logon and shell startup. Explorer PID 6100 started at `16:29:54.8878650Z`. Explorer launched T3 Code PID 10140 in session 1 at `16:30:06.3747020Z`. Its executable matched the existing per-user Startup shortcut exactly and a T3 main window was present. The tool shell descended from Codex through that T3 process tree. The shortcut SHA-256 was `2dfc238ca474377503b940a70114515d8ce7379fc6c6b9539620e3b68aec7b89`.
- PCMAIN reported T3 links reachable around `16:30:31Z`. Bench T3 admitted the remote continuation from the originating parent at `16:31:00.818Z`. Session reconnect record 158 followed at `16:31:11.2979067Z`. Native preflight confirmed session 1 Active and unlocked (WTS flags 1), RDP protocol 2, and `WinSta0/Default/Default`. Physical console session 3 was Connected, protocol 0, with no signed-in user. The session route is established to RDP protocol. The exact RDP transport and sign-in mechanism remain unverified. Windows evidence was limited to event metadata, session number, and allowlisted shutdown and clock fields.

## Candidate and archive checks

The launch gate verified the isolated .NET SDK `11.0.100 win-x64`, candidate commit `9cbb914db24fcf56f5938140140ddc000e6122eb`, and Main and Worker DLL ProductVersion `1.0.0+9cbb914db24fcf56f5938140140ddc000e6122eb`. The unchanged default HTTP(S) handler resolved to Edge. Candidate SHA-256 values matched the staged manifest.

| File | SHA-256 |
| --- | --- |
| Candidate ZIP | `acc8a8ce2a855315ae3cc8c260d45699f47b4a685682ea92fa4bcf78af51ff10` |
| TeleVault.exe | `b5b9bca092e4a99d5c37475496daf1fa582d519f9ec64049e2b401f2c98e175b` |
| TeleVault.dll | `101b3d1b4cdbf3e730f904679d60422fb81ec14f90265531206ddebafc84e2d4` |
| TeleVault.Worker.dll | `522d891d5bc5c0175a3a87eed230472ca7ff81d16b977b189969206699efc1d1` |

1. **Before launch, 16:32 UTC.** The staged owner (PID 7188, creation FILETIME `134397516468427916`) and all candidate images were absent. Staged port 49680 had no listener. Exclusive read-open and native byte probes found the profile lock, writer lock, and SQLite shared-lock byte available. WAL and SHM were absent. The version 1 locator selected the original synthetic destination. The store and media identities agreed on `6016527e1d21f10e93712531209998a9`. The restore receipt matched and no move staging was present. Raw files were preserved and SQLite was opened and checkpointed on a fresh private copy. Integrity returned `ok`, foreign key violations were zero, and the checkpoint reported busy 0. Pine, Cedar, seeded chat rows, the retained revisions, and the 52-byte `fixture-original.txt` matched.
2. **Ordinary relaunch, 16:33 UTC.** One GUI launch used the existing synthetic profile and archive with their original settings. Windows added a trailing ASCII space to the displayed command line. The identity check ignored that trailing space and matched the executable, profile argument, creation time and session against PID 8544. In the foreground at HWND `0x602E0`, TeleVault showed **Archive worker running** with **Stop** enabled. PID 8544 owned `127.0.0.1:55051` and `[::1]:55051`. Profile and writer byte 0 and SQLite shared-lock byte 1073741826 were held. Exclusive read-open was denied for the profile lock, writer lock, DB, WAL and SHM. The idle WAL was 0 bytes and SHM was 32,768 bytes. The same locator, store, receipt, original and seeded data were verified again. The protected seed and its working copy matched the pinned manifest.
3. **Tray Exit and repeat offline check, 16:36–16:37 UTC.** The native **Exit TeleVault** item was selected from TeleVault's notification-area context menu at `16:36:35.9940173Z`. The retained process handle observed exit code 0 at `16:36:36.1953968Z`. After exit, candidate processes and listeners on both 49680 and 55051 were absent. All three native byte probes were available and WAL and SHM were absent. File hashes and states matched the prelaunch sample and all private-copy SQLite checks repeated successfully.

| Archive evidence | Matching SHA-256 |
| --- | --- |
| Profile locator | `bb33cd599f2522fb1906f189796870558428ac5e4f88456169e92f55cf8935b5` |
| Store and media marker (each) | `49e9ee0c765b141c36fa17846675c41e342399b5378de6f3fe3a1f14badc71e9` |
| Restore receipt | `838d4791d18aecc21120cebe1f1dc9438204fba6244a1ac29390ed13e821ab13` |
| Original, 52 bytes | `ca1166d39be226792cfe695d8304073628e4f64feeb414a9c40a81cf44afcb0e` |
| Raw offline DB and committed private checkpoint | `f11957ecab1c79d33d8c00783a6fbca6f5f478bc4da36e4502ffcdc7b3521f97` |
| Seeded logical rows | `b1ed6f79195e23df4560270a446677f91c050780fbbb74e4137b9de83072244b` |
| Media metadata | `7470243c90ea4e3b190f5c567b0ec7b687f9b12730adec04839f308dd165b0c4` |

## Capture and limits

The inspected 137 × 48 PNG was captured from the recovered TeleVault window at `16:33:57Z`. It shows the native running status, Stop, and part of the Open browser button. The crop contains only app controls. Its SHA-256 is `3a103092bf56aa1d614827b4a721ec08b1eadb6482315c61bb25331606470d46`. The same controls rendered identically to the staged crop. The prior report, handoff and crop retained their pinned hashes. New raw copies and probe files are in fresh bench-local evidence directories.

TeleVault's exit code during the actual OS shutdown was **unobserved**. The handoff confirms that the shutdown observer was omitted. The observed code 0 belongs to the separate tray Exit. Qualification covers a graceful Hyper-V shutdown and separate boot with the synthetic worker visibly running and idle in an active RDP session on this bench build. The evidence establishes archive durability and ordinary recovery in that case.
