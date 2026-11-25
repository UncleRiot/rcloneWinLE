# rcloneWinLE

Schlanke native Windows-Anwendung mit .NET 10/WPF für OneDrive-Laufwerksmappings. Ausgewählte Abläufe aus dem bereitgestellten **Rclone UI 3.7.7** wurden nach C# übertragen. Rclone bleibt die separat austauschbare Engine; WinFsp stellt die Windows-Laufwerke bereit.

## Projekt bauen und starten

Dieses Archiv enthält den **vollständigen Quellcode**, keine bereits kompilierte Anwendung und keine Rclone-Engine. Die Projektmappe `rcloneWinLE.slnx` und das WPF-Startprojekt `rcloneWinLE.csproj` liegen direkt im Projektstamm. Programmquellen liegen direkt daneben; `Core/` enthält das getrennte Kernmodul, `Tests/` die Checks, `Resources/` das Programmsymbol.

1. Unter Windows mit .NET 10 SDK die Projektmappe `rcloneWinLE.slnx` öffnen bzw. `dotnet build rcloneWinLE.slnx -c Release` ausführen.
2. Für Laufwerksmappings werden WinFsp und eine verfügbare Rclone-Engine benötigt. Rclone kann in der Anwendung importiert werden.
3. In **Konten** ein OneDrive-Konto anmelden oder eine vorhandene `rclone.conf` importieren.
4. In **Laufwerke** ein Mapping anlegen und **Verbinden** wählen.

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

Eigene Daten liegen neben `rcloneWinLE.exe`. Der Programmordner muss für den ausführenden Windows-Benutzer beschreibbar sein; WinFsp und Windows-Autostart bleiben systemseitig installiert bzw. registriert. Die bisherigen Daten aus `%LOCALAPPDATA%\rcloneWinLE` werden beim ersten Start in die neue Struktur kopiert. Der alte Datenbestand wird nicht automatisch gelöscht.

| Pfad | Inhalt |
|---|---|
| `settings/settings.json` | Mappings und App-Einstellungen; ohne Kontopasswörter |
| `config/rclone.conf` | Original-Rclone-Konfiguration, mit Rclone verschlüsselt |
| `config/password.dpapi` | Konfigurationsschlüssel, durch Windows-DPAPI an diesen Benutzer gebunden |
| `engines/engine.json` | Aktive und vorherige Engine-Auswahl |
| `engines/v<Version>-<Hash>/` | Unabhängig verwaltete Engine-Dateien |
| `languages/` | Deutsche und englische Sprachdateien (englischer Fallback eingebettet) |
| `logs/` | Begrenzte, rotierende Mount-Logs |
| `cache/` | Standard-Cache, frei änderbar; zusätzlich pro Mapping einstellbar |
| `backups/` | Standard-Backup-Pfad, frei änderbar; Konfiguration/DPAPI, Einstellungen, Mapping-Historie |

Bei der interaktiven Ersteinrichtung erscheint zuerst die Auswahl zwischen neuer Einrichtung und ZIP-Wiederherstellung. Der Assistent startet nur bei neuer Einrichtung und kann jederzeit unter Einstellungen geöffnet werden. Sechs Seiten: Allgemeines, Engine/WinFsp, Konten/Crypt, Speicherorte, Laufwerke, Abschluss. Vorhandene Werte werden übernommen. Die lokale Entwurfskonfiguration und eine ggf. neue Engine bleiben bis zur Bestätigung getrennt; ein reiner Prüflauf schreibt keine Einstellungen. Microsoft-Anmeldung und das Anlegen eines Crypt-Ziels können externe Auswirkungen haben, die sich nicht durch Verwerfen des lokalen Entwurfs rückgängig machen lassen. Änderungen an der Konfiguration erfordern getrennte Laufwerke; reine Prüfung ist bei verbundenen Laufwerken möglich.

Bestehende Cache-Pfade bleiben unverändert. Backups werden in privaten Unterverzeichnissen des gewählten Backup-Pfads abgelegt (Windows-ACL-Unterstützung erforderlich). Der Standard-Cache-Pfad und der Backup-Pfad werden als Teil der App-Einstellungen exportiert. Das Verschieben des Programmverzeichnisses auf einen anderen Benutzer/Computer macht den DPAPI-Schlüssel nicht portabel; hierfür den kennwortgeschützten Export mit Zugangsdaten verwenden.

