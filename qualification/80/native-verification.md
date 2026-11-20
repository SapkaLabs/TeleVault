# Native NTFS qualification preparation

The #80 application candidate is unchanged. Source `eb115be2d530011f7d28a8b687d145b8d341fc17`, app ZIP SHA-256 `9c3085cf0defba4867b3ba1653550c7e57e2bf750e4cd6e8069c9f482986536c`, worker DLL SHA-256 `8f663cee4a952e004b70d318401861f0385965473e9ceeb254779ec3bfea1b35`. [Prior interactive Windows results](README.md)

The preformatted 128 MiB fixture has an NTFS partition named `TV80-SYNTH`. The generator reopened the detached image and verified the volume, marker and synthetic workspace security descriptor on PCMAIN. OPERON-BENCH rechecked the exact 16,783,872-byte image after staging it, along with the app ZIP. Its Windows 11 Pro x64 build 26200.9711 desktop session 1 was active and unlocked. The token lacked `SeManageVolumePrivilege`.

| Qualification input | SHA-256 |
| --- | --- |
| `TeleVault-80-NTFS-128MiB-preformatted.vhd` | `da70bb467b5178e8f3b19b786cf545ee257b8e38e882e3ef0afda83a52dc74fc` |
| `TeleVault-80-eb115be-native-pressure-harness.zip` | `249e24e1063301861fb35b690bbe060d46afc7dbf84209851082a9fac666867a` |
| Harness `TeleVault.Worker.Tests.dll` | `57f2547df857df814572656c5480e7ae5338a6eb9efc7da7caa3f808ab692d5d` |

[Image generator](CreateWindowsStorageFixture.cs) · [Native pressure test patch](native-pressure-test.patch)

The harness was built from the app commit with only the test patch applied. It includes the exact worker DLL from the verified app ZIP. On PCMAIN, 27 existing tests passed and the native test skipped without an attached fixture. With the system drive deliberately supplied as the candidate test volume, the harness rejected it before creating any files.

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

Set `TELEVAULT_NATIVE_PRESSURE_WORKSPACE` to the mounted image's `synthetic-workspace` directory. Extract the verified harness to bench scratch and use the installed x64 .NET 11 SDK.

```powershell
dotnet vstest .\TeleVault.Worker.Tests.dll /TestCaseFilter:FullyQualifiedName~NativeDiskFullKeepsCommittedStagingAndCanRetry '/Logger:console;verbosity=detailed'
```

Record available bytes, the observed Windows disk-full HRESULT, the preserved staged prefix and the result after releasing the test filler. For the detached-volume test, move a separate disposable archive to the same image, cleanly stop its worker, detach that image and verify refusal to start without fallback. Reattach the same image with the same drive letter and verify recovery and original bytes. Run the interactive checks and inspect the captures on OPERON-BENCH with the app digest confirmed before each run.

Both native outcomes are pending.
