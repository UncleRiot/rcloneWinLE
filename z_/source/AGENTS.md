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
- UX-Invariante: Aktionen jedes Reiters sind direkt sichtbar, logisch in kompakten Werkzeugleisten angeordnet; keine ausklappbaren Aktionsgruppen. In „Meine Laufwerke“ stehen Hinzufügen und Einzelaktionen in der ersten Zeile, Sammel-/Prüf-/Entfernaktionen in der zweiten. Im Mapping-Dialog liegen Name, Buchstabe und Remote sichtbar; Cache/Netzwerk/Startoptionen unter „Erweiterte Einstellungen“. Root bedeutet leerer RemotePath (SSOT: DriveMapping.NormalizeRemotePath).
