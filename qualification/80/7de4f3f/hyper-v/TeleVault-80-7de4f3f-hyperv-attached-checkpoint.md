# TeleVault #80 Hyper-V attached checkpoint

**Phase 1 passed on OPERON-BENCH.** Candidate commit 7de4f3f3d516f05adb61125a8d882bc62fd5cde3. Windows 11 Pro 25H2, build 26200.9974. Both successful launches used the active, unlocked WinSta0 Default console session 1 with a medium-integrity token and isolated x64 .NET SDK 11.0.100.

- **Fixture.** D: is the unique fixed NTFS TV80-SYNTH volume. The 128 MiB guest disk is disk 1, online and distinct from the boot/system disk 0. Disk ID is 60022480E70FFA59B47F6555803FF1F7. MBR signature is 72B587A1. Volume GUID is 72b587a1-0000-0000-0022-000000000000 and NTFS serial is EBD70A24. The partition starts at byte 8,704 and spans 134,102,528 bytes. NTFS reports 134,098,944 bytes. The root marker and existing synthetic-workspace matched. Windows reported volume health Warning / Full Repair Needed before the tests. No repair was requested. The staged pristine VHD hash matched the supplied digest.
- **Provenance.** Immediately before both launches the qualification ZIP and app ZIP hashes matched, and TeleVault.dll reported ProductVersion 1.0.0+7de4f3f3d516f05adb61125a8d882bc62fd5cde3. The app and worker DLL hashes also matched. The qualification ZIP, app ZIP, app DLL, and worker DLL SHA-256 values are listed below.
- **Offline restore.** The tracked process exited 0 and wrote a version 1 locator selecting the restored archive under a new private child of D:\synthetic-workspace. The locator, source, and destination agreed on the store marker 6016527e1d21f10e93712531209998a9. The media marker and the exact 52-byte original matched. Destination staging was present and empty, and the complete freshly extracted Rust tree was unchanged. Read-only SQLite snapshots of the source, restored archive, and post-close archive passed integrity_check with zero foreign-key violations. Seven targeted retained-table digests matched across the source and restored archive.
- **Desktop.** Native UI Automation showed “Archive worker running” and an enabled Stop control in the selected synthetic profile. The worker held the D: SQLite file (364,544 bytes), its WAL (present and held, zero bytes at the observation), SHM, and writer lock. The inspected PNG shows only the TeleVault window. After normal WindowPattern.Close, the tracked app exited 0. The database, writer lock, and profile lock could be opened exclusively, WAL and SHM were absent, and the run process count was 0. The locator SHA-256 remained unchanged. Guest test access is closed for host-managed detach.
- **Recovery.** Earlier CLI attempts exited 1 before publishing a locator. A diagnostic run captured TeleVault’s directory-privacy rejection. The restore passed after creating fresh disposable directories with ACLs restricted to the current user. A table-name error in the verification helper was corrected, and the desktop check continued from that verified restore.

| Item | SHA-256 |
| --- | --- |
| Qualification ZIP | ad210bca0cbabcf05d4f52f075870a469b7158340b263c11c672ab3540ed5e6f |
| App ZIP | 85653a8f6ddc97c17f63c807d6e4ad185fbc3c8eb0699b606b2d57e77584feef |
| App DLL | 10544fe8d41f76ae133acee4e871e2bac26884b50746f43ec7fdf5c7085b18c3 |
| Worker DLL | b799356013d0d05f6637d49e04debb20a264a9ed8fb3cd59acf775b81a0bee5e |
| Rust SQLite | 89a2318c76452be80e1d743f163f3dd96623b2b05604aa06985c6b5501238362 |
| Rust WAL | c2ad34f15fec471a2d8df8fb7c4291504a3a3f279a1d1e0f4e77910158c293d0 |
| Source and restored original | ca1166d39be226792cfe695d8304073628e4f64feeb414a9c40a81cf44afcb0e |
| Locator | fbc82afbd38a08c5ea8f0d5392123ee73c4559c16596d087156a7e12a3a2b048 |
| Inspected window PNG | 889717fa314cd13a3e9721fa658bd93b05654013ad23c8fe2337a911cf1412bc |
