# Changelog

## Unreleased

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
