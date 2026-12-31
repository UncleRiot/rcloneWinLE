# Changelog

## 0.7.27.0

- The status sent to companion apps now includes how much of the mount cache is used and its limit.

## 0.7.26.0

- The upload check can also compare a file still held in the mount cache with the cloud (cryptcheck), without downloading it.

## 0.7.25.0

- Companion apps (c2ZipZip) can ask over a second named pipe whether uploaded files are intact in the cloud: size, fingerprint of the stored data and, on request, a SHA-256 of the downloaded file. Read only, current Windows user.

## 0.7.24.0

- The status pipe also reports when rclone finished or failed an upload, taken from the rclone log.

## 0.7.23.0

- Uploads are recorded until the remote itself shows the file with the right size, also across restarts. Missing files are named in the live view and by a notification.

## 0.7.22.0

- Read-only drive status for companion apps (c2ZipZip) over a named pipe, only for the current Windows user.

## 0.7.21.1

- Removed the obsolete z_ folder with an earlier state of the project; no functional change.

## 0.7.21.0

- Transfer log: files moved on the cloud storage are listed as "Moved", with old and new path.
- Live view and tray window: show that files are being moved, and how many in the last minute.

## 0.7.20.2

- Fixed the error message "Cannot access a disposed object: Icon" when exiting from the tray.

## 0.7.20.1

- Tray: check mark, cross and arrows are smaller and stay inside the cloud.

## 0.7.20.0

- Tray: blinking red arrow up while uploading, blinking green arrow down while downloading, instead of the small blue badge. The white arrow of the app icon no longer appears in the tray.
- Tray: check mark, cross and arrows use the whole icon area with thinner strokes.

## 0.7.19.1

- Removed the unneeded GlueDock and EasyVersionBackup license files from licenses/.

## 0.7.19.0

- Disconnecting and exiting name the number of files not uploaded yet.
- Windows sign-out, restart or shutdown is held back while uploads are waiting.

## 0.7.18.0

- After copying the app to another folder, it asks whether Windows autostart should point to this copy.
- Builds started from the source folder or the debugger never change the autostart entry.
- Accounts: "Review Crypt" is right-aligned.

## 0.7.17.0

- Accounts: a OneDrive profile shows "Signed in"; "Sign in again" appears as a button only after an expired sign-in was detected while connecting, and is otherwise in the row menu.
- An expired sign-in stops the automatic reconnect attempts.

## 0.7.16.0

- Accounts is built like the Drives view: one row per profile with icon, name, details and action.

## 0.7.15.1

- Every list and table uses the rows of the Drives view from one shared style; no more white rows.

## 0.7.15.0

- Settings → Folders: "Change" now moves the data folder (originals are removed after a complete copy), also with `--data`.
- Tables redrawn: no more white rows, only a subtle selection, vertically centred text.
- The Security page is gone; the encryption state is shown under Accounts.
- Components offers buttons only when there is something to do; the rest is under Advanced.
- Crypt settings can be viewed while drives are connected; disconnecting is only needed to save.
- A cancelled action no longer leaves its progress text in the status bar.

## 0.7.14.1

- Tray icon: larger cloud using the full icon width, smaller check, cross and dot.

## 0.7.14.0

- New optional download cache (on by default, existing drives switch on the next connection): opened files stay local. Uploads are always buffered. Without it, uploaded copies are removed soon after the upload.
- The cache settings moved from their own page into a dialog under Settings → Folders; an empty size means unlimited (versions before 0.7.14 reject such settings).
- Folders page lists where settings, accounts, engine, logs and themes are stored.
- Tray icon: blinking green dot while mounting, green check when idle, red cross on failure.
- Windows notification while drives are being connected, can be switched off under General.
- Translucent tables with rounded corners; the selected account row is readable.

## 0.7.13.1

- `--data` accepts a quoted folder that ends in a backslash.

## 0.7.13.0

