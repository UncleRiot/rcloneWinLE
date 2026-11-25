> **Host-specific note:** rcloneWinLE intentionally uses the toolkit as a muted main-window backdrop. Fluent remains the control/contrast palette and no custom chrome or file picker is installed. Only Core/WPF/tests are included here.

# Integration contract – optional Engine 2.0

## Common non-negotiable invariants

1. **SSOT for theme**: Built-in and imported JSON are the authoritative color/effect
   definitions; only the host app's current settings can persist a selected theme ID.
   `ThemeCatalog.Import` validates and stores a JSON preset; it does not select it.
2. **SSOT for UI**: The host retains fonts, control dimensions, spacing, input handling,
   tab order, accessibility, data tables, business logic and style resources.
3. **Animation ownership**: One scene per window, single shared frame, no second timer
   for each label or button. Pause when minimized/hidden/inactive; release on closing.
4. **Security**: No executing JSON, external shader/plugin paths or XAML. Imports never
   overwrite an existing preset. Unknown active renderer fails closed.
5. **Default**: Restores the host's original appearance; do not change the host's saved
   settings when previewing or canceling.
6. **Readability**: Apply `ThemeSession.Contrast` to host text/hover/disabled styles;
   selected theme background does not itself recolor arbitrary native controls.
7. **Validation**: Confirm resize/DPI, drag, focus/hover, dialog layering, text contrast,
   FPS/CPU, disposal and Reset/Save/Cancel **in each actual target application**.

## WinForms (.NET 10)

```csharp
using PortableThemes.Core;
using PortableThemes.WinForms;

// In the existing form's initialization after controls are created:
_catalog = new ThemeCatalog("EasyVersionBackup");
_host = new ThemeWinFormsHost(this, _catalog.Load(settings.VisualThemeId));
_host.Register(themeBackdropPanel);   // ThemeBackdropPanel, not a normal Panel
_host.Register(themeBackdropLabel);   // optional ThemeBackdropLabel
_host.Register(themeBackdropButton);  // optional ThemeBackdropButton
_host.Register(themeBackdropCheckBox); // optional ThemeBackdropCheckBox
_host.Register(themeBackdropGrid);     // optional ThemeBackdropDataGridView
_host.Register(themeBackdropTitleBar); // optional ThemeBackdropTitleBar
// If this form derives from ThemeBackdropForm, also register this.

// Settings live preview (do not save yet):
_host.Apply(_catalog.Load(proposedId));

// Cancel, using the application's original stored ID:
_host.Apply(_catalog.Load(settings.VisualThemeId));

// Reduced Motion (only current window's visual behavior):
_host.Configure(_host.Session.Options with { ReducedMotion = true });

// FormClosed / Dispose: _host.Dispose().
```

All opted-in surfaces draw the **same cached global window bitmap** at correct offsets.
Grid painting preserves cell content and host event handlers; tint opacity can be adjusted
with HeaderTintOpacity, CellTintOpacity, SelectionTintOpacity and EmptyTintOpacity.
Labels, checkboxes and client-area title bars expose ThemeTintOpacity (0–255).
Apply foreground, header, selection and border colors using Session.Contrast and restore
original host styles for Default. Standard ComboBox/CheckedListBox still need host-specific
styling. Native window chrome is unchanged; a custom caption panel does not provide drag,
resize or system-menu behavior. Do not replace controls globally.

The included `Samples/WinFormsDemo` compiles as a standalone application when the
.NET 10 SDK / Windows Forms targeting pack are available. Its `Save` is demo state,
not persistence to an external application.

## WPF (.NET 10)

```csharp
using PortableThemes.Core;
using PortableThemes.Wpf;

var catalog = new ThemeCatalog("GlueDock");
var backdrop = new ThemeBackdropElement(catalog.Load(savedThemeId));
// Place backdrop as first child of a Grid, behind ordinary controls and title bar.
// Text/controls use the host's existing resource dictionaries.
backdrop.Apply(catalog.Load(previewThemeId));
// On window closing: backdrop.Dispose();
```

Use only one backdrop per scene; put the title bar and controls above the same drawn
image instead of running separate animations. For multiple windows, use one session
per window. The `ThemeBackdropElement` has `IsHitTestVisible=false`.

## Avalonia (.NET 10)

Link `PortableThemes.Avalonia.Source/ThemeBackdropControl.cs` into an existing app
that already references Avalonia, then reference Core. Put the control at the back
of an existing Grid. Use `ThemeSession.Contrast` to populate existing `Theme.axaml`
resource colors, not to replace the application's visual tree. Dispose on closing.
This source adapter is intentionally not a new NuGet-dependent Avalonia project.

## Import details

- Preset schema remains `GlassEffectSchemaVersion: 1` and legacy GlueDock colors.
- New supported `Background` renderers: `Smoke`, `Aurora`, `Ember`, `DeepCurrent`, `Gradient`.
- Legacy supported `Particles` renderers: `GlowDot`, `Flame` (procedural approximation).
- JSON up to 512 KiB, limited nesting/effects/counts, validated ARGB hex colors, finite bounded numeric values (signed Int32 seeds), and rejected duplicate effect parameters.
- `Shared/ThemeJsonSafety.cs` is linked into Core. Source-reference consumers must copy both `Shared/*.cs`; their legacy import store keeps particle-only support by default, and accepts the Core Background allowlist only with explicit `supportsBackgroundRenderers: true`.
- Theme files live in `%LOCALAPPDATA%/<AppId>/Themes/` by default.
- `ThemeCatalog.Load(missingId)` falls back to Default; importing a file never
  writes the host's settings or changes the active selection.

## Diagnostics and tests

`host.Diagnostics` exposes mean procedural render milliseconds, observed FPS,
output resolution and frame-buffer bytes. Run the no-dependency test project and
check Release/Debug Windows runtime performance. Import/preview animation does not
implicitly enable saving or native blur.
