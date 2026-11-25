# rcloneWinLE

Schlanke native Windows-Anwendung mit .NET 10/WPF für OneDrive-Laufwerksmappings. Ausgewählte Abläufe aus dem bereitgestellten **Rclone UI 3.7.7** wurden nach C# übertragen. Rclone bleibt die separat austauschbare Engine; WinFsp stellt die Windows-Laufwerke bereit.

## Start der mitgelieferten Anwendung

Im Gesamtpaket liegt die veröffentlichte Anwendung unter `app/rcloneWinLE.exe`, der vollständige Quellcode unter `source/`.

1. Gesamtes ZIP in einen dauerhaften lokalen Ordner entpacken.
2. **Windows x64**, **Microsoft .NET Desktop Runtime 10 x64** und **WinFsp** benötigen eine vorhandene Installation. Die App selbst wird ohne Administratorrechte gestartet; die Installation von WinFsp benötigt ggf. eine Erhöhung.
3. `app/rcloneWinLE.exe` öffnen. Beim ersten Start wird die mitgelieferte Engine in den eigenen Engine-Versionsordner kopiert und geprüft. Eine systemweit vorhandene Rclone-Installation bleibt unverändert.
4. Unter **Konten & Crypt** eine vorhandene `rclone.conf` importieren oder ein OneDrive-Konto einrichten. Eine verschlüsselte importierte Konfiguration benötigt ihr Konfigurationspasswort, nicht nur das Crypt-Passwort.
5. Unter **Laufwerke → + Laufwerk** einen freien Buchstaben, Konto/Crypt-Profil, Cloud-Ordner und optional einen Cache angeben. Anschließend **Verbinden**.

Offizielle Voraussetzungen:

- .NET Desktop Runtime: https://dotnet.microsoft.com/download/dotnet/10.0
- WinFsp: https://winfsp.dev/rel/
- Rclone-Mount-Dokumentation: https://rclone.org/commands/rclone_mount/

Der aktuelle Lieferstand ist eine erste Entwicklungsfassung. Release-Build und automatisierte Prüfungen sind durchgeführt; der vollständige Windows-/WinFsp-/OneDrive-Praxistest steht noch aus (siehe `docs/VALIDATION.md`).

## Funktionen dieser Fassung

- Mehrere frei konfigurierbare Laufwerksmappings, Buchstaben A–Z, jeweils eigener Name und eigener Cloud-Unterordner.
- OneDrive und Rclone Crypt; Crypt-Zugriff zeigt entschlüsselte Dateien. Der Modus ergibt sich aus dem gewählten Profil, nicht aus einer zweiten widersprüchlichen Crypt-Konfiguration.
- Import des bestehenden Rclone-Konfigurationsformats einschließlich aller Crypt-Passwörter, Salt-/Encoding-/Dateinamensparameter; die Quelldatei wird nicht verändert.
- Neue OneDrive-Konten über die ursprüngliche Rclone-Konfigurationszustandsmaschine. Anmeldung im Systembrowser; weitere Konto-/Laufwerksfragen erscheinen in WPF.
- Neue Crypt-Profile mit eigenem OneDrive-Zielordner, Passwort, optionalem Salt sowie Dateinamen-/Ordnernamenoptionen. Ein gefüllter Zielordner wird für die Neueinrichtung abgelehnt. Bestehende Crypt-Daten über ihre vorhandene Konfiguration importieren.
- Cloud-Ordnerauswahl über die Oberfläche; manuelle Pfadeingabe bleibt möglich.
- Optionaler VFS-Dateicache: Aus, Minimal, Writes oder Full. Standard ist **Aus**. Bei Aktivierung muss der Benutzer den lokalen Cache-Ordner wählen; Größe und Aufbewahrungsdauer sind einstellbar. Jede Mapping-ID erhält einen eigenen Unterordner.
- Schreibschutz, Autoverbindung je Mapping, begrenzte Wiederverbindung nach einem Rclone-Prozessabbruch, Windows-Autostart und Tray-Betrieb.
- Diagnose-Logs je Mount, Versionsanzeige für App, tatsächliche Engine, WinFsp, .NET und Prozessarchitektur.
- Unabhängige Engine-Updates, Import einer anderen Rclone-Datei und Rückkehr zur vorherigen Engine. Dafür bleiben Konto-Konfiguration, Cache und App getrennt.

