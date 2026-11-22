# TeleVault #84 / PR #95 A15 hidden shutdown and recovery (Final)

OPERON-BENCH passed the MAC 00-15-5D-E8-76-5A, Windows 11 Pro 25H2 build 26200.9974, active unlocked console session 1 on WinSta0 Default, and SDK 11.0.100 win-x64 gates. Both DLLs reported 1.0.0+956fec6de619f92464e9bdd4e0b215333fc2499c. The delivered and private ZIP SHA-256 was d30fe60824f7095999437bb405d69e7026aafc90625f24604649a032fa480dea.

- Hidden owner PID 6760, creation UTC FILETIME 134397668597951723, main HWND 0x4020A, held both loopback listeners. The synthetic numbered download grew from 4718592 to 18350080 bytes before restart. The retained original permitted shared read and refused exclusive read with Windows error 32.
- Windows accepted shutdown.exe /r /t 0 at 2026-11-21T20:38:33.6513926Z UTC with exit 0. The guest booted at 2026-11-21T20:38:46.7229830Z. One normal restart request and zero unexpected shutdown events were recorded.
- Before launch there were zero TeleVault residents, old listeners, desktop activation pipes, or TeleVault-named synchronization objects in the session and global namespaces. The profile and writer leases were free.
- The interrupted numbered download was present only as a 45613056-byte partial on disk. The earlier verified synthetic download remained 2147483648 bytes with SHA-256 c5f2d2b3f3972213c61d8756a63742fa61e3685b9c8b459430b571365c12d94b.
- The archive locator, store and media markers, restore receipt, and registered SQLite checkpoints matched. SQLite integrity was ok with zero foreign-key violations. Committed content and all 4096 physical chunks matched. The 2147483648-byte archive original had SHA-256 c5f2d2b3f3972213c61d8756a63742fa61e3685b9c8b459430b571365c12d94b.

| Checkpoint | SHA-256 |
| --- | --- |
| Archive locator | a0ad128ecf3b48cea80bd23829a308a2512567211223e1f9cea794a1538cdd04 |
| Store and media markers | 49e9ee0c765b141c36fa17846675c41e342399b5378de6f3fe3a1f14badc71e9 |
| Registered offline restore checkpoint | c1c8febcc41e581fdf8cc3edb469c23e9c4c3c2c283bccf4a805b09db083837b |
| Registered pre-restart committed checkpoint, identical after boot | e0655c8c4e303fdbc6ecee3e88c92cd680e404fe8402c2b9bc777c8ee6786d5e |
| Committed logical fixture | 435ce2cab4bf5a261a7d007cd155728c7ee3ac4edfa51b8d2f93d19c904208f1 |

Existing browser notification pages 15, 17 and 24 were already present in the last registered pre-restart checkpoint. After boot that entire checkpoint was unchanged.
## Browser retry and normal tray Exit

Browser result: first Save original completed on the fresh authorized Edge tab.
The new output was 2147483648 bytes with SHA-256 c5f2d2b3f3972213c61d8756a63742fa61e3685b9c8b459430b571365c12d94b.
Before retry the interrupted entry was absent from Edge download history. Edge reused the filename ordinal for a newly created file. Its one completion record began at 2026-11-21T20:50:24.039Z and matched the authorized origin. The earlier 45613056-byte partial remained present and incomplete.

Native tray Exit returned 0 with zero residents. The repeated offline archive, earlier verified download and interrupted download checks passed. The final committed database SHA-256 was e0655c8c4e303fdbc6ecee3e88c92cd680e404fe8402c2b9bc777c8ee6786d5e.
