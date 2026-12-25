# rcloneWinLE

A lightweight, portable native Windows application built with .NET 10 and WPF for mounting OneDrive as local drives. Selected workflows from **Rclone UI 3.7.7** have been adapted to C#. Rclone remains the independently replaceable engine, while WinFsp provides the Windows drive integration.

**Author:** Daniel Capilla (UncleRiot) · [GitHub](https://github.com/UncleRiot/rcloneWinLE) · [Support / issues](https://github.com/UncleRiot/rcloneWinLE/issues) · [Ko-fi](https://ko-fi.com/uncleriot)


<img width="671" height="396" alt="grafik" src="https://github.com/user-attachments/assets/5b1ffa30-ef24-47f6-8f0a-e70ac9f74c5b" />


<img width="501" height="258" alt="grafik" src="https://github.com/user-attachments/assets/45f36aa8-0d09-41d3-befa-cdb08fe2863e" />



## Getting started

The source distribution contains the complete application source, not a compiled application or an Rclone engine. The solution `rcloneWinLE.slnx` and WPF startup project `rcloneWinLE.csproj` are in the project root alongside the application sources. `Core/` contains the separate core module, `Tests/` contains the checks, and `Resources/` contains the application icon.

1. On Windows with the .NET 10 SDK, open `rcloneWinLE.slnx` or run `dotnet build rcloneWinLE.slnx -c Release`.
2. Drive mapping requires WinFsp and an available Rclone engine. The application can download or import Rclone.
3. Under **Accounts**, sign in to a OneDrive account or import an existing `rclone.conf`.
4. Under **Drives**, add a mapping and select **Connect**.

Official prerequisites and documentation:

- [.NET Desktop Runtime 10](https://dotnet.microsoft.com/download/dotnet/10.0)
- [WinFsp](https://winfsp.dev/rel/)
- [Rclone mount documentation](https://rclone.org/commands/rclone_mount/)

The project is in development. See `docs/VALIDATION.md` for historical build/test results and outstanding Windows, WinFsp and OneDrive acceptance tests. The historical results do not validate the latest source changes.

## Features

- Multiple configurable drive mappings, drive letters A–Z, individual labels and cloud subfolders.
- OneDrive and Rclone Crypt support, with decrypted access to Crypt files. The selected profile determines the mode; there is no second, conflicting Crypt configuration.
- Import existing Rclone configurations, including Crypt passwords, salts, encoding and filename parameters, without modifying the source file.
- Create OneDrive accounts using Rclone's original configuration state machine. Sign in through the system browser and complete account and drive selection in WPF.
- Create Crypt profiles with a dedicated OneDrive target folder, password, optional salt and filename/directory-name options. Nonempty targets are rejected for new Crypt setups; import the original configuration for existing encrypted data.
- Browse cloud folders or enter paths manually.
- File cache: uploads are always buffered; a download cache is optional and on by default. Size and retention are set under Settings → Folders → Cache settings. All mappings inherit the central cache folder; each mapping ID has its own subdirectory. Existing recovery paths remain until an offline migration is proven safe.
- Read-only mode, per-mapping automatic connection, bounded reconnection after an Rclone process exits, Windows startup and system tray operation.
- Per-mount diagnostic logs and version information for the app, active engine, WinFsp, .NET and process architecture.
- Independent engine updates, import of another Rclone executable and rollback to the previous engine, separate from account configuration, cache and app.

## Processes and networking

The application starts a hidden `rclone mount` process for each connected drive. Each owned mount uses an authenticated local-only RC endpoint for telemetry, queued upload scheduling and process-wide bandwidth limits. There is no permanent application HTTP server. Rclone's built-in OAuth flow may open a temporary local callback listener **during browser sign-in**. The OAuth callback is independent of the per-mount RC endpoint.

Active mount processes remain running during a network interruption; Rclone handles its own connection retries. If a process exits and reconnection is enabled, the app attempts up to five restarts with increasing delays. Errors and exhausted retries are shown on the mapping.

A Windows job object cleans up the application's own mount processes if the app terminates abnormally. This is crash cleanup, not a guarantee of lossless shutdown. Normal **Disconnect/Exit** sends Ctrl+C to the private Rclone console and does not resort to forced termination on timeout.

## Write cache and safe disconnection

Disabling the file cache still requires memory and metadata. Some applications require Writes or Full for write access. A Crypt connection's VFS cache contains decrypted data; encrypting the cloud folder does not encrypt the local cache.

The cache size is a target. Open files or pending uploads can exceed it. Completion of an Explorer copy operation or termination of an Rclone process does not confirm that all cached writes have reached OneDrive.

Close open files and allow transfers to complete before disconnecting. The tray uses actual RC transfer and queue data and recent cached-handle I/O traces. Neither a quiet queue nor disconnecting certifies cloud consistency. Running VFS transfers cannot be cancelled individually; queued uploads can be deferred for 15 minutes or made eligible immediately. The bandwidth limit is per mount. Cache files are never deleted when disconnecting, removing a mapping or switching engines. Pending VFS data requires the same configuration, mapping ID and cache to resume. If uncertain, leave the app running in the tray.

## Configuration and protection

Application data is stored beside `rcloneWinLE.exe`. The program directory must be writable by the Windows user running the application. WinFsp and Windows startup registration remain system-managed. Existing data from `%LOCALAPPDATA%\rcloneWinLE` is copied into the new structure on first startup; the old data is not automatically deleted.

| Path | Contents |
|---|---|
| `Settings/settings.json` | Mappings and application settings, without account passwords |
| `config/rclone.conf` | Original Rclone configuration, encrypted using Rclone |
| `config/password.dpapi` | Configuration key protected by Windows DPAPI for the current user |
| `engines/engine.json` | Active and previous engine selection |
| `engines/v<Version>-<Hash>/` | Independently managed engine files |
| `languages/` | English and German catalogs (embedded English fallback) |
| `logs/` | Bounded, rotating mount logs |
| `cache/` | Central cache, isolated mapping-ID subdirectories |
| `backups/` | Configurable default backup location; configuration/DPAPI, settings and mapping history |
| `themes/` | Imported visual theme definitions |

On interactive first startup, choose new setup or ZIP recovery. The wizard runs for new setup and can also be opened from Settings at any time. Its six pages cover General, Engine/WinFsp, Accounts/Crypt, Storage locations, Drives and Completion. Existing values are prefilled. The local configuration draft and any newly prepared engine remain separate until confirmation; reviewing without saving does not write settings. Microsoft sign-in and creating a Crypt target can have external effects that cannot be undone by discarding the local draft. Configuration changes require disconnected drives; review is possible while drives are connected.

Legacy paths with dirty or unverified cache metadata remain recovery paths. After uploads finish, disconnect all drives and apply the cache setting under Settings → Folders again. Clean offline cache migration retains the original files and never overwrites a conflicting dirty destination. Cache modes and limits remain per drive. Settings → General shows actual VFS paths when RC can verify them. Backups are stored in private subdirectories of the selected backup location (Windows ACL support required). The default cache and backup paths are included in settings exports. Moving the application directory to another user or computer does not make the DPAPI key portable; use a backup from Tools → Backup instead.

Data directories have restricted user permissions. The configuration key is not stored in a plaintext file or passed in command-line text. The app does not log configuration output or passwords. Rclone mount logs may contain filenames and directory names.

A raw Rclone configuration import replaces the **entire application-owned** Rclone configuration; it does not merge it automatically. Mappings are retained and must subsequently point to valid profile names. Before replacement, the existing configuration and its DPAPI key are backed up together. A backup is complete when `backup-complete.txt` exists. To restore it manually, exit the app and use the same Windows user: copy `rclone.conf` and, if present, `password.dpapi` from the same backup together. If no password file was backed up, do not leave an unrelated old password file active. DPAPI is not a device-independent credential export.

If a DPAPI file is damaged or cannot be decrypted by another Windows user, recovery in this version is manual: exit the app, back up the entire `config` directory, remove the unusable `password.dpapi` from the active directory, and import the original configuration again using its known password. This does not recover an unknown previous configuration key.

## Engine versions and updates

**Components** reads the active engine version from `rclone version`; the app version comes from compiled project metadata. A separately supplied engine can still be imported. The source package does not contain a precompiled engine. Engine versioning is independent of application versioning.

The initial download verifies the official ZIP against the `SHA256SUMS` file obtained via HTTPS. This is an integrity check, not an additional independent signature verification. Later updates use Rclone's own `selfupdate --stable --output <Staging>` and its verification logic. The new file is activated only after successful version and command checks; the previous file is retained. A functional probe cannot guarantee that every future Rclone version is free of defects.

Updates and configuration changes are blocked while mounts are running or reconnections are pending. There is no automatic background updater for the engine.

Under **Settings → About rcloneWinLE**, the app displays author Daniel Capilla (UncleRiot), project links, version information and third-party licenses. Automatic app update checks are enabled by default and query GitHub releases at startup and when opening About. They are independent of engine updates and can be disabled or triggered manually. An update notification links to the release page; it does not install anything automatically. Tray startup does not open an additional window.

## Building from source

The .NET 10 SDK is required. WPF requires Windows at runtime; Windows targeting also permits building on Linux. The projects use the official .NET/WindowsDesktop reference packages and SharpZipLib for AES ZIP support.

```powershell
dotnet build rcloneWinLE.slnx -c Release
dotnet run --project Tests/rcloneWinLE.Checks.csproj -c Release
# Additional real Rclone configuration checks, without a cloud account:
dotnet run --project Tests/rcloneWinLE.Checks.csproj -c Release -- --rclone C:\Tools\rclone.exe
# Publish the Windows x64 application:
dotnet publish rcloneWinLE.csproj -c Release -p:PublishProfile=FolderProfile
```

Alternatively, open `rcloneWinLE.slnx` in a Visual Studio version that supports .NET 10. `rcloneWinLE.csproj` in the project root is the startup project. If a bootstrap engine was not copied into a custom build, download or import the engine under **Settings → Components**.

The supplied FolderProfile publishes to `artifacts/win-x64` without deleting existing files. For an existing installation, select its actual application directory as the publish destination before publishing; do not enable deletion of existing files. Close the application and finish pending transfers first. A different destination is a separate portable installation and does not automatically inherit settings or credentials. Back up the existing portable data before replacing files.

For architecture and provenance, see `docs/ARCHITECTURE.md`, `docs/PORTING.md`, `NOTICE.txt` and `licenses/`.

### OneDrive drive identification

When signing in again, the dialog displays full drive IDs returned by Rclone alongside drive names. The existing `drive_id` is read from the local configuration before authentication and preselected if offered. A different selection requires explicit confirmation. The drive URL returned by the Rclone backend in the next step remains visible before completion. A drive ID identifies a drive, not necessarily its human owner.

### Explorer display and delayed mounting

The mapping label is the single source of truth for the visible volume name. The default is a fixed disk, for example `OneDrive (O:)`, without a network UNC path. The previous network-drive display can be enabled per mapping; Windows then also displays the UNC path. Network mode retains a unique share ID.

If a mount is not visible after 30 seconds, the same Rclone process continues to be monitored. After 90 seconds, the status explains that the mount is still pending without stopping the process. Later success is detected automatically. No measured time savings are claimed.

Rclone's unsupported-symlink warning is not blindly bypassed with `--links`, because the semantic consequences would need to be checked. For OneDrive write access, Rclone recommends Writes or Full cache mode; existing user settings are not changed without consent.

## Reviewing a Crypt profile (diagnostics)

Under **Accounts**, select **Review Crypt** for an existing Crypt profile. The app reads its encrypted internal `rclone.conf` through the Rclone engine using the protected Windows key and displays only the Crypt target and filename/directory-name modes. Missing fields are shown using the Rclone defaults `standard` and `true`. Secrets are not displayed.

For an existing Linux configuration, the settings must match exactly, for example `obfuscate` and `false` if configured there. Disconnect all mounts before making changes. **Save changes** requires confirmation and backs up `rclone.conf` and the DPAPI key. Only `filename_encryption` and `directory_name_encryption` are updated; the Crypt password, salt and target are preserved. The app then compares all other original fields. Cloud files are not converted, and the Linux configuration is not written to.

## User interface

- **First startup:** New setup or restore a backup. Restore accepts the backup ZIP and its password. If the engine is missing, Rclone can be configured for recovery. Successful import does not require the regular wizard. Missing components are shown under Components. The regular wizard does not include ZIP import; it remains available under Security & backup.
- **Drives:** Connect, disconnect or open a drive in Explorer directly from its row. Edit, test and remove are in the three-dot menu. Colored drive/status icons and a lock indicate connection and Crypt status.
- **Accounts:** Sign in to a new OneDrive account or import an existing `rclone.conf`. Reauthorization or Crypt review is available directly in the relevant profile row.
- **Live:** current transfers, the same view as the tray window with more room.
- **Tools:** Backup (create, restore, reminder) and Logs (completed transfers: date and time, direction, account and cloud path) and Debug.
- **Folders:** Settings → Folders holds the data folder (settings, configuration, engines, logs, themes), the cache folder and the backup folder.
- **Settings:** General (including the cache folder), Security, Components, Setup wizard and About rcloneWinLE.
- **Appearance:** Auto (Windows), Light or Dark under Settings → General. Changes apply immediately; in the wizard they are previewed until confirmation. The selection is backed up with other settings.
- **Drive setup:** Name, letter and account/profile first. Root clears the cloud folder field to use the entire OneDrive or Crypt profile. Cache, automatic connection, network display and read-only mode are under Advanced settings.
- The UI redesign preserves the mapping data model, encryption parameters, stored settings and engine control.

Historical packaging note: the earlier bundled executable under `app/` predates the UI redesign. To use the updated UI on Windows, rebuild or publish the current source. See the validation document for outstanding Windows checks.

### Dialogs and appearance (0.7.4.4)

- Application-owned dialogs use the selected WPF theme (Light, Dark or Auto) and centralized language catalogs. Local file and folder selection uses only native Windows dialogs through AppPathPicker. Windows controls their appearance, which may differ from the forced application theme.
- Browser, Windows UAC and installer dialogs are displayed by external processes and are not controlled by the application theme.

### Data folder

Settings → Folders can move the data folder. The choice is kept in `data-root.txt` beside the executable; delete that file to return to the application folder. Changing it moves the data into an empty target; cache and backups remain where they were.

### Development: using an installation's data

`rcloneWinLE.exe --data "X:\path\to\installation"` uses that installation's `Settings`, `config`, `engines`, `logs` and `themes`. Quit the installed app first. The last five states of settings, configuration and DPAPI key are kept in the backup folder as `rcloneWinLE-data-*`. Windows autostart is not changed. The cache has no backup: do not test with uploads pending.

### Language and portable settings

- `Core/Languages/en.json` and `Core/Languages/de.json` contain centralized application strings. English is the per-key fallback. Define new keys in the English catalog first, then translate them; placeholders must match. Catalogs are embedded as Core resources. `L.Text` and `LocExtension` use the same source. Language is loaded before the WPF UI starts; settings pages take effect only after **Apply** and its confirmation (since 0.7.5.22).
- Tools → Backup: a password protected (AES-256) ZIP with saved settings and mappings (including IDs, cache/startup options and language), accounts including keys, and all imported themes, written to the backup folder together with the transfer log. Restoring asks before an rclone engine or WinFsp is installed. The 3 newest backups are kept; other files are never deleted. Optional reminder after a chosen number of starts (default 20); there are no automatic backups. Creating a backup works with active mounts; restoring requires all drives to be disconnected. Older settings-only archives can still be restored. Engine, cache contents, diagnostic logs and backup history stay local. Review local paths when moving to another device.
- An import replaces app settings; Rclone configuration is replaced only if account restoration is explicitly selected. Disconnect all drives first. A configured Rclone engine is required to validate an imported account configuration. The Rclone configuration key is transported only within the AES ZIP, not as DPAPI ciphertext, and is protected again for the target user on import. The ZIP password is never passed to Rclone. On failure, the previous configuration, settings and startup registration are restored where possible; local backups are retained.
- ZIP AES: [SharpZipLib 1.4.2 (MIT)](https://www.nuget.org/packages/SharpZipLib/1.4.2). External Rclone/Windows messages, protocol values, usernames, paths and external system-dialog captions are not part of the app language catalog.

### Visual themes (Portable Theme Toolkit)

Under Settings → General, select a visual preset, preview it and choose Apply or Discard.
Default restores the ordinary Fluent appearance; Auto/Light/Dark continue to control native control colors and application dialogs. The toolkit backdrop is limited to the main window, with a muted background and no independent per-control animation. Native Windows file dialogs and the fixed dark caption remain unchanged.

- Sixteen bundled presets, validated JSON imports under `themes/` (relative to the executable), reduced motion and 20 FPS target. Hidden, minimized and inactive windows pause animation. Windows high contrast disables the backdrop; Windows animation preference also applies.
- Selected imported JSON accompanies settings ZIPs; other imported presets are library assets and can be copied separately. An older archive without a selected imported preset falls back to Default if the ID is unavailable.
- The shared WPF adapter does not implement actual native glass/desktop blur or every legacy GlueDock effect. See `ThemeToolkit/PROVENANCE_LICENSE.md` and `licenses/` for source provenance and original licenses.
- Build with .NET 10; run `dotnet run --project Tests/rcloneWinLE.Checks.csproj` and `dotnet run --project ThemeToolkit/Library/PortableThemes.Tests/PortableThemes.Tests.csproj`. Verify animation, contrast, DPI, keyboard interaction and tray pause on Windows.
