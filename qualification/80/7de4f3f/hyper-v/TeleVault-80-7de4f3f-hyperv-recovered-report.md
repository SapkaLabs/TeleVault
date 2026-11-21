# TeleVault #80 Hyper-V reattachment checkpoint

**Phase 3 passed on OPERON-BENCH. The fixture is safe for PCMAIN to detach.**

- PCMAIN reported that it reattached the same VHDX at SCSI 0:1 at 2026-11-21T09:10:12.8602891Z after verifying the detached SHA-256 below against phase 2. The guest confirmed the exact same disk ID 60022480E70FFA59B47F6555803FF1F7 and volume GUID 72b587a1-0000-0000-0022-000000000000 at D:. The 128 MiB disk presented the fixed NTFS TV80-SYNTH volume with MBR signature 72B587A1 and NTFS serial EBD70A24. The root marker, workspace, archive store marker and media marker matched the synthetic fixture. Windows reported **Warning / Full Repair Needed** before launch and after close, matching phase 1. The fixture was left in that state.
- The preflight at 2026-11-21T09:15:08.9952645Z verified candidate source revision 7de4f3f3d516f05adb61125a8d882bc62fd5cde3, TeleVault.dll ProductVersion 1.0.0+7de4f3f3d516f05adb61125a8d882bc62fd5cde3 and all four package and assembly hashes. The explicit phase 1 synthetic profile opened directly on Microsoft Windows 11 Pro 25H2, build 26200.9974. The process and harness used the active, unlocked WinSta0 Default console session 1 with medium integrity. TeleVault loaded x64 CoreCLR 11.0.0 from the isolated .NET SDK 11.0.100 installation selected by DOTNET_ROOT_X64.
- Native UI Automation showed **Archive worker running** and an enabled **Stop** button. The selected D: archive held SQLite (364544 bytes), WAL (present and held, 0 bytes), SHM and the writer lock while the worker ran. The same profile lock was held. The fallback checks found zero matching archive or database entries before launch, while open and after close. The v1 locator selected the same D: archive at all three points. The 376 x 189 PNG was captured from the tracked process window and inspected on OPERON-BENCH. It shows the TeleVault title, running status and Stop control and contains only the synthetic application window.
- Normal UI Automation window close returned **exit 0** with **zero remaining synthetic processes**. The database and lock files opened exclusively and WAL and SHM were absent after close. The locator, restored original, archive tree, and Rust reference tree matched their pre-launch contents. The returned SQLite file matched the phase 1 post-close snapshot byte for byte before launch and after close. A read-only check on a SHA-256-verified copy on C: returned **integrity_check ok**, **zero foreign-key violations**, and a schema and 45 table digests matching phase 1. The verification probes closed their file handles.

| Evidence | SHA-256 |
| --- | --- |
| Detached VHDX (PCMAIN report) | 6ab9a039490e47168d471278cda4d7c40c55bd990a50f52472543f5abd6f0821 |
| Qualification ZIP | ad210bca0cbabcf05d4f52f075870a469b7158340b263c11c672ab3540ed5e6f |
| App ZIP | 85653a8f6ddc97c17f63c807d6e4ad185fbc3c8eb0699b606b2d57e77584feef |
| TeleVault.dll | 10544fe8d41f76ae133acee4e871e2bac26884b50746f43ec7fdf5c7085b18c3 |
| TeleVault.Worker.dll | b799356013d0d05f6637d49e04debb20a264a9ed8fb3cd59acf775b81a0bee5e |
| Locator | fbc82afbd38a08c5ea8f0d5392123ee73c4559c16596d087156a7e12a3a2b048 |
| Restored and Rust original | ca1166d39be226792cfe695d8304073628e4f64feeb414a9c40a81cf44afcb0e |
| Rust SQLite | 89a2318c76452be80e1d743f163f3dd96623b2b05604aa06985c6b5501238362 |
| Rust WAL | c2ad34f15fec471a2d8df8fb7c4291504a3a3f279a1d1e0f4e77910158c293d0 |
| Returned SQLite before launch and after close | 92cb23ca55ac024a1d65a8015fbe1485d9f85f2f7ce99dd5a495cbf5589daf9e |
| Inspected recovery window PNG | 5d8be75a540001e1989a0bdf43373061f416b3962c509e616d5e077d399af7b7 |
