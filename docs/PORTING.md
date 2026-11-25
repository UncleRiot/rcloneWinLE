# Adapted original components

## Source baseline

- Supplied by the user: `rclone-ui-main.zip`.
- Version recorded in `package.json` and `src-tauri/Cargo.toml`: **3.7.7**.
- SHA-256 of the unmodified source archive: `13fefea251201089544da03bf75008ed95ee5d213ef922848f3becc001d2a033`.
- Original project: https://github.com/rclone-ui/rclone-ui
- Original license file: unchanged at `licenses/Rclone-UI-Apache-2.0.txt`.

This port is a native C# implementation of selected features. It is not a renamed or complete translation of the React/Tauri project.

| Original file / workflow | rcloneWinLE | Adaptation |
|---|---|---|
| `lib/rclone/interactive.ts` | `RemoteConfigurationService`, `RemoteSetupWindow` | Configuration states and choices through CLI JSON instead of RC; native dialog |
| `lib/rclone/cli.ts` | `RemoteConfigurationService`, `RcloneProcessRunner`, `ConfigSecrets` | Explicit config path, password validation, process environment; DPAPI and application-owned import backup |
| `lib/rclone/mount.ts` | `MountService`, `WindowsIntegration` | Prerequisites and source validation; actual WinFsp file version instead of directory existence alone |
| `lib/rclone/api.ts` mount workflow | `MountArguments`, `MountService` | Explicit letters, isolated per-mapping cache, CLI mount instead of RC `/mount/mount` |
| `lib/rclone/versions.ts`, `common.ts`, `src-tauri/src/zookeeper.rs` | `EngineManager` | Version library, staging/checksums, atomic selection, separate update/rollback path |
| Windows process management in `src-tauri/src/lib.rs` | `WindowsMountHost` | Dedicated hidden console and controlled Ctrl+C instead of normal use of `taskkill /F /T` |

Changes are identified in the relevant source files. Original logos and UI assets were not adopted. The application icon is an original, simple file-drive graphic. No Rclone UI daemon, Tauri, Rust runtime, WebView, Sentry, Commander, Scheduler or Cloudflared is included.

## Engine provenance

The original bundled Windows-amd64 engine was the unmodified **Rclone v1.76.0** (historical distribution; the current source package does not contain a precompiled engine).

- Archive: https://downloads.rclone.org/v1.76.0/rclone-v1.76.0-windows-amd64.zip
- Checksums: https://downloads.rclone.org/v1.76.0/SHA256SUMS
- Archive SHA-256: `8b4fd2737ade4e70c057ef4a49deb7cffe94b0fb9d7587c189d149823f21a1dc`
- `rclone.exe` SHA-256: `acd80683e23151e93bbe0d6ffa74d26e542ec510332f630beecb9944f8d1a623`
- The MIT license was taken from the original included `README.txt` and is stored at `licenses/Rclone-MIT.txt`.

## Primary interface documentation

- Mount and VFS: https://rclone.org/commands/rclone_mount/
- Configuration protocol: https://rclone.org/commands/rclone_config_create/
- Continuing configuration: https://rclone.org/commands/rclone_config_update/
- Configuration encryption: https://rclone.org/commands/rclone_config_encryption_set/
- Obscure through stdin: https://rclone.org/commands/rclone_obscure/
- Engine updates: https://rclone.org/commands/rclone_selfupdate/
- Windows process flags: https://learn.microsoft.com/en-us/windows/win32/procthread/process-creation-flags
- Console signal: https://learn.microsoft.com/en-us/windows/console/generateconsolectrlevent
- Job objects: https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects
- Network mapping: https://learn.microsoft.com/en-us/windows/win32/api/winnetwk/nf-winnetwk-wnetgetconnectionw
