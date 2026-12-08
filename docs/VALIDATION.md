# Addendum 0.7.4.7 – About and application updates

Static checks: project/XAML XML, catalog keys and format placeholders, main-window event handlers, About bindings, settings hooks and delta ZIP. `dotnet build rcloneWinLE.slnx -c Release` could not be run (`dotnet: command not found`). Added C# checks for version comparisons, drafts, release URLs, empty releases, defaults and ZIP roundtrips were not executed. Windows acceptance tests: attribution at small window sizes and 100/150/200% DPI, theme/language, GitHub available/unreachable, update notifications, disabled checks, tray startup and restoring the setting.

# Addendum 0.7.4.4 – Native file selection

Static checks: nine existing call sites for the three unchanged AppPathPicker methods, native dialog types and confirmation options, version XML and delta ZIP. No .NET SDK available; build and Windows runtime tests remain outstanding. Windows acceptance tests: open/save/folder selection, cancellation, overwrite, ZIP extension, UNC and appearance in Light/Dark/Auto. Native dialogs may differ from the forced application theme.

# Addendum 0.7.4.3 – Dialog theme

Static checks: XAML XML, language catalogs and placeholders, replacement of all native message and file-selection calls, shared window resources and ZIP contents. No .NET SDK in the development environment; build and Windows runtime tests remain outstanding.

Windows acceptance tests: Light/Dark/Auto with opposing Windows application themes, import/export dialogs, ZIP overwrite/cancellation, first startup and duplicate instance, wizard preview and discard, account/Crypt dialogs, local drives and UNC paths, folder creation, invalid path input, Escape/keyboard navigation and 100/150/200% DPI. Confirmations must never execute the action when Escape is pressed or the window is closed. External system/browser dialogs are not application UI.

# Addendum 0.7.3.0

Static checks: XAML/project XML, German/English language keys and format placeholders, main-window event handlers, wizard keys, delta archive. The .NET 10 SDK and Windows/WinFsp are unavailable in this development environment. The build and expanded automated checks were not executed. The results below refer exclusively to the historical version.

Additional Windows acceptance tests: copy existing data from AppData after restart (retain original); wizard first startup without live engine changes before confirmation; open the existing wizard and exit without saving; discard or apply changes with and without engine/account changes; test a backup path on another disk; test import/commit failures and restoring the previous engine selection; restore new storage paths from a ZIP; active mounts must continue during review-only operation.

> Historical test results for the original 0.1.0 version; they do not validate the later 0.7.1.2 version.

> Addendum (mount detection/Explorer display): the build and 74 checks documented below refer to the original 0.1.0 version, not the subsequent source correction. XML, structure and ZIP were checked for that correction; build and actual Windows/WinFsp tests remained outstanding.

# Verification – rcloneWinLE 0.1.0

As of **2026-11-18**. Implementation and demonstrated validation are reported separately.

## Actually executed

| Check | Result / scope |
|---|---|
| Clean full Release rebuild | Successful; 0 warnings, 0 errors |
| Framework-dependent Windows x64 publish | Successful; generated `rcloneWinLE.exe`, app/Core DLLs and runtime/dependency manifests |
| Automated checks | **74 passed**; complete output in `Checks.txt` |
| Real engine for configuration checks | Rclone v1.76.0 Linux amd64; no user accounts used |
| Windows engine in package | Official v1.76.0 amd64 ZIP checked against SHA256SUMS; unmodified EXE in package |
| XAML/project XML | Syntax checked for 11 files; WPF XAML also compiled in application build |
| Final review | No implementation placeholders; license files and provenance mapping present |

Build environment: **Linux**, .NET SDK **10.0.404**, .NET/WindowsDesktop reference packages **10.0.15**. The Windows build used cross-targeting. An initial parallel solution build failed without a compiler diagnostic; compiler-server connections through local pipes are restricted in this environment. The documented final build succeeded with one MSBuild node and shared compilation disabled.

```text
dotnet build rcloneWinLE.slnx --configuration Release --target Rebuild --nologo -m:1 -p:UseSharedCompilation=false
dotnet publish rcloneWinLE.csproj --configuration Release --runtime win-x64 --self-contained false --nologo -m:1 -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false
dotnet run --project Tests/rcloneWinLE.Checks --configuration Release --no-build -- --rclone <verified local rclone executable>
```

### Risks covered

- Backend/Crypt chains, cycles, invalid/duplicate drive letters, relative paths, invalid JSON values.
- Mount arguments without shell, opt-in authenticated loopback RC for owned mounts, isolated cache identities and read-only mode.
- Settings roundtrip, atomic replacement with backup, handling an unknown future schema without modifying it.
- Removal of inherited Rclone environment variables and termination/reaping of CLI children on timeout.
- Version detection, checksum and capability rejection, intact active engine after failure, busy checks before and after staging, version manifest and rollback. These engine-switch checks use a **fake runner** and synthetic PE files that are not executed.
- Windows argument quoting, helper routing, native structure sizes and status/Dispose of an unused mount service. **No Windows APIs were executed on Linux**.
- Real noninteractive Crypt configuration workflow, Unicode password/salt, `obscure` transport, preventing name collisions, import preserving Crypt parameters and import rollback. **Cloud directory listings and mkdir are simulated for these tests**; other configuration commands run against the real Rclone engine.
- Separately verified Rclone configuration encryption/decryption workflow using `RCLONE_PASSWORD_COMMAND` and `RCLONE_CONFIG_PASS`.

## Not executed / Windows acceptance outstanding

The following require Windows with WinFsp and a signed-in OneDrive test account; they must not be considered passed:

1. WPF UI startup, tray menu, keyboard interaction and layout at 100/150/200% DPI.
2. First startup with bootstrap engine, file encryption and DPAPI key in the actual Windows process; restart with decryption.
3. OAuth sign-in, OneDrive selection, filesystem/network paths and WinFsp detection.
4. At least two freely chosen drive letters simultaneously, including an existing Crypt profile; read/copy/rename/write/delete using disposable test files only.
5. Hidden console startup, expected UNC mapping, controlled Ctrl+C, no unrelated Rclone processes affected.
6. Off/Minimal/Writes/Full write cache with open files, delayed uploads, reconnection and privacy of the local plaintext cache.
7. Network interruption, standby/resume, process exit and bounded reconnection attempts.
8. Normal exit, actual stop timeout, Windows sign-out and crash cleanup by the job object.
9. Online engine update and rollback on Windows; changes must remain blocked with an active mount.
10. Resource measurement. No RAM/CPU/speed benchmarks or demonstrated advantages over Rclone UI are available.

Files in the application directory are not signed with a commercial code-signing certificate. The application and WinFsp were not installed in the development environment or run on the user's computer.
