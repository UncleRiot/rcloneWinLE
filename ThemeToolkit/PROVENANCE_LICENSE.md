# Source provenance and license notices

- **Original WPF source, WPF built-in themes and C++ native blur sources:** extracted from user-supplied `GlueDock_0.1.0.0_OK(1).zip` dated 2026-11-07. Unmodified originals are kept under `Wpf/OriginalReference`. The portable WPF source changes namespace, preset directory and imports only.
- **Avalonia source:** from the previously created `GlueDock_Themes_Animationen_Quelltextvorlage.zip`, derived from the available VaultUI .NET 10/Avalonia port. The catalog is altered only to support imported user JSON; the three renderer/service source files are unchanged.
- **New portable import store and samples:** created for this package; these are new integration examples and are not claimed to have existed in original GlueDock.
- The original GlueDock archive includes the **GNU General Public License v3** in `LICENSE.txt`, reproduced here as `Licenses/GlueDock_LICENSE.txt`, and notices for third-party native Windows composition sample code under `Licenses/GlueDock_THIRD-PARTY-NOTICES.txt`. Review these notices before distributing code adapted into other applications; this package does not override or relicense those original components.

- **Updated shared Core and WinForms adapter:** smoke/campfire algorithm, tint defaults, themed grid/checkbox behavior, import bounds and animation tests adapted from user-supplied `EasyVersionBackup_v1.4.5_OK.zip`. Its MIT notice is preserved in `Licenses/EasyVersionBackup_LICENSE.txt`. Existing GlueDock licensing and notices remain unchanged.
