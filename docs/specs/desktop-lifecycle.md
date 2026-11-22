# Desktop control window and service lifecycle

The owner requested one visible desktop control window on normal launch. The browser remains the place to read the archive, connect Telegram accounts and configure capture. Windows 11 x64 is the only MVP desktop qualification target. The shutdown contract applies when another desktop OS qualifies after the MVP. [Desktop qualification scope](../adr/0009-windows-only-mvp-desktop-qualification.md) [Product requirement R02](baseline.md#requirement-provenance) · [Stop confirmation and service scope](https://github.com/SapkaLabs/TeleVault/issues/60)

## What the owner controls

| Action | Required behavior |
| --- | --- |
| Launch from a fully exited application | Show one native main window with Maximize disabled. Start the whole local service automatically and open the default browser on successful startup. Enter the code from the new browser tab in the desktop approval dialog. A previously stopped service starts on a fresh application launch. |
| Press **Stop** | Show an owned confirmation dialog explaining that the browser reader, capture, backfill and downloads will go offline. Cancel or dismiss leaves the service running. Confirm initiates orderly shutdown of the entire local service. The desktop window and tray icon stay available. |
| Press **Start** | Start the service again against the same archive. Keep each account’s existing authorization, chat selections and individual pause state, subject to normal authorization checks. Show Started only when startup succeeds. |
| Press **Open browser** | While started, open a reader tab and approve it in the desktop window using the code shown in the tab. While stopped, disable the button and show that Start makes the reader available again. Tabs from before Stop need fresh authorization after Start. |
| Open **Settings → Archive folder** | Show the active folder in the same desktop window and offer **Change folder** in both service states. Confirming a move while running stops the whole service. A modal progress dialog owns the desktop window until success or failure. Tray activation and relaunch focus the dialog during migration. After the verified move, show the new folder and enable Start. [Folder change workflow](windows-mvp-storage.md#change-the-folder-in-native-desktop-settings) |
| Use the standard **Close** or **Minimize** control | During ordinary use, hide the main window in the tray and preserve the service state. During a confirmed archive move, keep the modal progress dialog visible. Activating the tray icon restores the current window or dialog. |
| Launch the executable again | Focus the migration dialog if a move is in progress. Otherwise restore the existing owner’s window and, if started, reopen the browser. Concurrent launches must converge on one resident application, one main window, one tray icon and at most one service and archive writer. |
| Sign out, shut down or restart the OS | Handle the OS end-session notification whether the window is visible, hidden, stopped or displaying a confirmation. Proceed without waiting for an interactive answer and release the application instance on exit. |

Use a recognizable TeleVault icon for the packaged executable, native window and tray. [Windows icon ticket](https://github.com/SapkaLabs/TeleVault/issues/66)

On Linux desktops without a working tray, **Close** and **Minimize** both minimize to the taskbar. Keep the service running and provide **Exit TeleVault** in the control window. This rule applies when Linux desktop support is added. Windows qualifies the tray path for the MVP.

Allow one resident TeleVault desktop and archive worker per Windows user, regardless of the profile or archive folder supplied at launch. A later authorized launch reopens the resident window without changing its archive selection. Showing the window, reopening the browser and restarting the service must all respect the Windows owner boundary. The stopped-button state, tray activation and second-launch focus are derived interaction choices. [Local access contract](local-access.md)

## Orderly service shutdown

Once a confirmed Stop or OS shutdown begins, stop accepting new browser requests, source intake and job claims. Finish or roll back admitted archive transactions, persist eligible checkpoints and resumable work, flush and close databases and media handles, and release listeners and archive locks. An incomplete original must stay visibly incomplete on recovery. Stopping preserves retained history and Telegram authorization. A subsequent service start establishes fresh browser access.

On Windows, acknowledge the preliminary session-end query immediately. Keep the window, dialog and service state until Windows confirms that the session is ending. The committed notification starts the bounded drain without requiring a dialog response.

Show Stopping until cleanup finishes. If startup or shutdown fails, surface the failure in the control window. If the OS ends the process before cleanup finishes, the next launch must recover from the last durable commit. [Archive and checkpoint contract](windows-mvp-archive.md) · [Work recovery](windows-mvp-jobs-events.md)

## Proposed Windows acceptance checks

1. Launch twice concurrently on a disposable profile. Repeat with different disposable profile and archive-folder arguments under the same Windows user. Count one main window, one tray icon and one active service and verify the original archive stays selected. Check Maximize is disabled. Close, restore from the tray, minimize and relaunch. Each path returns to the same window. Eligible capture continues while hidden.
2. Close the browser tab and use **Open browser**. Verify fresh authorized access to the same archive. Cancel a Stop confirmation during capture and verify both the tab and capture still work.
3. Confirm Stop with two configured accounts, one individually paused. Verify the reader endpoint closes, streams terminate and source and media work cease. Relaunch while stopped, then press Start. Open the reader with fresh access, verify old grants fail and only eligible work resumes. A startup failure must leave a useful error and a retry path.
4. Trigger actual OS sign-out or shutdown with the window in the tray and a synthetic batch or download in progress. Repeat with a Stop confirmation open. Reopen the same archive, check database integrity, committed history and checkpoint agreement, and verify incomplete media resumes without a false completion. Record the OS build and outcome. Forced termination is a separate crash-recovery test.

5. From native Settings on the packaged executable, cancel a folder change while running, then confirm a move. While progress updates, verify that window controls are blocked, relaunch focuses progress and the browser service stays offline from copying through cutover. Start again, check the active path in both Settings screens and read a retained message and its original media. [Folder change acceptance criteria](https://github.com/SapkaLabs/TeleVault/issues/65)
