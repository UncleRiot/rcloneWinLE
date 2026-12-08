# Architecture and mandatory boundaries

## Projects

| Project | Responsibilities |
|---|---|
| `rcloneWinLE.Core` | Mapping model and validation, settings, safe CLI calls, mount arguments, engine versions |
| `rcloneWinLE` | WPF/tray UI, Windows integration, account setup, DPAPI, mount processes |
| `rcloneWinLE.Checks` | Platform-independent regression tests and optional real Rclone configuration checks |

The application runs in the signed-in user's context. Elevation would affect drive visibility in ordinary Explorer processes and is not the intended operating mode. WinFsp is installed separately.

## Single sources of truth

- Application version: `Directory.Build.props`.
- Fixed application paths: `AppPaths`; configurable storage paths: `AppSettings.DefaultCacheDirectory`/`BackupDirectory`; mappings inherit the cache root at runtime. Legacy mapping paths are retained only for recovery.
- Language catalogs: `Core/Languages/*.json`, copied to `languages/` during the build and embedded.
- Setup wizard: `SetupWizardWindow` works with a private copy and a separate settings draft. `MainWindow.Wizard` uses the existing import commit and `EngineManager` to apply and roll back the engine selection. Reviewing alone does not change persisted settings. Explicit external OAuth/cloud actions are excluded from this guarantee.
- Mapping identity and cache path: `DriveMapping`.
- Allowed backends, letters and paths: `MappingValidation`.
- Mount options/Explorer label and optional UNC identity: `MountArguments`.
- Active/previous engine: `EngineManager` and its `engine.json`; no second engine field in Settings.
- Crypt parameters and tokens: Rclone's configuration file. The mapping selector chooses an existing profile.
- UI: shared base styles and colors in `App.xaml`; persisted values are loaded from AppSettings.

## Mount lifecycle

1. Validate configuration/mapping and use `lsjson --stat` to verify that the cloud target is a directory.
2. Check whether the drive letter is occupied.
3. Create a hidden Rclone process with its own console and Windows job object.
4. Assign the process to the job before execution, then resume the thread.
5. Detect the drive: fixed-disk mode uses `GetVolumeInformation` to compare against the volume name derived from `DriveMapping.Name`; optional network mode additionally uses `WNetGetConnection` to compare against the unique UNC identity.
6. Monitor the running process. Rclone continues to handle connectivity problems without process exit; no destructive restarts on network changes alone.
7. When disconnecting, disable automatic reconnection and send Ctrl+C to that exact console via a short-lived signal helper. PID and process start time protect against PID confusion.
8. If the drive is not visible after the short startup window, continue process monitoring. After 90 seconds, display an explanatory status and keep checking; later detected mounts automatically appear as connected. No forced termination.

The Explorer display name is `DriveMapping.Name` (SSOT); no separate label configuration. Fixed-disk mode omits the UNC display. In optional network mode, Windows still displays the UNC path. Changes take effect on the next mount, not on running processes.

The job object uses `KILL_ON_JOB_CLOSE` exclusively for cleanup after abnormal application termination. While a mount has not exited, the normal Dispose path refuses to close its job object. Crash cleanup replaces neither upload confirmation nor normal shutdown.

## Engine replacement

Individually stored engine versions are never modified at the location of another installation. A new engine enters staging, is validated and is activated only by atomically replacing the selection. The previous selection is retained for rollback.

Permission to change the engine is checked before staging and again before activation. Running processes, ongoing connection attempts and intended reconnections count as active. The mount service also checks `IsChangingEngine` before every start. Main-window actions are executed sequentially.

## Configuration and secrets

Rclone CLI is started with structured arguments; no shell interprets the values. Inherited `RCLONE_*` variables are removed to prevent another configuration from inadvertently enabling RC, for example. Credentials are set only in the child process where specifically required; the app does not log them. UTF-8 is explicitly configured for stdin/stdout/stderr.

New OneDrive setup uses Rclone's `--non-interactive` state machine. A `ConfigStep` is complete only when `State` is empty and there is no error. Selection lists return the actual `Value` fields rather than displayed ordinal numbers.

For Crypt `--all`, the general Rclone configuration step writes password answers differently from some post-configuration steps. Therefore, the port first uses `rclone obscure -` via stdin for `IsPassword`. The resulting answer is then passed through the process environment. Rclone file encryption is additionally applied to the configuration file. Windows DPAPI protects its key.

Imports operate on an application-owned staging copy. Replacement occurs only after successful reading and validation of at least one supported OneDrive profile. The source file and other configuration sections remain untouched. Before import, the previous configuration and its corresponding key are backed up together.

## Limitations

- Not a Files-on-Demand/offline synchronization client or a general Rclone commander.
- No automatic upload of the entire local OneDrive collection.
- RC observes the queue and cache paths but does not certify cloud consistency. Active VFS transfers cannot be individually stopped. Queue expiry and bandwidth limits do not discard cached writes.
- No implicit encryption of existing plaintext files when changing a mapping.
- A successful command/version probe is not a complete compatibility certification.
- Online performance, resource usage, Windows signals, UI scaling and OAuth require real Windows tests.

## Portable visual themes

ANCHOR VISUAL_THEME_HOST: `MainWindow.VisualTheme.cs` owns the single opt-in WPF backdrop and its lifecycle; Fluent remains the control palette and `ThemePresentation` owns the native caption and catalog access. Built-in JSON resources and portable `themes/*.json` are the visual definitions. AppSettings owns only the selected ID and reduced-motion option. `SettingsArchive` optionally carries the selected imported JSON as `theme.json`; the import transaction never replaces existing preset files and removes newly imported files on failure. Default and high contrast allocate no scene.

## App release checks

ANCHOR APP_RELEASE_CHECK: `AppIdentity` derives the app version and author from assembly metadata, and owns public project URLs. `AppReleaseService` reads GitHub releases, compares numeric three/four-part versions and prereleases, and validates release links. `AppSettings.AutoCheckForUpdates` is the sole persisted preference (default true), included in ordinary settings and ZIP archives. The main window shares the service between startup and About; a tray-only start never opens a notification window until the user opens the main window. No installation or engine changes are performed. The About design and release-check behavior are adapted from the public c2flux project (`AboutForm.cs`, `GitHubUpdateService.cs`, `AppSettings.cs`, `MainForm.cs` and `AppConstants.cs`); the WPF layout uses existing theme resources.