Die Datenordner besitzen eingeschränkte Benutzerrechte. Der Konfigurationsschlüssel wird weder als Klartextdatei noch im Kommandozeilentext gespeichert. Die App schreibt Konfigurationsausgaben und Passwörter nicht in ihre Logs. Rclone-Mount-Logs können Datei- und Ordnernamen enthalten.

Ein Import ersetzt die **gesamte app-eigene** Rclone-Konfiguration; es erfolgt keine automatische Zusammenführung. Mappings bleiben bestehen und müssen anschließend auf passende Profilnamen zeigen. Vor dem Austausch werden die bisherige Konfiguration und ihr zugehöriger DPAPI-Schlüssel gemeinsam gesichert. Eine Sicherung ist vollständig, wenn `backup-complete.txt` vorhanden ist. Die Rücksicherung erfordert eine beendete App und denselben Windows-Benutzer: `rclone.conf` und ggf. `password.dpapi` aus derselben Sicherung gemeinsam zurückkopieren; ohne gesicherte Passwortdatei darf keine alte, fremde Passwortdatei aktiv bleiben. DPAPI ist kein geräteunabhängiger Export der Zugangsdaten.

Ist eine DPAPI-Datei beschädigt oder auf einem anderen Windows-Benutzer nicht mehr entschlüsselbar, ist die Reparatur in dieser Fassung manuell: App beenden, den vollständigen `config`-Ordner sichern, die nicht nutzbare `password.dpapi` aus dem aktiven Ordner entfernen und anschließend die Originalkonfiguration mit ihrem bekannten Passwort neu importieren. Ein unbekannter alter Konfigurationsschlüssel wird dadurch nicht wiederhergestellt.

## Engine-Versionen und Updates

**Komponenten** liest die aktive Engine-Version aus `rclone version`; die App-Version stammt aus den kompilierten Projektmetadaten. Eine separat bereitgestellte Engine kann weiterhin importiert werden; das Quellpaket enthält keine vorkompilierte Engine. Ihre Versionsbindung ist unabhängig von der App-Version.

Ein Erstdownload prüft das offizielle ZIP gegen die per HTTPS gelieferte `SHA256SUMS`-Datei. Das ist eine Integritätsprüfung, keine zusätzliche unabhängige Signaturprüfung. Spätere Updates nutzen Rclones eigenes `selfupdate --stable --output <Staging>` mit dessen Prüflogik. Erst nach erfolgreichen Versions-/Befehlsprüfungen wird auf die neue Datei umgeschaltet; die vorherige Datei bleibt erhalten. Ein Funktionstest kann nicht die Fehlerfreiheit jeder zukünftigen Rclone-Version garantieren.

Updates und Konfigurationsänderungen werden gesperrt, solange Mounts laufen oder Wiederverbindungen angefordert sind. Es gibt keinen automatischen Hintergrund-Updater.

## Aus Quellcode bauen

Voraussetzung ist das .NET-10-SDK. Die Projekte verwenden keine zusätzlichen NuGet-Bibliotheken; benötigt werden die offiziellen .NET-/WindowsDesktop-Referenzpakete. Für WPF wird Windows zur Ausführung benötigt; ein Build ist mit Windows-Targeting auch auf Linux möglich.

```powershell
dotnet build rcloneWinLE.slnx -c Release
dotnet run --project Tests/rcloneWinLE.Checks -c Release
# Zusätzlich echte Rclone-Konfigurationsprüfungen, ohne Cloud-Konto:
dotnet run --project Tests/rcloneWinLE.Checks -c Release -- --rclone C:\Tools\rclone.exe
# Veröffentlichte Windows-x64-Anwendung:
.\scripts\publish.ps1 -RcloneEngine C:\Tools\rclone.exe
```

