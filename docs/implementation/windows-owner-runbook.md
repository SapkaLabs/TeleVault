# TeleVault Windows owner runbook

The Windows 11 x64 package requires the x64 .NET and ASP.NET Core shared runtimes listed in the [build guide](dotnet11-development-build.md#run). Check the package digest against the release record before extracting it to an executable folder. Keep that folder separate from the archive and from any existing Telegram-Archive installation.

## First launch and browser access

1. Start `TeleVault.exe`. Wait for **Started** in the control window. Set the administrator password in the browser, save the recovery codes and sign in.
2. Open **Settings** in the browser to configure Telegram app registration, add an account and complete its login prompts. Select only the chats you want to archive. Confirm that the applied revision catches up with the desired revision.
3. Use **Open browser** to open another tab. Sign in again after locking or refreshing a tab. Minimize TeleVault to the tray to keep capture running. **Stop** pauses the worker and **Start** opens the same archive. Use **Exit TeleVault** before moving or backing up the data directory.

## Accounts and archive health

- **Pause capture** stops source work for that account and keeps its authorization. **Disconnect** blocks capture and requests revocation of TeleVault's Telegram session. If Settings reports pending or unconfirmed revocation, retry when Telegram is reachable. Verify the TeleVault session in Telegram's device list and revoke it there if needed.
- Check the selected chat's capture and coverage indicators separately. A connected account can still show uncertain coverage after an interruption. A retained revision is evidence of what TeleVault observed.
- If storage is low or unavailable, restore the selected volume or free space on it. Check **Settings** and the waiting work status, then recheck storage. Retained originals remain in the archive. A missing archive requires restoring the selected location or reopening an offline backup.

## Move, back up and recover

1. Choose **Exit TeleVault** from the tray and wait for the process to exit.
2. Move or copy the complete data directory. It includes readable messages and media as well as the Windows-user DPAPI-protected Telegram credentials. Choose permissions and disk encryption appropriate for your archive.
3. Start the executable with `--data-dir` and the absolute destination path. Sign in and check retained messages and an original. Use the new path on subsequent starts. [Directory layout and startup examples](dotnet11-development-build.md#data-directory-and-administrator-access)

Use **Use a recovery code** on the sign-in page if you lose the password. Set a new password and save the replacement codes. To replace codes while signed in, open **Profile**.
