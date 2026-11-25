# Architektur und verbindliche Grenzen

## Projekte

| Projekt | Verantwortlich für |
|---|---|
| `rcloneWinLE.Core` | Mapping-Modell und Validierung, Settings, sichere CLI-Aufrufe, Mount-Argumente, Engine-Versionen |
| `rcloneWinLE` | WPF-/Tray-Oberfläche, Windows-Integration, Kontoeinrichtung, DPAPI, Mount-Prozesse |
| `rcloneWinLE.Checks` | Plattformunabhängige Regressionstests und optionale echte Rclone-Konfigurationsprüfungen |

Die App läuft im angemeldeten Benutzerkontext. Eine Erhöhung würde die Sichtbarkeit der Laufwerke in normalen Explorer-Prozessen beeinträchtigen und ist nicht der Betriebsmodus. WinFsp wird separat installiert.

## Zentrale Quellen

- App-Version: `Directory.Build.props`.
- Feste Anwendungspfade: `AppPaths`; konfigurierbare Speicherpfade: `AppSettings.DefaultCacheDirectory`/`BackupDirectory` und `DriveMapping.CacheDirectory`.
- Sprachkataloge: `Core/Languages/*.json`, beim Build nach `languages/` kopiert und eingebettet.
- Einrichtungsassistent: `SetupWizardWindow` arbeitet mit einer privaten Kopie und einem separaten Settings-Entwurf. `MainWindow.Wizard` nutzt den vorhandenen Import-Commit und `EngineManager` für die Übernahme und Rücknahme der Engine-Auswahl. Ein Prüflauf ändert keine persistierten Einstellungen. Explizite externe OAuth-/Cloud-Aktionen sind davon ausgenommen.
- Mapping-Identität und Cache-Pfad: `DriveMapping`.
- Erlaubte Backends, Buchstaben und Pfade: `MappingValidation`.
- Mount-Optionen/Explorer-Label und optionale UNC-Identität: `MountArguments`.
- Aktive/vorherige Engine: `EngineManager` und seine `engine.json`; kein zweites Engine-Feld in Settings.
- Crypt-Parameter und Tokens: Rclones Konfigurationsdatei. Der Mapping-Umschalter wählt ein vorhandenes Profil.
- Oberfläche: gemeinsame Grundstile und Farben in `App.xaml`; persistierte Werte werden aus AppSettings geladen.

## Mount-Lebenszyklus

1. Konfiguration/Mapping validieren und Cloud-Ziel mit `lsjson --stat` als Verzeichnis prüfen.
2. Belegung des Laufwerksbuchstabens prüfen.
3. Einen verborgenen Rclone-Prozess mit eigener Konsole und eigenem Windows-Jobobjekt anlegen.
4. Vor der Ausführung dem Job zuordnen; anschließend den Thread fortsetzen.
5. Laufwerkserkennung: fester Datenträgermodus mit `GetVolumeInformation` gegen den aus `DriveMapping.Name` abgeleiteten Volumenamen; optionaler Netzwerkmodus zusätzlich mit `WNetGetConnection` gegen die eindeutige UNC-Identität.
6. Laufenden Prozess überwachen. Erreichbarkeitsprobleme ohne Prozessende löst weiterhin Rclone; keine destruktiven Neustarts auf bloßen Netzwerkwechsel.
7. Beim Trennen automatische Wiederverbindung deaktivieren und über einen kurzlebigen Signalhelfer Ctrl+C an genau diese Konsole senden. PID und Prozessstartzeit schützen vor PID-Verwechslung.
8. Falls das Laufwerk nach dem kurzen Startfenster nicht sichtbar ist, die Prozessüberwachung fortführen. Nach 90 Sekunden einen erklärenden Status anzeigen, aber weiter prüfen; später erkannte Mounts automatisch als verbunden melden. Kein erzwungenes Beenden.

Explorer-Anzeigename ist `DriveMapping.Name` (SSOT); keine separate Namenskonfiguration. Im festen Datenträgermodus entfällt die UNC-Anzeige. Im optionalen Netzwerkmodus bleibt sie Windows-bedingt sichtbar. Die Umstellung erfolgt beim nächsten Mount, nicht an laufenden Prozessen.