Alternativ `rcloneWinLE.slnx` mit einer .NET-10-fähigen Visual-Studio-Version öffnen. `rcloneWinLE.csproj` im Projektstamm ist das Startprojekt. Bei einem eigenen Build lässt sich die Engine unter **Einstellungen → Komponenten** laden/importieren, wenn keine Bootstrap-Engine mitkopiert wurde.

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

Unter **Konten** beim bestehenden Crypt-Profil **Crypt prüfen** wählen.
Die App liest die verschlüsselte, intern verwendete `rclone.conf` mit dem geschützten Windows-Schlüssel über die Rclone-Engine aus und zeigt nur Crypt-Ziel sowie Dateinamen-/Ordnernamenmodus an. Fehlende Felder werden als Rclone-Standards `standard` und `true` ausgewiesen. Geheimnisse werden nicht angezeigt.

Für eine vorhandene Linux-Konfiguration müssen die Einstellungen exakt übereinstimmen; z. B. `obfuscate` und `false`, wenn dort so gesetzt. Vor einer Änderung alle Mounts trennen. **Änderungen speichern** fordert eine Bestätigung und erstellt eine Sicherung von `rclone.conf` und DPAPI-Schlüssel. Nur `filename_encryption` und `directory_name_encryption` werden aktualisiert; Crypt-Passwort, Salt und Ziel bleiben erhalten. Die App vergleicht anschließend alle anderen ursprünglichen Felder. Cloud-Dateien werden dabei nicht konvertiert. Die Linux-Konfiguration wird nicht geschrieben.

## Vereinfachte Bedienung (UI)

- **Erststart:** Neue Einrichtung oder Sicherung wiederherstellen. ZIP-Import mit optionalen Zugangsdaten und Exportpasswort; bei fehlender Engine kann Rclone für die Wiederherstellung eingerichtet werden. Nach erfolgreichem Import ist kein regulärer Assistent nötig. Fehlende Komponenten werden unter Komponenten angezeigt. Der normale Assistent enthält keinen ZIP-Import; dieser bleibt unter Sicherheit & Sicherung verfügbar.

- **Laufwerke:** Laufwerk direkt in seiner Zeile verbinden, trennen oder im Explorer öffnen; Bearbeiten, Prüfen und Entfernen im Drei-Punkte-Menü. Farbige Laufwerks- und Statussymbole sowie ein Schloss kennzeichnen Verbindung und Crypt.
- **Konten:** Neues OneDrive-Konto anmelden oder bestehende `rclone.conf` importieren. Die passende Aktion zur erneuten Anmeldung oder Crypt-Prüfung steht direkt in der jeweiligen Profilzeile.
- **Einstellungen:** Allgemein, Speicherorte, Sicherheit & Sicherung, Komponenten, Diagnose, Einrichtungsassistent und Über rcloneWinLE.
- **Darstellung:** Auto (Windows), Hell oder Dunkel unter Einstellungen → Allgemein. Sofortige Übernahme, im Wizard nur als Vorschau bis zur Bestätigung. Die Auswahl wird mit den übrigen Einstellungen gesichert.
- **Laufwerk einrichten:** Name, Buchstabe und Konto/Profil zuerst. „Root“ leert das Cloud-Ordnerfeld, damit das gesamte OneDrive bzw. Crypt-Profil verwendet wird. Cache, automatische Verbindung, Netzwerkdarstellung und Schreibschutz sind unter „Erweiterte Einstellungen“ erreichbar.
- Die Mapping-Datenstruktur, Verschluesselungsparameter, gespeicherte Einstellungen und Engine-Ansteuerung bleiben unveraendert.
- **Build:** Die mitgelieferte EXE im Ordner `app/` stammt aus dem vorangegangenen Build und enthaelt die UI-Aenderungen noch nicht. Fuer deren Nutzung unter Windows die Projektmappe unter `rcloneWinLE/` neu bauen bzw. publishen. Windows-Build und funktionale WPF-Pruefung konnten in dieser Umgebung nicht erfolgen.

### Dialoge und Darstellung (0.7.4.4)

