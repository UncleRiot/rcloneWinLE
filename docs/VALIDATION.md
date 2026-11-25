# Nachtrag 0.7.4.4 – Native Dateiauswahl

Statisch geprüft: neun vorhandene Aufrufstellen der drei unveränderten AppPathPicker-Methoden, native Dialogtypen und Bestätigungsoptionen, Versions-XML und Delta-ZIP. Kein .NET-SDK vorhanden; Build und Windows-Laufzeittest ausstehend. Windows-Abnahme: Öffnen/Speichern/Ordnerwahl, Abbrechen, Überschreiben, ZIP-Endung, UNC und Darstellung bei Hell/Dunkel/Auto. Native Dialoge können vom erzwungenen App-Theme abweichen.

# Nachtrag 0.7.4.3 – Dialog-Theme

Statisch geprüft: XAML-XML, Sprachkataloge und Platzhalter, Ersetzung aller nativen Meldungs- und Dateiauswahlaufrufe, gemeinsame Fensterressourcen und ZIP-Inhalt. Kein .NET-SDK in der Entwicklungsumgebung; Build und Windows-Laufzeittest ausstehend.

Windows-Abnahme: Hell/Dunkel/Auto jeweils mit gegensätzlichem Windows-App-Theme, Import-/Export-Dialogen, ZIP-Überschreiben/Abbrechen, Erststart und Zweitinstanz, Wizard-Vorschau und Verwerfen, Konto-/Crypt-Dialogen, lokalen Laufwerken und UNC-Pfaden, Ordnererstellung, Eingabe ungültiger Pfade, Escape/Tastaturnavigation und 100/150/200 % DPI prüfen. Bestätigungen dürfen bei Escape/Fensterschließen nie die Aktion ausführen. Externe System-/Browserdialoge sind nicht App-UI.

# Nachtrag 0.7.3.0

Statische Prüfung: XAML-/Projekt-XML, deutsch/englische Sprachschlüssel und Formatplatzhalter, Hauptfenster-Eventhandler, Wizard-Schlüssel, Delta-Archiv. .NET-10-SDK und Windows/WinFsp sind in dieser Entwicklungsumgebung nicht verfügbar. Der Build und die erweiterten automatisierten Checks wurden nicht ausgeführt. Die unten stehenden Ergebnisse beziehen sich ausschließlich auf die historische Fassung.

Zusätzliche Windows-Abnahme: Altbestand nach Neustart aus AppData kopieren (Original bleibt erhalten); Wizard-Erststart ohne aktiven Engine-Wechsel vor Bestätigung; bestehenden Wizard öffnen und ohne Speichern beenden; Änderungen mit und ohne Engine-/Kontowechsel verwerfen bzw. übernehmen; Backup-Pfad auf anderem Datenträger prüfen; Import-/Commit-Fehler und Rücknahme der vorherigen Engine-Auswahl prüfen; neue Speicherpfade aus einem ZIP wiederherstellen; aktive Mounts dürfen während reiner Prüfung weiterlaufen.

> Historische Prüfergebnisse zur ursprünglichen 0.1.0-Fassung; gelten nicht als Validierung der aktuellen 0.7.1.2.

> Nachtrag (Mount-Erkennung/Explorer-Anzeige): Der unten dokumentierte Build und die 74 Prüfungen beziehen sich auf die ursprüngliche Fassung 0.1.0, nicht auf die heutige Quellcodekorrektur. Für diese Korrektur wurden XML, Struktur und ZIP geprüft; Build und tatsächlicher Windows-/WinFsp-Test stehen aus.

# Verifikation – rcloneWinLE 0.1.0

Stand: **18.11.2026**. Umsetzung und nachgewiesene Prüfung werden getrennt aufgeführt.

## Tatsächlich ausgeführt

| Prüfung | Ergebnis / Umfang |
|---|---|
| Sauberer Gesamt-Rebuild, Release | Erfolgreich; 0 Warnungen, 0 Fehler |
| Windows-x64-Publish, framework-dependent | Erfolgreich; `rcloneWinLE.exe`, App-/Core-DLL und Runtime-/Dependency-Manifeste erzeugt |
| Automatisierte Checks | **74 bestanden**; vollständige Ausgabe unter `Checks.txt` |
| Echte Engine für Konfigurationsprüfungen | Rclone v1.76.0 Linux amd64; keine Benutzerkonten verwendet |
| Windows-Engine im Paket | Offizielles v1.76.0-amd64-ZIP gegen SHA256SUMS geprüft; unveränderte EXE im Paket |
| XAML-/Projekt-XML | 11 Dateien syntaktisch geprüft; WPF-XAML zusätzlich im App-Build kompiliert |
| Abschlussprüfung | Keine Implementierungsplatzhalter; Lizenzdateien und Herkunftsmapping vorhanden |

