# TeleVault #80 Hyper-V detached checkpoint

**Phase 2 passed on OPERON-BENCH.** Windows 11 Pro 25H2, build 26200.9974. The same extracted app and explicit disposable profile ran in unlocked, active WinSta0 Default console session 1 with a medium-integrity, non-elevated token. The app loaded CoreCLR from the installed x64 .NET SDK 11.0.100 selected by DOTNET_ROOT_X64. Candidate source revision 7de4f3f3d516f05adb61125a8d882bc62fd5cde3, ProductVersion 1.0.0+7de4f3f3d516f05adb61125a8d882bc62fd5cde3. Candidate hashes matched immediately before launch at 2026-11-21T09:08:27.9956595Z.

- The guest's logical drive, storage, WMI and present-only PnP inventories showed D: absent and only boot disk 0 before launch and after close. Test disk ID 60022480E70FFA59B47F6555803FF1F7 and TV80-SYNTH volume GUID 72b587a1-0000-0000-0022-000000000000 were absent. The v1 locator still selected the phase 1 archive, which was unreachable. PCMAIN reported removing the fixture from SCSI 0:1 at 2026-11-21T09:03:28.4198818Z and hashing the detached VHDX as listed below.
- Native UI Automation showed **Archive worker could not start** with **Start** enabled and zero running indicators. Read-only checks before launch, while open and after close found zero fallback archives or databases in the synthetic profile, its expected archive path, the app or scratch fallback paths, and the Local and Roaming AppData defaults. The locator SHA-256 matched at all three points.
- Normal UI Automation close returned **exit 0** with **zero remaining synthetic processes**. Exclusive read-only opens succeeded on the locator, profile lock and all seven Rust source files. The Rust source, app and profile trees matched their prelaunch inventories and hashes. The bench scratch remains available for phase 3.
- The PID-verified 376 × 189 window-only PNG was inspected on OPERON-BENCH. It shows the TeleVault title, refusal message and Start button. The capture contains no desktop, paths or records.

| Evidence | SHA-256 |
| --- | --- |
| Qualification ZIP | ad210bca0cbabcf05d4f52f075870a469b7158340b263c11c672ab3540ed5e6f |
| App ZIP | 85653a8f6ddc97c17f63c807d6e4ad185fbc3c8eb0699b606b2d57e77584feef |
| TeleVault.dll | 10544fe8d41f76ae133acee4e871e2bac26884b50746f43ec7fdf5c7085b18c3 |
| TeleVault.Worker.dll | b799356013d0d05f6637d49e04debb20a264a9ed8fb3cd59acf775b81a0bee5e |
| Locator | fbc82afbd38a08c5ea8f0d5392123ee73c4559c16596d087156a7e12a3a2b048 |
| Rust SQLite | 89a2318c76452be80e1d743f163f3dd96623b2b05604aa06985c6b5501238362 |
| Rust WAL | c2ad34f15fec471a2d8df8fb7c4291504a3a3f279a1d1e0f4e77910158c293d0 |
| Rust original | ca1166d39be226792cfe695d8304073628e4f64feeb414a9c40a81cf44afcb0e |
| Detached VHDX (PCMAIN report) | 6ab9a039490e47168d471278cda4d7c40c55bd990a50f52472543f5abd6f0821 |
| Inspected refusal PNG | 234daddffad6bd5817e0f645e54afa08c1157f47242d0ca7316b5e972336b5ec |