Das Jobobjekt besitzt `KILL_ON_JOB_CLOSE` ausschließlich zur Bereinigung bei einem abnormalen App-Ende. Solange ein Mount nicht beendet ist, verweigert der normale Dispose-Pfad das Schließen seines Jobobjekts. Eine Absturzbereinigung ersetzt weder Upload-Bestätigung noch normale Abschaltung.

## Engine-Austausch

Einzeln gespeicherte Engine-Versionen werden nie am Ort einer fremden Installation verändert. Eine neue Engine gelangt zunächst in Staging, wird geprüft und erst anschließend durch atomaren Austausch der Auswahl aktiviert. Die vorherige Auswahl bleibt zum Rollback erhalten.

Die Änderungsfreigabe wird vor Staging und erneut vor Aktivierung geprüft. Laufende Prozesse, Verbindungsaufbau und beabsichtigte Wiederverbindungen zählen als aktiv. Der Mount-Dienst prüft gleichzeitig `IsChangingEngine` vor jedem Start. Hauptfensteraktionen werden nacheinander ausgeführt.

## Konfiguration und Geheimnisse

Rclone CLI wird mit strukturierten Argumenten gestartet; keine Shell interpretiert die Werte. Geerbte `RCLONE_*`-Variablen werden entfernt, damit eine fremde Konfiguration z. B. nicht unbeabsichtigt RC aktiviert. Zugangsdaten werden nur gezielt im Kindprozess gesetzt; die App protokolliert sie nicht. UTF-8 ist für stdin/stdout/stderr ausdrücklich eingestellt.

OneDrive-Neueinrichtung verwendet Rclones `--non-interactive`-Zustandsmaschine. Ein `ConfigStep` ist nur dann abgeschlossen, wenn `State` leer ist und kein Fehler vorliegt. Auswahllisten liefern die tatsächlichen `Value`-Felder, keine angezeigten Ordnungsnummern.

Bei Crypt `--all` schreibt der allgemeine Rclone-Konfigurationsschritt Passwortantworten anders als einige Post-Konfigurationsschritte. Deshalb verwendet die Portierung für `IsPassword` zuerst `rclone obscure -` per stdin. Das Ergebnis wird anschließend im Prozessumfeld als Antwort weitergegeben. Die Konfigurationsdatei erhält zusätzlich Rclones Dateiverschlüsselung. Windows-DPAPI schützt ihren Schlüssel.

Importe arbeiten auf einer app-eigenen Staging-Kopie. Erst nach erfolgreichem Lesen und Prüfung mindestens eines unterstützten OneDrive-Profils wird ersetzt. Die Quelldatei und sonstige Konfigurationssektionen bleiben unberührt. Vor dem Import werden die bisherige Konfiguration und der zugehörige Schlüssel gemeinsam gesichert.

## Begrenzungen

- Kein Files-on-Demand-/Offline-Synchronisationsclient und kein allgemeiner Rclone-Commander.
- Kein automatisches Hochladen des gesamten lokalen OneDrive-Bestands.
- Keine automatische Bestätigung einer vollständig geleerten Upload-Warteschlange ohne RC.
- Kein implizites Verschlüsseln bestehender Klartextdateien beim Ändern eines Mappings.
- Ein erfolgreicher Befehls-/Versionsprobe ist keine vollständige Kompatibilitätszertifizierung.
- Online-Leistung, Ressourcenverbrauch, Windows-Signale, UI-Skalierung und OAuth benötigen reale Windows-Tests.

## Portable visual themes

ANCHOR VISUAL_THEME_HOST: `MainWindow.VisualTheme.cs` owns the single opt-in WPF backdrop and its lifecycle; Fluent remains the control palette and `ThemePresentation` owns the native caption and catalog access. Built-in JSON resources and portable `themes/*.json` are the visual definitions. AppSettings owns only the selected ID and reduced-motion option. `SettingsArchive` optionally carries the selected imported JSON as `theme.json`; the import transaction never replaces existing preset files and removes newly imported files on failure. Default and high contrast allocate no scene.