## Prozesse und Netzwerk

Die Anwendung startet pro verbundenem Laufwerk einen verborgenen `rclone mount`-Prozess. Sie verwendet keine RC-API und keinen dauerhaften HTTP-Webserver. Der eingebaute Rclone-OAuth-Ablauf kann **während der Browseranmeldung** einen vorübergehenden lokalen Callback-Listener öffnen. Das ist kein dauerhaft laufendes Verwaltungsinterface.

Bestehende aktive Mount-Prozesse bleiben bei einer Netzwerkunterbrechung erhalten; Rclone übernimmt seine Verbindungswiederholungen. Wenn ein Prozess beendet wurde und Wiederverbinden aktiviert ist, versucht die App maximal fünf Neustarts mit wachsendem Abstand. Fehler und ausgeschöpfte Versuche erscheinen am Mapping.

Ein Windows-Jobobjekt räumt eigene Mount-Prozesse bei einem abnormalen App-Ende auf. Das ist Absturzbereinigung, keine garantierte verlustfreie Abschaltung. Normales **Trennen/Beenden** sendet Ctrl+C in die private Rclone-Konsole und fällt bei Timeout nicht auf erzwungenes Beenden zurück.

## Schreibcache und sicheres Trennen

Dateicache **Aus** benötigt weiterhin Arbeitsspeicher und Metadaten. Manche Anwendungen benötigen für Schreibzugriffe Writes oder Full. Der VFS-Cache einer Crypt-Verbindung enthält entschlüsselte Inhalte; ein verschlüsselter Cloud-Ordner bedeutet nicht, dass der lokale Cache ebenfalls verschlüsselt ist.

Die Cache-Größe ist ein Zielwert. Geöffnete Dateien oder noch ausstehende Uploads können ihn überschreiten. Das Ende eines Explorer-Kopiervorgangs oder eines Rclone-Prozesses bestätigt nicht, dass alle Schreibcache-Daten bereits bei OneDrive angekommen sind.

Vor dem Trennen offene Dateien schließen und Übertragungen auslaufen lassen. Ohne RC-Schnittstelle bestätigt diese App den Upload-Abschluss nicht automatisch. Cache-Dateien werden beim Trennen, Entfernen eines Mappings oder Engine-Wechsel niemals gelöscht. Noch ausstehende VFS-Daten brauchen dieselbe Konfiguration, Mapping-ID und denselben Cache zur Fortsetzung. Bei Unsicherheit App im Tray weiterlaufen lassen.

## Konfiguration und Schutz

Eigene Daten liegen unter `%LOCALAPPDATA%\rcloneWinLE`:

| Pfad | Inhalt |
|---|---|
| `settings.json` | Mappings und App-Einstellungen; ohne Kontopasswörter |
| `settings.json.bak` | Vorheriger gespeicherter Einstellungsstand |
| `config/rclone.conf` | Original-Rclone-Konfiguration, mit Rclone verschlüsselt |
| `config/password.dpapi` | Konfigurationsschlüssel, durch Windows-DPAPI an diesen Benutzer gebunden |
| `config/backups/<Kennung>/` | Zusammengehörige Konfigurations-/Schlüsselsicherung vor einem Import |
| `engines/engine.json` | Aktive und vorherige Engine-Auswahl |
| `engines/v<Version>-<Hash>/` | Unabhängig verwaltete Engine-Dateien |
| `logs/` | Begrenzte, rotierende Mount-Logs |
| `mapping-history/` | Frühere Mapping-Werte vor bestätigten Änderungen an einer bestehenden Cache-Zuordnung |

Die Datenordner besitzen eingeschränkte Benutzerrechte. Der Konfigurationsschlüssel wird weder als Klartextdatei noch im Kommandozeilentext gespeichert. Die App schreibt Konfigurationsausgaben und Passwörter nicht in ihre Logs. Rclone-Mount-Logs können Datei- und Ordnernamen enthalten.