- Anwendungseigene Dialoge verwenden das gewählte WPF-Theme (Hell, Dunkel oder Auto) und die zentralen Sprachkataloge. Die lokale Datei- und Ordnerauswahl verwendet ausschließlich die nativen Windows-Standarddialoge über AppPathPicker. Windows steuert deren Darstellung; sie kann vom erzwungenen App-Theme abweichen.
- Browser-, Windows-UAC- und Installer-Dialoge werden von externen Prozessen dargestellt und nicht durch das App-Theme gesteuert.

### Sprache und portable Einstellungen (0.7.2.0)

- `Core/Languages/en.json` und `Core/Languages/de.json` enthalten die zentralen Anwendungstexte. Englisch ist der Fallback pro Schlüssel. Neue Schlüssel zuerst im englischen Katalog definieren, dann übersetzen; Platzhalter müssen identisch sein. Die Kataloge werden als Core-Ressourcen eingebettet. `L.Text` und `LocExtension` nutzen dieselbe Quelle. Die Sprache wird vor dem Start der WPF-Oberfläche geladen; Änderungen der Sprache werden sofort angewendet und automatisch gespeichert. Die übrigen Startoptionen werden weiterhin über die Speichern-Schaltfläche übernommen.
- Einstellungen → Sicherheit & Sicherung: ZIP mit allen gespeicherten App-Einstellungen und Mappings (inklusive IDs, Cache-/Startoptionen und Sprache). Optional AES-256-ZIP-Passwort; bei Konten und Schlüsseln zwingend. Der Export ist bei aktiven Mounts möglich; für den Import müssen alle Laufwerke getrennt sein. Ein Export ohne Konten enthält keine Rclone-Konfiguration oder Schlüssel. Engine-Auswahl und -Dateien, Cache-Inhalte, Logs und Sicherungshistorie bleiben lokal. Lokale Pfade nach einem Gerätewechsel prüfen.
- Ein Import ersetzt die App-Einstellungen; die Rclone-Konfiguration wird nur bei ausdrücklich gewählter Kontowiederherstellung ersetzt. Vorher alle Laufwerke trennen. Zum Prüfen einer importierten Kontokonfiguration muss eine Rclone-Engine eingerichtet sein. Der Rclone-Konfigurationsschlüssel wird nicht als DPAPI-Ciphertext übertragen, sondern nur innerhalb des AES-ZIP; beim Import wird er wieder für den Zielbenutzer geschützt. Keine Weitergabe des ZIP-Passworts an Rclone. Bei Fehlern werden die vorherige Konfiguration, Einstellungen und Autostart nach Möglichkeit zurückgesetzt; lokale Sicherungen bleiben erhalten.
- ZIP-AES: SharpZipLib 1.4.2 (MIT), https://www.nuget.org/packages/SharpZipLib/1.4.2. Externe Rclone-/Windows-Meldungen, Protokollwerte, Benutzernamen, Pfade und Beschriftungen externer Systemdialoge sind nicht Teil des App-Sprachkatalogs.

### Visual themes (Portable Theme Toolkit)

Under Settings → General, select a visual preset, preview it and Save or Cancel.
Default restores the ordinary Fluent appearance; Auto/Light/Dark continue to control native control colors and application dialogs. The toolkit backdrop is limited to the main window, with a muted background and no independent per-control animation. Native Windows file dialogs and the fixed dark caption remain unchanged.

- Sixteen bundled presets, validated JSON imports under `themes/` (relative to the executable), reduced motion and 20 FPS target. Hidden, minimized and inactive windows pause animation. Windows high contrast disables the backdrop; Windows animation preference also applies.
- Selected imported JSON accompanies settings ZIPs; other imported presets are library assets and can be copied separately. An older archive without a selected imported preset falls back to Default if the ID is unavailable.
- The shared WPF adapter does not implement actual native glass/desktop blur or every legacy GlueDock effect. See `ThemeToolkit/PROVENANCE_LICENSE.md` and `licenses/` for source provenance and original licenses.
- Build with .NET 10; run `dotnet run --project Tests/rcloneWinLE.Checks.csproj` and `dotnet run --project ThemeToolkit/Library/PortableThemes.Tests/PortableThemes.Tests.csproj`. Verify animation, contrast, DPI, keyboard interaction and tray pause on Windows.
