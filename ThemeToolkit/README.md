> **rcloneWinLE integration:** this module contains only the Core, WPF adapter and test project from the supplied toolkit. WinForms, Avalonia, original GlueDock host sources and samples mentioned in the upstream documentation below are not included. The host uses a portable `themes/` directory and its existing Fluent controls.

# Portable Theme Toolkit 2.0 – optional class libraries

This is the recommended **reusable**, framework-independent engine for the supplied WPF/Avalonia
GlueDock theme reference. It is **not** a replacement for the original adapters,
application settings or rendering effects. The original rendering references and source presets remain intact; the shared importer now uses a common validation helper.

## Components

| Component | Target | Purpose |
|---|---|---|
| `PortableThemes.Core` | `net10.0` | Validated JSON themes; deterministic animation; 2-keyframe interpolation; reusable buffers; contrast palettes; diagnostics; non-destructive import |
| `PortableThemes.WinForms` | `net10.0-windows` | Opt-in backgrounds for Forms, title-bar Panels, Labels, Buttons, CheckBoxes and DataGridViews; one timer/frame per window |
| `PortableThemes.Wpf` | `net10.0-windows` | Opt-in background element; reusable `WriteableBitmap`; window lifecycle |
| `PortableThemes.Avalonia.Source` | Link into existing Avalonia app | Opt-in control using the host's already referenced Avalonia packages |
| `PortableThemes.Tests` | `net10.0` | Dependency-free executable regression test program |
| `Samples/WinFormsDemo` | `net10.0-windows` | Standalone example with live preview, JSON import, Save/Cancel and Reduced Motion |

### Building / running

Visual Studio 2026 or a .NET 10 SDK is required:

```powershell
dotnet build Library/PortableThemes.Core/PortableThemes.Core.csproj
dotnet build Library/PortableThemes.WinForms/PortableThemes.WinForms.csproj
dotnet build Library/PortableThemes.Wpf/PortableThemes.Wpf.csproj
dotnet run --project Library/PortableThemes.Tests/PortableThemes.Tests.csproj
dotnet run --project Library/Samples/WinFormsDemo/WinFormsDemo.csproj
```

No third-party NuGet packages are added by Core, WinForms or WPF.
Avalonia source is linked to a project that already references Avalonia.

## Minimal integration

1. Add a Project Reference to **Core** and exactly the adapter your app uses.
2. Create one `ThemeCatalog("YourAppId")`, and load the ID from your **existing** settings.
3. Create one scene/host **per window**, and opt in background surfaces where desired.
4. Use `host.Apply(catalog.Load(id))` for live preview. **Save/Cancel** is performed by
   the app's existing settings service. `Import` only creates a validated theme file.
5. Use `host.Configure(host.Session.Options with { ReducedMotion = true })` to freeze motion.
6. Dispose/stop the host when closing the window. The underlying app remains responsible
   for text controls, focus, navigation, z-order, native dialogs and backup logic.

See `INTEGRATION.md` for platform-specific code samples and invariants.

## Core effects

New JSON `GlassEffects` / `Type: Background` renderers: `Smoke`, `Aurora`, `Ember`,
`DeepCurrent`, and `Gradient`. The legacy `Particles: GlowDot` and `Particles: Flame`
are recognized. Flame is approximated by the new procedural ember field instead of
oval sprites. Existing WPF/Avalonia references remain untouched and keep their
original implementations; use this new Core+adapter for the new effect pipeline.

**16 curated, independent built-in presets:** Acrylic, AcrylicDark, AeroGlass,
Aurora, Campfire, CrimsonAbyssSmoke, CyanAbyssSmoke, Cyan_Abyss_Animated, DeepCurrent, Default,
EmberFlow, Fire, Glowingstars, LightAcrylic, Mica, Violent.

Campfire uses EVB's refined speed, scale and localized flame bed; the separate Cyan Abyss animated variant retains its EVB ID. Existing CyanAbyssSmoke remains selectable. Smoke is rendered by the shared Core on all three platforms, not by a second WinForms renderer.

Original input files stay under `/Presets` unchanged, including older Fireplace2/3
for reference. `ThemeCatalog.Load("Fireplace2" / "Fireplace3")` maps to Campfire,
without exposing deprecated presets in the new catalog.

## Performance & design contracts

- One per-window session, UI-thread clock and bounded frame buffers; no global timer.
- Procedural keyframes computed at 8 Hz; linear interpolation displays them at the
  host's configured FPS. Dynamic quality bounds texture size and stored memory.
- No per-pixel `JsonElement` access, timers, GPU work, temporary bitmap allocation,
  external effects or Win32 injection.
- `ReducedMotion` freezes a deterministic frame and stops periodic repainting.
- Hidden, minimized, inactive and closed windows pause/stop rendering.
- Styles and native control states remain owned by the application; contrast helpers
  return **computed colors**, they do not silently rewrite styles.
- Theme input is **data only**; unknown active effect types are rejected and cannot
  be loaded as arbitrary code, XAML, native shaders or filesystem resources.
- Default does not override the application's existing appearance.

## Explicit limitations

- This portable pipeline is an **approximate visual port**, not pixel-identical to
  the original WPF-only glass/blur or all legacy effect layer animations.
- Native Acrylic/Mica/Windows composition blur is **not** implemented by this library.
- The opt-in title-bar panel paints a client-area backdrop; native window chrome, custom caption buttons and hit testing remain the host application's responsibility.
- WinForms transparent standard ComboBox/CheckedListBox controls still require
  host-specific painting if their background should show through.
- `ThemeContrastPalette` guarantees the computed static-color choices against its
  composite background; **the application must actually apply them** to its controls.
  Animated-image contrast depends on control overlays and should be visually checked.
- Renderer correctness, CPU/RAM use, flicker and drawing appearance still require
  compilation and tests in the target app on Windows.

## License

The original reference bundle includes GPLv3 and third-party notices in `Licenses/`.
Nothing in this extension relicenses those files. If integrating these components into
an MIT/closed-source application, **check GPL compatibility or obtain appropriate
permission** before distribution.