Ein Import ersetzt die **gesamte app-eigene** Rclone-Konfiguration; es erfolgt keine automatische Zusammenführung. Mappings bleiben bestehen und müssen anschließend auf passende Profilnamen zeigen. Vor dem Austausch werden die bisherige Konfiguration und ihr zugehöriger DPAPI-Schlüssel gemeinsam gesichert. Eine Sicherung ist vollständig, wenn `backup-complete.txt` vorhanden ist. Die Rücksicherung erfordert eine beendete App und denselben Windows-Benutzer: `rclone.conf` und ggf. `password.dpapi` aus derselben Sicherung gemeinsam zurückkopieren; ohne gesicherte Passwortdatei darf keine alte, fremde Passwortdatei aktiv bleiben. DPAPI ist kein geräteunabhängiger Export der Zugangsdaten.

Ist eine DPAPI-Datei beschädigt oder auf einem anderen Windows-Benutzer nicht mehr entschlüsselbar, ist die Reparatur in dieser Fassung manuell: App beenden, den vollständigen `config`-Ordner sichern, die nicht nutzbare `password.dpapi` aus dem aktiven Ordner entfernen und anschließend die Originalkonfiguration mit ihrem bekannten Passwort neu importieren. Ein unbekannter alter Konfigurationsschlüssel wird dadurch nicht wiederhergestellt.

## Engine-Versionen und Updates

**About** liest die aktive Engine-Version aus `rclone version`; die App-Version stammt aus den kompilierten Projektmetadaten. Die mitgelieferte Engine ist **Rclone v1.76.0 für Windows amd64**. Ihre Versionsbindung ist unabhängig von der App-Version.

Ein Erstdownload prüft das offizielle ZIP gegen die per HTTPS gelieferte `SHA256SUMS`-Datei. Das ist eine Integritätsprüfung, keine zusätzliche unabhängige Signaturprüfung. Spätere Updates nutzen Rclones eigenes `selfupdate --stable --output <Staging>` mit dessen Prüflogik. Erst nach erfolgreichen Versions-/Befehlsprüfungen wird auf die neue Datei umgeschaltet; die vorherige Datei bleibt erhalten. Ein Funktionstest kann nicht die Fehlerfreiheit jeder zukünftigen Rclone-Version garantieren.

Updates und Konfigurationsänderungen werden gesperrt, solange Mounts laufen oder Wiederverbindungen angefordert sind. Es gibt keinen automatischen Hintergrund-Updater.

## Aus Quellcode bauen

Voraussetzung ist das .NET-10-SDK. Die Projekte verwenden keine zusätzlichen NuGet-Bibliotheken; benötigt werden die offiziellen .NET-/WindowsDesktop-Referenzpakete. Für WPF wird Windows zur Ausführung benötigt; ein Build ist mit Windows-Targeting auch auf Linux möglich.

```powershell
dotnet build rcloneWinLE.slnx -c Release
dotnet run --project tests/rcloneWinLE.Checks -c Release
# Zusätzlich echte Rclone-Konfigurationsprüfungen, ohne Cloud-Konto:
dotnet run --project tests/rcloneWinLE.Checks -c Release -- --rclone C:\Tools\rclone.exe
# Veröffentlichte Windows-x64-Anwendung:
.\scripts\publish.ps1 -RcloneEngine C:\Tools\rclone.exe
```

Alternativ `rcloneWinLE.slnx` mit einer .NET-10-fähigen Visual-Studio-Version öffnen. `src/rcloneWinLE` ist das Startprojekt. Bei einem eigenen Build lässt sich die Engine unter **Engine & About** laden/importieren, wenn keine Bootstrap-Engine mitkopiert wurde.

Architektur und Herkunft: `docs/ARCHITECTURE.md`, `docs/PORTING.md`, `NOTICE.txt` und `licenses/`.

### OneDrive-Laufwerksidentifikation (Korrektur)

Bei erneuter Anmeldung zeigt der Dialog die von Rclone gelieferten vollständigen
Drive-IDs neben den Laufwerksnamen. Die vorhandene `drive_id` wird aus der lokalen
Konfiguration vor Beginn der Anmeldung gelesen und – falls angeboten – vorausgewählt.
Eine abweichende Auswahl erfordert ausdrückliche Bestätigung. Die vom Rclone-Backend
im nächsten Schritt gelieferte Laufwerks-URL bleibt vor dem Abschluss sichtbar.
Eine Drive-ID identifiziert ein Drive, nicht zwingend dessen menschlichen Besitzer.

