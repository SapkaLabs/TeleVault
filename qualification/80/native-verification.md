# Native NTFS qualification preparation

Use the #80 replacement candidate built from `7de4f3f3d516f05adb61125a8d882bc62fd5cde3`. The merge of PR #93 retained that commit and its exact source tree on `main` at `20aacca49a9ff38024d4b9d3b92c7f738eba268e`. Use the existing verified ZIP for the follow-up. A build from the merge commit would have a different artifact identity. [Ordinary-session bench report](7de4f3f/TeleVault-80-7de4f3f-summary.md)

The preformatted 128 MiB fixture has an NTFS partition named `TV80-SYNTH`. The generator reopened the detached image and verified the volume, marker and synthetic workspace security descriptor on PCMAIN. OPERON-BENCH rechecked the exact 16,783,872-byte image. Its Windows 11 Pro x64 build 26200.9711 desktop session 1 was active and unlocked. Its Administrators SID was deny-only in the ordinary token and it lacked `SeManageVolumePrivilege`.

| Qualification input | SHA-256 |
| --- | --- |
| `TeleVault-80-7de4f3f-qualification.zip` | `ad210bca0cbabcf05d4f52f075870a469b7158340b263c11c672ab3540ed5e6f` |
| Inner `TeleVault-win-x64-development.zip` | `85653a8f6ddc97c17f63c807d6e4ad185fbc3c8eb0699b606b2d57e77584feef` |
| Published and harness `TeleVault.Worker.dll` | `b799356013d0d05f6637d49e04debb20a264a9ed8fb3cd59acf775b81a0bee5e` |
| Bundled `tests/TeleVault.Worker.Tests.dll` | `58f83852e0add538c9db41df5669c4aa05760e81496bbec6ebbdff99d1e61d1f` |
| `TeleVault-80-NTFS-128MiB-preformatted.vhd` | `da70bb467b5178e8f3b19b786cf545ee257b8e38e882e3ef0afda83a52dc74fc` |

[Image generator](CreateWindowsStorageFixture.cs) · [Native pressure test patch](native-pressure-test.patch)

The harness adds three test-only patches to the candidate source and runs the exact packaged worker. Both PCMAIN and OPERON-BENCH passed 29 tests. Without an attached fixture, the native pressure test was skipped. The harness also previously refused an explicit system-drive path before writing any files.

The pristine image was also opened read-only without attaching it. Its NTFS metadata reported 131,424,256 free bytes. The volume root and marker allow read and traverse for the built-in Users group. The synthetic workspace grants Modify to Authenticated Users. For the detached-volume test, use a fresh child of that workspace as the restore destination. The ordinary TeleVault process applies its current-user ACL to that child. The workspace itself serves as the pressure harness's container. The image hash matched before and after offline inspection.

## Run on the isolated volume

Use one-time Windows elevation to mount only the verified VHD. It already has a partition and filesystem. Identify the mounted drive by the image path and confirm the `TV80-SYNTH` volume label, marker contents and `synthetic-workspace` directory before passing that directory to the harness. [Windows image-to-volume lookup](https://learn.microsoft.com/en-us/powershell/module/storage/get-diskimage) · [VHD attachment privilege](https://learn.microsoft.com/en-us/windows/win32/api/virtdisk/nf-virtdisk-attachvirtualdisk)

Make a disposable copy of the staged image and run the [read-only preflight](Test-NativeFixture.ps1) against the copy. It verifies file length, SHA-256, local NTFS placement and the Storage command names. On PCMAIN the preflight accepted the exact image and refused a same-length copy with a changed byte.

Use the same elevated Windows PowerShell console for the mount, detach and reattach commands. Run the test harness and TeleVault from the ordinary interactive bench session. Start with the following commands after assigning the verified disposable copy's absolute path to `$fixtureCopy`.

```powershell
if ($env:COMPUTERNAME -ne 'OPERON-BENCH') { throw 'Wrong bench host' }
$fixture = .\Test-NativeFixture.ps1 -ImagePath $fixtureCopy
if (-not $fixture.HasAdministratorToken) { throw 'The Storage console needs elevation' }
Mount-DiskImage -ImagePath $fixture.Path -StorageType VHD -ErrorAction Stop
Get-DiskImage -ImagePath $fixture.Path | Get-Disk | Get-Partition | Get-Volume
```

After confirming the label, marker and workspace, record the letter from the VHD-backed volume. Quit the native harness and close the app with the test archive selected before the detach step. Use `Dismount-DiskImage -ImagePath $fixture.Path` and confirm the VHD reports `Attached=False`. After the ordinary-session refusal check, use the same `Mount-DiskImage` command on the same copy. NTFS writes are expected to change the copy's SHA-256. Verify the VHD-backed volume appears at the recorded drive letter before the ordinary-session recovery check. Dismount that copy after the test closes.

Set `TELEVAULT_NATIVE_PRESSURE_WORKSPACE` to the mounted image's `synthetic-workspace` directory. Extract the verified qualification bundle to bench scratch, change to its `tests` directory and use the installed x64 .NET 11 SDK.

```powershell
dotnet vstest .\TeleVault.Worker.Tests.dll /TestCaseFilter:FullyQualifiedName~NativeDiskFullKeepsCommittedStagingAndCanRetry '/Logger:console;verbosity=detailed'
```

Record available bytes, the observed Windows disk-full HRESULT, the preserved staged prefix and the result after releasing the test filler. For the detached-volume test, move a separate disposable archive to the same image, cleanly stop its worker, detach that image and verify refusal to start without fallback. Reattach the same image with the same drive letter and verify recovery and original bytes. Run the interactive checks and inspect the captures on OPERON-BENCH with the app digest confirmed before each run.

The bench reproduced native NTFS disk-full at 49,152 free bytes with HRESULT `0x80070070`. Previously staged bytes survived, the incomplete original stayed unpublished, and retry published verified bytes. Actual VHD detach also produced visible startup refusal with no locator change or fallback. A Hyper-V follow-up on the same candidate passed all three states on OPERON-BENCH. The guest opened the archive on D:, refused startup while the VHDX was detached, and reopened the same archive when that disk returned as D:. [Hyper-V recovery results and inspected captures](7de4f3f/hyper-v/README.md) [Native run report](7de4f3f/TeleVault-80-7de4f3f-native-summary.txt) · [Inspected refusal capture](7de4f3f/TeleVault-80-7de4f3f-native-refusal.png)
