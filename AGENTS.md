# rcloneWinLE – mandatory project rules

- Windows/.NET 10/WPF. Project and assembly name: `rcloneWinLE`; namespace: `RcloneWinLE`.
- Analyze the current original files before making minimal changes. No unrelated refactoring.
- `Directory.Build.props` is the single source of the app version. Determine the engine version only from the actual selected binary.
- `DriveMapping` contains no passwords, tokens or duplicate Crypt parameters. These remain in the Rclone configuration.
- `MappingValidation` is the shared source for mapping and backend validation. `MountArguments` owns mount options.
- `EngineManager` owns the active and previous engine paths. Do not store them separately in AppSettings.
- Only the approved authenticated, loopback-only per-mount Rclone RC endpoint is allowed for telemetry and transfer controls. No permanent app HTTP server or WebView. Temporary OAuth callbacks remain exclusively for browser sign-in.
- Approved exception (ANCHOR STATUS_FEED): one read-only named pipe for the current user, no input, no credentials, remote names or RC addresses.
- Approved exception (ANCHOR CHECK_PIPE): a second named pipe for the current user takes check requests (mount letter, relative paths) and only reads; answers carry no credentials, remote names or RC addresses.
- Start native child processes without a shell. Never copy secrets into argv, logs or error output.
- Do not change the live engine/account configuration while mounts are active or reconnections are requested.
- Disconnect normally in a controlled manner. No kill fallback on timeout; never claim process exit confirms all cloud uploads.
- Preserve cache and IDs during edits/updates. No automatic cache deletion; Crypt VFS caches may contain plaintext.
- Fully preserve original Rclone Crypt parameters on import; no retrospective encryption of existing plaintext through a toggle.
- Preserve Apache/MIT licenses and provenance notices. Explicitly identify adaptations/ports.
- UI remains opaque, keyboard-accessible and scalable, without UI-blocking `.Wait()`/`.Result()` calls.
- After changes, check diffs, call sites, bindings, persistence and critical paths; run a Release build and relevant existing checks.
- Report Windows/WinFsp/OneDrive checks as successful only when actually run. A Linux cross-build is not a runtime test.
- Versioning: initial baseline 0.7.1.1; always read the current version from Directory.Build.props; increment the third or fourth component according to scope. Change the second component only with explicit agreement.
- Project structure: source files in the root; subdirectories only for independent modules, tests, scripts, documentation, licenses and Resources (images).
- UX invariant (ANCHOR COMPACT_UI): five main tabs (Drives, Accounts, Live, Tools, Settings), frequent actions directly visible, infrequent drive actions in the row menu. Row actions use the actual clicked record, without prior selection. Group settings by topic; configuration protection only under Security, backup and restore only under Tools, engine management only under Components. Name, letter and remote remain visible in the mapping dialog; cache/network/startup options under Advanced settings. Root means an empty RemotePath (SSOT: DriveMapping.NormalizeRemotePath).
- UX invariant (ANCHOR SETTINGS_APPLY): Settings and Tools share one action bar at the bottom right. Controls hold drafts; persist only through Apply with confirmation, never on change.
- UX invariant (ANCHOR THEMED_DIALOGS): all application-owned dialogs use the active application ThemeMode and the same Window style. Messages, warnings and confirmations exclusively through AppDialogs.Show. ANCHOR NATIVE_PATH_PICKER: local file/folder selection exclusively through AppPathPicker with native Microsoft.Win32 standard dialogs; no custom file picker. The operating system determines their appearance. Browser/UAC/installer dialogs remain OS/external-process UI.

- UX invariant (ANCHOR VISUAL_THEME_HOST): toolkit JSON owns effect definitions; AppSettings stores only selection and motion preference. One main-window scene, no dialog animation; native window frames and file dialogs remain unchanged. Import into themes/, Default has no scene.

- UX invariant (ANCHOR TITLE_BAR_POLICY): centrally set captions of all application-owned WPF windows to #303030 with white text through DWM in ThemePresentation (Windows 11+); content theme remains independent. Windows high contrast and native system dialogs remain system-controlled. No custom window frames.

- UX invariant (ANCHOR APP_RELEASE_CHECK): central app update checks through AppReleaseService, AppIdentity and AppSettings.AutoCheckForUpdates (default true); no engine action or automatic installation. No window on tray startup; status/release notification in About. Set authorship only for app/Core, preserve third-party provenance. Wrap About text.
