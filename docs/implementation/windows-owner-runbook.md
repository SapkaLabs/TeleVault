# TeleVault Windows owner runbook

The Windows 11 x64 package requires the x64 .NET and ASP.NET Core shared runtimes listed in the [build guide](dotnet11-development-build.md#run). Check the package digest against the release record before extracting it to an executable folder. Keep that folder separate from the archive and from any existing Telegram-Archive installation.

## First launch and browser access

1. Start `TeleVault.exe`. Wait for **Started** in the control window. Enter the approval code shown in the default browser into TeleVault's desktop window.
2. Open **Settings** in the browser to configure Telegram app registration, add an account and complete its login prompts. Select only the chats you want to archive. Confirm that the applied revision catches up with the desired revision.
3. Use **Open browser** in the control window to approve a new tab after closing, locking or refreshing the previous tab. Minimize to the tray to leave the worker running. Use **Stop**, confirm, and wait for **Stopped** before offline operations. **Start** reopens the selected archive. Use tray **Exit TeleVault** before replacing the executable folder or running an offline command.

## Accounts and archive health

- **Pause capture** stops source work for that account and keeps its authorization. **Disconnect** blocks capture and requests revocation of TeleVault's Telegram session. If Settings reports pending or unconfirmed revocation, retry when Telegram is reachable. Verify the TeleVault session in Telegram's device list and revoke it there if needed.
- Check the selected chat's capture and coverage indicators separately. A connected account can still show uncertain coverage after an interruption. A retained revision is evidence of what TeleVault observed.
- If storage is low or unavailable, restore the selected volume or free space on it. Check **Settings** and the waiting work status, then recheck storage. Retained originals remain in the archive. A missing archive requires restoring the selected location or following the verified recovery procedure.

## Move, back up and recover

1. To move the archive, use **Settings** in the desktop control window and choose a new folder with an existing parent on a local NTFS volume. Confirm the offline move and wait for verification to finish. Use **Start** and verify retained history and an original in the browser. Keep the source until the new location and readback are confirmed.
2. Before replacing an executable folder, exit TeleVault and run `TeleVault.exe --copy-archive <new-backup-folder>` from that package. Keep the verified copy in a private location. It contains archive content, including readable metadata and media for anyone who gains file access. The archive copy excludes Telegram session data and browser grants.
3. If an upgrade refuses or cannot migrate the archive, retain that archive and the pre-upgrade package. Use the compatible executable with `--restore-archive <verified-backup-folder> <new-archive-folder>` under a fresh owner profile. See the [supported command and path rules](dotnet11-development-build.md#archive-selection-and-recovery).
4. Open the restored archive and verify retained history, search and originals before resuming collection. Configure app registration and complete fresh Telegram authorization for the matching account before source work resumes. Keep the prior archive and backup until readback is confirmed.

Removing or replacing the executable folder independently leaves the selected archive and private profile on disk. Retain both if you intend to continue working in the same owner profile.