Buildumgebung: **Linux**, .NET SDK **10.0.404**, .NET-/WindowsDesktop-Referenzpakete **10.0.15**. Der Windows-Build erfolgte durch Cross-Targeting. Ein anfänglicher paralleler Solution-Build brach ohne Compilerdiagnose ab; in dieser Umgebung sind Compiler-Server-Verbindungen über lokale Pipes eingeschränkt. Der dokumentierte Abschlussbuild lief mit einem MSBuild-Knoten und ohne gemeinsamen Compiler-Server erfolgreich.

```text
dotnet build rcloneWinLE.slnx --configuration Release --target Rebuild --nologo -m:1 -p:UseSharedCompilation=false
dotnet publish rcloneWinLE.csproj --configuration Release --runtime win-x64 --self-contained false --nologo -m:1 -p:UseSharedCompilation=false -p:DebugType=none -p:DebugSymbols=false
dotnet run --project Tests/rcloneWinLE.Checks --configuration Release --no-build -- --rclone <geprüfte lokale rclone-Datei>
```

### Abgedeckte Risiken

- Backend-/Crypt-Ketten, Zyklen, ungültige/doppelte Buchstaben, relative Pfade, ungültige JSON-Werte.
- Mount-Argumente ohne Shell/RC, getrennte Cache-Identitäten und Schreibschutz.
- Settings-Roundtrip, atomarer Ersatz mit Backup, unveränderter Umgang mit unbekanntem zukünftigem Schema.
- Bereinigung geerbter Rclone-Umgebungsvariablen und beendete/reaped CLI-Kinder bei Timeout.
- Versionserkennung, Prüfsummen- und Capability-Ablehnung, intakte aktive Engine nach Fehler, Busy-Prüfung vor und nach Staging, Versionsmanifest und Rollback. Diese Engine-Wechselprüfungen verwenden einen **Fake-Runner** und synthetische nicht ausgeführte PE-Dateien.
- Windows-Argumentquotierung, Helper-Routing, native Strukturgrößen sowie Status/Dispose eines noch unbenutzten Mount-Dienstes. Dabei wurden **keine Windows-APIs auf Linux ausgeführt**.
- Echter nichtinteraktiver Crypt-Konfigurationsablauf, Passwort/Salt mit Unicode, `obscure`-Transport, Verhinderung von Namenskollisionen, Import mit erhaltenen Crypt-Parametern und Import-Rollback. **Cloud-Verzeichnislisten und mkdir sind für diese Tests simuliert**; die übrigen Konfigurationsbefehle laufen gegen die echte Rclone-Engine.
- Zusätzlich separat geprüfter Rclone-Konfigurationsverschlüsselungs-/Entschlüsselungsablauf über `RCLONE_PASSWORD_COMMAND` und `RCLONE_CONFIG_PASS`.

## Nicht ausgeführt / Windows-Abnahme offen

Folgende Punkte erfordern Windows mit WinFsp und einem angemeldeten OneDrive-Testkonto; sie sind nicht als bestanden zu verstehen:

1. Start der WPF-Oberfläche, Tray-Menü, Tastaturbedienung sowie Layout bei 100/150/200 % DPI.
2. Erststart mit Bootstrap-Engine, Dateiverschlüsselung und DPAPI-Key im tatsächlichen Windows-Prozess; Neustart mit erneutem Entschlüsseln.
3. OAuth-Anmeldung, OneDrive-Auswahl, Dateisystem-/Netzwerkpfade und WinFsp-Erkennung.
4. Mindestens zwei frei gewählte Laufwerksbuchstaben gleichzeitig, darunter vorhandenes Crypt-Profil; Lesen/Kopieren/Umbenennen/Schreiben/Löschen mit ausschließlich entbehrlichen Testdateien.
5. Verborgener Konsolenstart, erwartete UNC-Zuordnung, kontrolliertes Ctrl+C, keine versehentlich betroffenen fremden Rclone-Prozesse.
6. Schreibcache-Aus/Minimal/Writes/Full mit offenen Dateien, verzögerten Uploads, erneutem Verbinden und Datenschutz des lokalen Klartextcaches.
7. Netzwerkunterbrechung, Standby/Rückkehr, Prozessabbruch und begrenzte Wiederverbindungsversuche.
8. Normales Beenden, tatsächlicher Stop-Timeout, Windows-Abmeldung sowie Absturzbereinigung durch das Jobobjekt.
9. Online-Engine-Update und Rollback unter Windows; bei aktivem Mount muss die Änderung gesperrt bleiben.
10. Ressourcenmessung. Es liegen keine RAM-/CPU-/Geschwindigkeitsbenchmarks oder belegten Vorteile gegenüber Rclone UI vor.

Dateien im Anwendungsordner sind nicht mit einem kommerziellen Code-Signing-Zertifikat signiert. Die Anwendung und WinFsp wurden in der Entwicklungsumgebung nicht installiert oder auf dem Rechner des Benutzers ausgeführt.
