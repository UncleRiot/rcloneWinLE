# Übertragene Originalbestandteile

## Ausgangsstand

- Vom Benutzer bereitgestellt: `rclone-ui-main.zip`.
- Versionsangabe aus `package.json` und `src-tauri/Cargo.toml`: **3.7.7**.
- SHA-256 des unveränderten Ausgangsarchivs: `13fefea251201089544da03bf75008ed95ee5d213ef922848f3becc001d2a033`.
- Originalprojekt: https://github.com/rclone-ui/rclone-ui
- Original-Lizenzdatei: unverändert unter `licenses/Rclone-UI-Apache-2.0.txt`.

Die Portierung ist eine native C#-Umsetzung ausgewählter Funktionen. Sie ist keine Umbenennung oder vollständige Übersetzung des React-/Tauri-Projekts.

| Originaldatei / Ablauf | rcloneWinLE | Anpassung |
|---|---|---|
| `lib/rclone/interactive.ts` | `RemoteConfigurationService`, `RemoteSetupWindow` | Konfigurationszustände und Choices über CLI-JSON statt RC; nativer Dialog |
| `lib/rclone/cli.ts` | `RemoteConfigurationService`, `RcloneProcessRunner`, `ConfigSecrets` | Explicit config path, Passwortprüfung, Prozessumfeld; DPAPI und app-eigene Importsicherung |
| `lib/rclone/mount.ts` | `MountService`, `WindowsIntegration` | Voraussetzungen und Quellprüfung; tatsächliche WinFsp-Dateiversion statt nur Ordnerexistenz |
| `lib/rclone/api.ts` Mount-Ablauf | `MountArguments`, `MountService` | Explizite Buchstaben, isolierter Cache pro Mapping, CLI-Mount statt RC `/mount/mount` |
| `lib/rclone/versions.ts`, `common.ts`, `src-tauri/src/zookeeper.rs` | `EngineManager` | Versionsbibliothek, Staging/Prüfsummen, atomare Auswahl, separater Update-/Rollback-Pfad |
| Windows-Prozessverwaltung in `src-tauri/src/lib.rs` | `WindowsMountHost` | Eigene versteckte Konsole und kontrolliertes Ctrl+C statt normalem `taskkill /F /T` |

Die Änderungen sind in den betroffenen Quelldateien bezeichnet. Original-Logos und UI-Assets wurden nicht übernommen. Das App-Symbol ist eine eigene einfache Dateilaufwerk-Grafik. Kein Rclone-UI-Daemon, Tauri, Rust-Laufzeit, WebView, Sentry, Commander, Scheduler oder Cloudflared wird mitgeliefert.

## Engine-Herkunft

Mitgeliefert wird die originale, unveränderte Windows-amd64-Engine **Rclone v1.76.0**.

- Archiv: https://downloads.rclone.org/v1.76.0/rclone-v1.76.0-windows-amd64.zip
- Prüfsummen: https://downloads.rclone.org/v1.76.0/SHA256SUMS
- Archiv-SHA-256: `8b4fd2737ade4e70c057ef4a49deb7cffe94b0fb9d7587c189d149823f21a1dc`
- `rclone.exe` SHA-256: `acd80683e23151e93bbe0d6ffa74d26e542ec510332f630beecb9944f8d1a623`
- Die MIT-Lizenz wurde aus dem enthaltenen Original-`README.txt` übernommen und steht unter `licenses/Rclone-MIT.txt`.

## Primärdokumentation der Schnittstellen

- Mount und VFS: https://rclone.org/commands/rclone_mount/
- Konfigurationsprotokoll: https://rclone.org/commands/rclone_config_create/
- Konfiguration fortsetzen: https://rclone.org/commands/rclone_config_update/
- Konfigurationsverschlüsselung: https://rclone.org/commands/rclone_config_encryption_set/
- Obscure über stdin: https://rclone.org/commands/rclone_obscure/
- Engine-Aktualisierung: https://rclone.org/commands/rclone_selfupdate/
- Windows-Prozessflags: https://learn.microsoft.com/en-us/windows/win32/procthread/process-creation-flags
- Konsolensignal: https://learn.microsoft.com/en-us/windows/console/generateconsolectrlevent
- Jobobjekte: https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects
- Netzwerkzuordnung: https://learn.microsoft.com/en-us/windows/win32/api/winnetwk/nf-winnetwk-wnetgetconnectionw
