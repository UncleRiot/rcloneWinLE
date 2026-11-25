# rcloneWinLE – verbindliche Projektregeln

- Windows/.NET 10/WPF. Projektname und Assembly: `rcloneWinLE`; Namespace: `RcloneWinLE`.
- Aktuelle Originaldateien analysieren, anschließend minimalinvasiv ändern. Keine sachfremden Refactorings.
- `Directory.Build.props` ist die einzige Quelle der App-Version. Engine-Version ausschließlich vom tatsächlich ausgewählten Binary ermitteln.
- `DriveMapping` enthält keine Passwörter, Tokens oder doppelten Crypt-Parameter. Diese bleiben in der Rclone-Konfiguration.
- `MappingValidation` ist die gemeinsame Quelle für Mapping- und Backend-Prüfungen. `MountArguments` besitzt die Mount-Optionen.
- `EngineManager` besitzt den aktiven und vorherigen Engine-Pfad. Nicht parallel in AppSettings speichern.
- Keine Rclone-RC-Schnittstelle, keinen dauerhaften HTTP-Server und keine WebView hinzufügen. Temporärer OAuth-Callback ausschließlich für die Browseranmeldung.
- Native Child-Prozesse ohne Shell starten. Geheimnisse niemals in argv, Log oder Fehlerausgaben kopieren.
- Bei aktiven Mounts oder angeforderten Wiederverbindungen keine Engine-/Kontokonfiguration wechseln.
- Normales Trennen nur kontrolliert. Kein Kill-Fallback bei Timeout; niemals behaupten, Prozessende bestätige alle Cloud-Uploads.
- Cache und IDs beim Bearbeiten/Update bewahren. Keine automatischen Cache-Löschaktionen; Crypt-VFS-Cache kann Klartext enthalten.
- Original-Rclone-Crypt-Parameter beim Import vollständig erhalten; keine nachträgliche Verschlüsselung vorhandener Klartextdaten durch einen Umschalter.
- Apache-/MIT-Lizenzen und Herkunftshinweise erhalten. Übernahmen/Portierungen ausdrücklich markieren.
- UI bleibt deckend, tastaturbedienbar, skalierbar und ohne UI-blockierende `.Wait()`/`.Result()`.
- Nach Änderungen Diff, Aufrufstellen, Bindings, Persistenz und kritische Pfade prüfen; Release-Build und passende vorhandene Checks ausführen.
- Windows-/WinFsp-/OneDrive-Prüfungen nur als erfolgreich melden, wenn tatsächlich ausgeführt. Linux-Cross-Build ist kein Laufzeittest.
- Versionierung: Ausgangsversion 0.7.1.1; aktuelle Version stets aus Directory.Build.props lesen; bei folgenden Änderungen je nach Umfang dritte oder vierte Versionsstelle erhöhen. Änderung der zweiten Stelle ausschließlich nach ausdrücklicher Absprache.
- Projektstruktur: Source-Dateien im Root, Unterordner nur für eigenständige Module, Tests, Skripte, Dokumentation, Lizenzen und Resources (Bilder).
- UX-Invariante (ANCHOR COMPACT_UI): drei Hauptreiter (Laufwerke, Konten, Einstellungen), haeufige Aktionen direkt sichtbar, seltene Laufwerksaktionen im Zeilenmenue. Zeilenaktionen verwenden den tatsaechlich angeklickten Datensatz; keine Vorauswahl erforderlich. Einstellungen thematisch gruppieren; Konfigurationsschutz nur unter Sicherheit & Sicherung, Engine-Verwaltung nur unter Komponenten. Im Mapping-Dialog bleiben Name, Buchstabe und Remote sichtbar; Cache/Netzwerk/Startoptionen unter „Erweiterte Einstellungen“. Root bedeutet leerer RemotePath (SSOT: DriveMapping.NormalizeRemotePath).
- UX-Invariante (ANCHOR THEMED_DIALOGS): Alle anwendungseigenen Dialoge nutzen den aktiven Application-ThemeMode und denselben Window-Style. Meldungen, Warnungen und Bestätigungen ausschließlich über AppDialogs.Show. ANCHOR NATIVE_PATH_PICKER: Lokale Datei-/Ordnerauswahl ausschließlich über AppPathPicker mit nativen Microsoft.Win32-Standarddialogen; keine eigene Dateiauswahl. Das Betriebssystem bestimmt deren Darstellung. Browser-/UAC-/Installationsdialoge bleiben Betriebssystem-/Fremdprozess-UI.

- UX-Invariante (ANCHOR VISUAL_THEME_HOST): Toolkit-JSON ist die Quelle der Effektdefinitionen; AppSettings speichert nur Auswahl und Bewegungsoption. Eine Hauptfenster-Szene, keine Animation in Dialogen; native Fensterrahmen und Dateidialoge bleiben unveraendert. Import unter themes/, Default ohne Szene.

- UX-Invariante (ANCHOR TITLE_BAR_POLICY): Titelleisten aller anwendungseigenen WPF-Fenster zentral in ThemePresentation per DWM auf #303030 mit weissem Text setzen (Windows 11+); Inhaltstheme bleibt unabhaengig. Windows-Kontrastdesigns und native Systemdialoge bleiben systemgesteuert. Keine eigenen Fensterrahmen.