- New page Settings → Folders: data folder, cache folder and backup folder in one place; the Diagnostics page moved there.
- The data folder can be moved (kept in `data-root.txt` beside the executable, effective after restart).
- Restoring a backup asks what to do with folders on drives that do not exist.
- Creating a backup warns when files may not have been uploaded yet.

## 0.7.12.0

- New start parameter `--data <folder>` for development builds: uses the data of an existing installation. The folder must already contain `Settings/settings.json`. Settings, configuration and DPAPI key are backed up on every such start (five kept), and Windows autostart is left unchanged.

## 0.7.11.0

- The file cache mode is no longer selectable: every drive buffers uploads ("Writes"), so they resume after an interruption. Existing drives switch automatically on the next connection.

## 0.7.10.0

- The file cache is configured once under Settings → Cache for all drives (folder, mode, size, age). New setups default to "Writes", so interrupted uploads resume. Existing drives keep their values until a mode is chosen and applied.
- "Connect at app startup" moved out of the advanced drive settings.

## 0.7.9.0

- The Live tab and the tray window show the open uploads with their size and an estimated total time left.

## 0.7.8.0

- New application icon (cloud with arrow). The blinking tray animation is replaced by still badges for upload, download and errors.

## 0.7.7.3

- Simpler navigation: the cache folder is part of General; Diagnostics and Debug moved to Tools.

## 0.7.7.2

- Cleanup: removed the unused copy of the language files and unused binaries from the repository root; merged duplicated code; a failed configuration import can no longer block later ones.

## 0.7.7.1

- Tools: new Logs section with date and time, direction, account and cloud path of completed transfers; can be cleared.
- Backups include the transfer log; restoring merges it. Backups made with this version cannot be restored by older versions once the log has entries.

## 0.7.7.0

- New Live tab: the current transfers of the tray window with more room in the main window.

## 0.7.6.2

- Restoring a backup asks before an rclone engine is used or downloaded and recommends one.
- If WinFsp is missing after a restore, the app offers to download (checksum verified) and install it with administrator rights.

## Unreleased

## 0.7.6.1

- The Tools page shows the visual theme through its background like the other pages.

## 0.7.6.0

- Window height raised so that all settings sections stay visible above the action bar.
- New Tools tab with Backup: always complete (settings, drives, accounts and keys, imported themes), password mandatory, written to the chosen backup folder, the 3 newest kept, optional reminder after every n-th start. Backup and restore moved there from Settings; the backup folder moved there from Storage.
- One shared Apply and Discard bar for Settings and Tools. The confirmation names the changed areas; leaving with unapplied changes asks whether to apply or discard them.
- Archives from this version cannot be restored by older versions when they contain additional themes. Older archives remain restorable.

## 0.7.5.22

- Settings take effect only after Apply and a confirmation; Discard restores the saved values. The action bar on the General page stays visible, so a visual theme preview is no longer mistaken for a saved selection.
- Report an unavailable settings store with its own message instead of an archive error.
- Remove unused language entries and replace the obsolete publish script call in the README.

## 0.7.5.20

- Show the assembly version in the main and status window titles.
- Separate downloads without byte progress from active transfers regardless of configured cache mode; preserve their visible elapsed time and native error reporting.
- Export numeric native fingerprint checks, invalidations, dirty conflicts and metadata errors, plus configured cache mode (schema 5). No cache mutation or mount parameter changes.

## 0.7.5.19

- Disable the additional asynchronous memory read buffer for full VFS cache mounts to avoid the buffered downloader shutdown path. Disk cache and writeback remain enabled. This is a targeted mitigation; the original Windows/OneDrive stall is not yet verified resolved.

## 0.7.5.18

- Keep the tray status window open on focus loss; add an optional always-on-top pushpin in its title bar.

## 0.7.5.17

- Separate inactive full-cache VFS reads from active transfers and stall warnings after 60 seconds without observed progress. Resume normal presentation when bytes increase.
- Retain inactive reads in the status list and numeric diagnostics (schema 4); inactivity cannot establish whether a read request is blocked.
- Preserve upload monitoring and native error diagnostics.

## 0.7.5.16