### Explorer-Anzeige und späte Laufwerkseinbindung

Der vorhandene Mapping-Anzeigename ist die einzige Quelle für den sichtbaren
Volumenamen. Standard ist die Darstellung als fester Datenträger, z. B.
`OneDrive (O:)` ohne Netzwerk-UNC. Optional kann je Mapping die vorherige
Darstellung als Netzlaufwerk eingeschaltet werden; dann zeigt Windows zusätzlich
den UNC-Pfad an. Der Netzwerkmodus nutzt weiterhin eine eindeutige Share-ID.

Ein Rclone-Prozess, dessen Einbindung nach 30 Sekunden noch nicht sichtbar ist,
wird weiter auf denselben Mount überwacht. Nach 90 Sekunden informiert der
Status über die ausstehende Einbindung, ohne den Prozess zu beenden. Der spätere
Erfolg wird automatisch erkannt. Kein Anspruch auf gemessene Zeitersparnis.

Die Rclone-Meldung zu nicht unterstützten Symlinks wird nicht blind durch
`--links` umgangen, da die semantischen Auswirkungen geprüft werden müssten.
Für OneDrive empfiehlt Rclone bei Schreibzugriffen den Cachemodus Writes/Full;
bestehende Nutzereinstellungen werden nicht eigenmächtig geändert.

## Crypt-Profil prüfen (Diagnose)

Unter **Konten & Crypt** ein bestehendes Crypt-Profil auswählen und **Crypt-Einstellungen prüfen …** öffnen.
Die App liest die verschlüsselte, intern verwendete `rclone.conf` mit dem geschützten Windows-Schlüssel über die Rclone-Engine aus und zeigt nur Crypt-Ziel sowie Dateinamen-/Ordnernamenmodus an. Fehlende Felder werden als Rclone-Standards `standard` und `true` ausgewiesen. Geheimnisse werden nicht angezeigt.

Für eine vorhandene Linux-Konfiguration müssen die Einstellungen exakt übereinstimmen; z. B. `obfuscate` und `false`, wenn dort so gesetzt. Vor einer Änderung alle Mounts trennen. **Änderungen speichern** fordert eine Bestätigung und erstellt eine Sicherung von `rclone.conf` und DPAPI-Schlüssel. Nur `filename_encryption` und `directory_name_encryption` werden aktualisiert; Crypt-Passwort, Salt und Ziel bleiben erhalten. Die App vergleicht anschließend alle anderen ursprünglichen Felder. Cloud-Dateien werden dabei nicht konvertiert. Die Linux-Konfiguration wird nicht geschrieben.

## Vereinfachte Bedienung (UI)

- **Meine Laufwerke:** Laufwerk auswaehlen, verbinden, trennen, im Explorer oeffnen oder bearbeiten. Seltene Aktionen liegen unter „Weitere Laufwerksaktionen“.
- **Konten:** Neues OneDrive-Konto anmelden oder bestehende `rclone.conf` importieren. Die Auswahl bestimmt, ob „OneDrive erneut anmelden“ oder „Crypt-Einstellungen pruefen“ verfuegbar ist.
- **Laufwerk einrichten:** Name, Buchstabe und Konto/Profil zuerst. „Root“ leert das Cloud-Ordnerfeld, damit das gesamte OneDrive bzw. Crypt-Profil verwendet wird. Cache, automatische Verbindung, Netzwerkdarstellung und Schreibschutz sind unter „Erweiterte Einstellungen“ erreichbar.
- Die Mapping-Datenstruktur, Verschluesselungsparameter, gespeicherte Einstellungen und Engine-Ansteuerung bleiben unveraendert.
- **Build:** Die mitgelieferte EXE im Ordner `app/` stammt aus dem vorangegangenen Build und enthaelt die UI-Aenderungen noch nicht. Fuer deren Nutzung unter Windows die Projektmappe unter `source/` neu bauen bzw. publishen. Windows-Build und funktionale WPF-Pruefung konnten in dieser Umgebung nicht erfolgen.
