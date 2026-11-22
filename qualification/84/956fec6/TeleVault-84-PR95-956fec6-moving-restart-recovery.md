# TeleVault #84 / PR #95 moving-state restart and recovery

**PASS on OPERON-BENCH.** One planned Windows restart interrupted the native archive move during Copying. The supported offline command recovered to the exact destination previously approved in the native confirmation. A normal launch of the same synthetic profile used only that destination, and native tray Exit released its leases.

The recovery launch gates verified Ethernet MAC `00-15-5D-E8-76-5A`, Windows 11 Pro 25H2 x64 build `26200.9974`, and an active unlocked console session 1 on `WinSta0/Default`. The pinned SDK reported `11.0.100 win-x64`. Delivered and private ZIP SHA-256 matched `d30fe60824f7095999437bb405d69e7026aafc90625f24604649a032fa480dea`. Both `TeleVault.dll` and `TeleVault.Worker.dll` reported ProductVersion `1.0.0+956fec6de619f92464e9bdd4e0b215333fc2499c`, and both DLL hashes plus the executable hash matched their pins.

## Restart and postboot evidence

The preserved marker records the candidate-owned **Moving archive** modal displaying **Copying archive files**, with the parent disabled and zero worker listeners. The same partial grew from 5,373,952 bytes at `21:05:44.3112292Z` to 22,413,312 bytes at `21:05:44.3272237Z`. The atomically written marker records a 27,000,832-byte checkpoint against a 2,147,483,648-byte source original. The source locator was still selected, and the official destination was unpublished.

| UTC on 2026-11-21 | Evidence |
| --- | --- |
| 20:38:46.7229830 | Prior Windows boot time |
| 21:05:41.9122999 | Native confirmation accepted |
| 21:05:44.3272237 | Qualified native Copying marker |
| 21:05:44.3426520 | Requested `shutdown.exe /r /t 0`, exit 0 |
| 21:05:44.3899859 | User32 1074, record 2362, confirmed `shutdown.exe` requested a restart |
| 21:05:44.6555849 | Last write to the retained staged partial |
| 21:05:48.4667056 | EventLog 6006, record 2366, orderly service stop |
| 21:05:54.6460699 | Kernel-General 12, record 2383, OS startup event |
| 21:05:56.7802180 | New Windows boot time reported by CIM |
| 21:06:00.7814473 | EventLog 6005, record 2376, event log service start |
| 21:06:38.0768929 | Postboot observation recorded |

The local System log corroborated one planned request and zero unexpected shutdown events in that interval. The old owner was gone. The exact source remained selected, the official destination was absent, and staging retained a 245,104,640-byte partial with its original creation time and no completed original. Before application launch, a direct byte comparison confirmed the retained prefix through byte 27,000,832 matched the source. Its SHA-256 was `83eccf1a0600d5e4d4c835431c2bf29f84026b6ae71dac1ec9cbc99ecba713b7`.

The read-only preflight found zero TeleVault residents, old listeners, activation pipes and TeleVault-named synchronization objects. Profile and source writer leases were free, including the byte-zero locks. The source DB and original allowed exclusive reads, and SQLite sidecars were absent. Source and staged DB bytes matched the registered committed checkpoint. The immutable SQLite probe passed on the source and the registered checkpoint, and the source probe verified every physical retained-media chunk.

## Offline retry and normal UI

- The only offline invocation used `--profile <same synthetic profile> --move-archive <exact previously confirmed official destination>`. The source stayed offline through preflight and the command performed recovery through its own receipt handling. The command started at `21:12:54.9440631Z`, exited **0** at `21:13:10.8437182Z`, and produced empty stdout and stderr.
- At `21:13:10.8280657Z` the NTFS watcher recorded the exact staging directory renamed to the official destination. The locator selected the published destination with the same store identity. The published receipt was byte-identical to the staged receipt, SHA-256 `9a5f8b0e6817e900f10c92b6684380ffe0c4d8760a32a48fb0ff7e3c2145288d`. The official staging directory and partial were gone. The source inventory, including its original receipt, was byte-identical to preflight.
- The single normal UI launch created a new owner, PID 1852, UTC creation FILETIME `134397692272594271`. Native status showed **Archive worker running**, and the **Active archive folder** value matched the exact selected destination. The owner's sole listener pair accepted TCP on `127.0.0.1` and `::1` on port 62350. The destination writer and SQLite handles were held, and the retained source writer and DB were free with no source SQLite sidecars.
- **Exit TeleVault** from the native tray menu was invoked at `21:14:48.8334797Z` and returned **0** at `21:14:49.0302903Z`. The final offline check at `21:15:12.3391854Z` found zero residents, listeners on the recorded owner ports, activation pipes or TeleVault-named synchronization objects. Both archives were offline, the profile and writer leases were free, and SQLite sidecars were absent.

| Durable check | Verified result |
| --- | --- |
| Source locator before retry | `a0ad128ecf3b48cea80bd23829a308a2512567211223e1f9cea794a1538cdd04` |
| Destination locator after publication and tray Exit | `ef51b82410e67a40456fa9b93170e1235d48356dee379ccadcee8099d6851b9c` |
| Shared archive identity | `6016527e1d21f10e93712531209998a9` in the selected locator, both store IDs and both media IDs |
| Source and destination committed SQLite SHA-256 | `e0655c8c4e303fdbc6ecee3e88c92cd680e404fe8402c2b9bc777c8ee6786d5e` before UI and after Exit |
| SQLite checks after publication and tray Exit | Integrity `ok` and 0 foreign-key violations on both archives |
| Retained media on both archives | 4,096 verified chunks, 2,147,483,648 bytes, SHA-256 `c5f2d2b3f3972213c61d8756a63742fa61e3685b9c8b459430b571365c12d94b` |
| Preserved native Copying marker SHA-256 | `8bb2d915e4eef2e21ef6087076fc7baa3a4c1df1ed95cd595d8d451f54fe8c8e` |
| Preserved postboot record SHA-256 | `a3b02da0aaeaa4023ffa3b84fa9cdd8e3ae5eba4b606a59b3b5abf11a00665ec` |

Scope was one candidate on one Windows host with the synthetic A15 fixture. Prefix comparison covered the atomic checkpoint. The retry's internal read offsets were outside the observation. The publication evidence is the observed directory rename and verified state after exit. The PowerShell listener helper initially misread an array property. The corrected probe confirmed both addresses on the same resident without a relaunch. The included app-only crop was visually inspected and shows only the synthetic worker status.