- Increase the local RC request timeout from two to ten seconds; report RC timeout, transport and response failures separately from native transfer errors.
- Limit completed-transfer history refreshes to once per minute per mount.
- Export numeric VFS downloader cancellation, open/waiter failures, error-counter and recovery observations, including INFO messages; preserve cache activity tracing.
- Root cause of the recurring native download cancellation remains unverified.

## 0.7.5.15

- Classify recent native rclone logs, including up to two rotated logs, locally; export only fixed numeric categories, coverage and HTTP status codes.
- Include new RC error deltas, last RC error categories, waiting uploads and cache read/write activity in diagnostic schema 2.
- Distinguish observed byte inactivity from confirmed transfer/cache errors; retain existing stop/reconnect controls.
- No automatic cache deletion or forced process termination.

## 0.7.5.14

- Detect active transfers with no observed byte progress for 60 seconds.
- Export a bounded numeric-only diagnostic history from Settings > Debug.
- Reduce repeated completed-transfer RC queries after errors and recognize disambiguated local remotes.
- Bound network I/O idle time to two minutes for newly started mounts.
- Add confirmed whole-drive stop and reconnect/retry actions; retain cached data and existing waiting-upload controls.
- Individual active VFS cancellation and permanent discard of pending uploads remain unsupported by the engine RC API.

## 0.7.5.10

- Improve tray animation with a larger green arc and 60 cached frames.
- Move Diagnostics and Debug to the end of settings.

## 0.7.4.10

- Replace tray status submenu with a live, themed activity window.
- Improve tray animation with a green indicator and 32 cached frames.

## 0.7.4.9

- Add animated tray transfer indicator, compact status menu and session-only debug preview.

- Restore the circular Molotov author portrait in About as a bundled image, with the application icon behind it as a fallback.

## 0.7.4.8

- Fix the About tab XAML build error (MC3072): use the settings TabControl SelectionChanged event and ignore child selection events.

## 0.7.4.7

- Rework About with the application icon, author and copyright, project/support links and separate technical and attribution sections; wrap long attribution texts.
- Add a centralized GitHub release check inspired by c2flux, enabled by default, with manual check, version comparison, release notes and browser link. Tray-only startup defers the notification until the window opens.
- Persist the update preference immediately and include it in the setup wizard and settings archives. Keep app release checks separate from Rclone/WinFsp component updates.

## 0.7.4.6

- Integrate Portable Theme Toolkit Core and WPF adapter with bundled JSON presets, portable imports, live preview, save/cancel and reduced motion.
- Keep the existing Fluent appearance modes, native captions and file dialogs; animated backgrounds are limited to the main window.
- Carry the selected imported preset and motion preference in settings archives; restore imported presets without overwriting local files.

## 0.7.4.5

- Use a fixed dark gray native title bar with white text for application windows on Windows 11, independent of the selected content theme.
- Preserve native window controls, Windows high contrast and OS-owned file dialogs.

## 0.7.4.4

- Restore native Windows open, save and folder selection dialogs through the shared AppPathPicker entry point.
- Retain themed application message dialogs, localized titles and filters, cancellation and native overwrite confirmation.
- Document the OS-controlled appearance exception and prohibit custom local file pickers.

## 0.7.4.3

- Route all application message, warning and confirmation dialogs through the shared WPF theme-aware dialog service.
- Replace native file and folder choosers with a shared themed path picker (filters, drive/path navigation, folder creation, ZIP extension and overwrite confirmation).
- Explicitly share the application window style across all WPF views and apply the saved theme before creating any window, including the duplicate-instance notice.
- Localize all new dialog controls; preserve cancellation and explicit confirmation guards.

## 0.7.4.2

- Offer new setup or ZIP recovery before the initial setup wizard.
- Reuse the settings archive import transaction, including credential and password handling; finish setup after successful recovery.
- Offer Rclone provisioning when required for credential recovery; show missing component guidance without repeating the wizard.
- Remove the duplicate ZIP import from the regular wizard; keep raw Rclone configuration import and ordinary settings ZIP import.

## 0.7.4.1

- Add Auto (Windows), Light and Dark appearance modes using the built-in WPF Fluent theme.
- Apply and persist appearance immediately in General settings; preview it in the wizard and restore the saved choice on discard.
- Use live Fluent resources for drive status, surfaces, accents and dialogs; preserve compact layout and include the appearance preference in settings archives.
- Add compatibility and appearance persistence checks.

## 0.7.4.0

- Redesign the main window around three compact tabs and seven grouped settings pages.
- Display each drive with a vector icon, connection status, Crypt indicator, source and direct Explorer/connect/disconnect actions; move secondary and bulk actions into contextual menus.
- Show OneDrive reauthorization and Crypt review directly on the respective account rows.
- Separate component management, configuration protection, diagnostics and application information; keep existing settings, mount safeguards and localization.
- Add mount-row state regression checks and align control heights.

## 0.7.3.6

- Persist all three startup/behavior checkboxes immediately; restore the saved checkbox state on failure.
- Keep unconfirmed cache and backup folder edits separate and label their save button explicitly.
- Honor the tray-start preference for both manual launch and Windows sign-in.

## 0.7.3.5

- Add on-demand stable Rclone and WinFsp update checks alongside installed versions in the setup wizard.
- Prepare available Rclone updates in the wizard draft; offer the official WinFsp download page for manual updates.

## 0.7.3.4

- Show concise Rclone/WinFsp prerequisite status and only offer setup actions for missing or invalid components.
- Verify the selected engine, recheck WinFsp after installation, and gate wizard navigation on prerequisites and required first-run accounts/drives.
- Shorten German and English wizard instructions; validate storage before continuing and align the progress bar with the step count.

## 0.7.3.3

- Remove the About refresh action from the setup wizard and clarify the automatic Rclone download action in both languages.
- Allow engine preparation while drives are connected; retain all live engine, account and final commit safeguards.
- Reuse the verified official download path when replacing a previously prepared wizard engine.

## 0.7.3.2

- Remove invalid WindowStartupLocation style setter that prevented the setup wizard from opening; preserve explicit startup positioning on all windows.

## 0.7.3.1

- Stop requesting directory ownership changes when applying private application ACLs; retain restricted user/SYSTEM access.
- Include the affected directory and Windows error in localized access-protection failures.

## 0.7.3.0

- Store active configuration, engine versions, settings, logs and shipped language catalogs in fixed application subdirectories; copy existing AppData data without deleting the source.
- Add configurable default cache and backup folders; retain existing per-drive cache paths and IDs. Route application recovery backups and the default export location to the selected backup folder.
- Add a six-step setup/review wizard with progress, existing-settings detection, draft account/engine configuration, archive/config import, drive editors and final save/discard. Reuse the settings import transaction for commit and rollback.
- Hide the main-window Cancel button when idle; keep cancellation available during active operations.

## 0.7.2.1

- Initialize tray-only startup without showing the main window.
- Apply and persist language selection immediately; update WPF bindings, drive rows, About and tray labels without restarting mounts.
- Allow ZIP export with active mounts; read credentials from one bounded configuration snapshot. Keep the disconnect requirement for import.

## 0.7.2.0

- Added German and English language catalogs with per-key English fallback and persisted automatic/manual language selection; language changes take effect on full restart.
- Centralized application-owned UI, status, validation, and error messages across WPF and Core; added semantic anchors for language and settings serialization.
- Added ZIP export/import of all saved application settings and drive mappings, with optional WinZip AES-256 password protection.
- Added optional portable Rclone configuration, tokens and Crypt/configuration keys; credential archives require password protection. Imported configuration keys are protected again with current-user Windows DPAPI.
- Added validation, bounded archive reads, backups, rollback on import failure, and checks for localization and archive roundtrips.
- Added SharpZipLib 1.4.2 (MIT) for standard AES-encrypted ZIP support on .NET 10.

Source baseline: `Directory.Build.props` in the supplied archive identified 0.7.1.4 (the uploaded ZIP was named 0.7.1.5).
