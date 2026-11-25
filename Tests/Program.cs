using System.Diagnostics;
using System.Text.Json;
using RcloneWinLE.Core;
using RcloneWinLE.Services;
using RcloneWinLE.ViewModels;

namespace RcloneWinLE.Checks;

internal static class Program
{
    private static int _checks;

    public static async Task<int> Main(string[] args)
    {
        if (args is ["--child-env"])
        {
            Console.WriteLine(Environment.GetEnvironmentVariable("RCLONE_RC") ?? "missing");
            Console.WriteLine(Environment.GetEnvironmentVariable("RCLONE_CONFIG_PASS") ?? "missing");
            return 0;
        }
        if (args is ["--child-wait", var started])
        {
            await File.WriteAllTextAsync(started, Environment.ProcessId.ToString());
            await Task.Delay(TimeSpan.FromMinutes(5));
            return 0;
        }
        try
        {
            CheckModels();
            CheckSettings();
            CheckAppReleases();
            CheckLocalizationAndArchives();
            CheckDriveRows();
            await CheckProcessRunnerAsync();
            await EngineChecks.RunAsync(Check);
            await MountChecks.RunAsync(Check);
            int index = Array.IndexOf(args, "--rclone");
            if (index >= 0 && index + 1 < args.Length)
                await ConfigurationChecks.RunAsync(Check, Path.GetFullPath(args[index + 1]));
            else Console.WriteLine("SKIP: Real rclone configuration checks (supply --rclone <executable>). Windows mount/UI tests are manual.");
            Console.WriteLine($"PASS: {_checks} checks. No live OneDrive or Windows mount session was used.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("FAILED: " + description);
        _checks++;
        Console.WriteLine("PASS: " + description);
    }

    private static void CheckModels()
    {
        var one = new RemoteInfo("My OneDrive", "onedrive");
        var crypt = new RemoteInfo("Vault", "crypt", "My OneDrive:encrypted");
        IReadOnlyList<RemoteInfo> remotes = [one, crypt];
        DriveMapping mapping = new() { Name = "Private Dateien", RemoteName = "Vault", RemotePath = "Dokumente/a & b", DriveLetter = "Y" };
        Check(MappingValidation.Validate(mapping, [], remotes).Count == 0, "Crypt mapping resolves to its OneDrive base");
        Check(MappingValidation.IsOneDrive(crypt, remotes), "Crypt chain uses shared backend resolver");
        var cycle = new RemoteInfo("Cycle", "crypt", "Cycle:folder");
        Check(!MappingValidation.IsOneDrive(cycle, [cycle]), "Cyclic crypt configurations are rejected");
        var localCrypt = new RemoteInfo("LocalVault", "crypt", "C:/files");
        Check(!MappingValidation.IsOneDrive(localCrypt, [localCrypt]), "Local encrypted directories are not offered as OneDrive");
        var duplicate = mapping.Copy(); duplicate.Id = Guid.NewGuid();
        Check(MappingValidation.Validate(mapping, [duplicate], remotes).Count > 0, "Duplicate drive letters rejected");
        var missing = JsonSerializer.Deserialize<DriveMapping>("{\"Name\":null}") ?? throw new Exception();
        Check(MappingValidation.Validate(missing, []).Count > 0, "Null JSON field gives controlled validation error");
        var traversal = mapping.Copy(); traversal.RemotePath = "folder/../another";
        Check(MappingValidation.Validate(traversal, []).Count > 0, "Relative parent path rejected");
        var commandLike = mapping.Copy(); commandLike.RemoteName = "--rc";
        Check(MappingValidation.Validate(commandLike, []).Count > 0, "Flag-like remote name rejected");
        var args = MountArguments.Build(mapping, Path.GetFullPath("rclone.conf"), Path.GetFullPath("log.txt"));
        Check(args[1] == "Vault:Dokumente/a & b", "Cloud path is kept as one argv element");
        Check(!args.Any(x => x.StartsWith("--rc", StringComparison.Ordinal)), "Mount never enables remote control HTTP");
        Check(!args.Contains("--cache-dir") && args[args.IndexOf("--vfs-cache-mode") + 1] == "off", "Disabled cache does not silently opt in");
        mapping.CacheMode = VfsCacheMode.Writes; mapping.CacheDirectory = Path.Combine(Path.GetTempPath(), "rcloneWinLE-cache-tests");
        var cached = MountArguments.Build(mapping, Path.GetFullPath("rclone.conf"), Path.GetFullPath("log.txt"));
        Check(cached[cached.IndexOf("--cache-dir") + 1].EndsWith(mapping.Id.ToString("N")), "Per-mapping VFS cache identity is stable and isolated");
        mapping.ReadOnly = true;
        Check(MountArguments.Build(mapping, "config", "log").Contains("--read-only"), "Read-only option reaches the engine");
        Check(MountArguments.VolumeName(mapping) == "Private Dateien", "Fixed drive displays user-selected name in Explorer");
        Check(!MountArguments.Build(mapping, "config", "log").Contains("--network-mode"), "Fixed drive omits network-mode");
        var spaces = mapping.Copy(); spaces.Name = "OneDrive Private Daten";
        Check(MountArguments.VolumeLabel(spaces) == "OneDrive Private Daten", "Explorer label keeps spaces");
        mapping.NetworkMode = true;
        Check(MountArguments.VolumeName(mapping).StartsWith(@"\\rcloneWinLE\Private_Dateien-", StringComparison.Ordinal), "Network share retains unique identity");
        Check(MountArguments.Build(mapping, "config", "log").Contains("--network-mode"), "Optional network-mode is explicit");
        mapping.DriveLetter = "A";
        Check(MappingValidation.Validate(mapping, []).Count == 0, "All A-Z drive letters may be configured when free");
    }

    private static void CheckAppReleases()
    {
        using var published = JsonDocument.Parse("""
            [
              {"tag_name":"v0.7.4.9","html_url":"https://github.com/UncleRiot/rcloneWinLE/releases/tag/v0.7.4.9"},
              {"tag_name":"v0.7.4.10-beta.2","body":"New features","html_url":"https://github.com/UncleRiot/rcloneWinLE/releases/tag/v0.7.4.10-beta.2"},
              {"tag_name":"v0.7.4.10-beta.11","body":"Newer preview","html_url":"https://example.org/unsafe"},
              {"tag_name":"v0.7.5.0","draft":true}
            ]
            """);
        var result = AppReleaseService.SelectLatest(published.RootElement, new Version(0, 7, 4, 9));
        Check(result is { IsNewer: true, Version: "0.7.4.10-beta.11", Notes: "Newer preview" } && result.Url == AppIdentity.ReleasesUrl,
            "App release lookup compares four components and numeric prereleases, ignores drafts and rejects untrusted links");
        Check(AppReleaseService.SelectLatest(published.RootElement, new Version(0, 7, 4, 10)) is { IsNewer: false },
            "Stable version sorts above its prereleases");
        using var empty = JsonDocument.Parse("[]");
        Check(AppReleaseService.SelectLatest(empty.RootElement, new Version(0, 7, 4, 7)) is null,
            "A repository without releases is distinct from an update-check error");
        Check(SettingsStore.Deserialize("{}"u8.ToArray()).AutoCheckForUpdates, "Existing settings default to automatic app update checks");
        Check(!SettingsStore.Deserialize(SettingsStore.Serialize(new AppSettings { AutoCheckForUpdates = false })).AutoCheckForUpdates,
            "Disabled update check survives settings serialization");
    }

    private static void CheckSettings()
    {
        string dir = Path.Combine(Path.GetTempPath(), "rcloneWinLE-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "settings.json");
            SettingsStore store = new(file);
            AppSettings settings = new() { StartMinimized = true, Mappings = [new() { RemoteName = "OneDrive" }] };
            store.Save(settings);
            AppSettings loaded = store.Load();
            Check(loaded.Theme == AppTheme.Auto && SettingsStore.Deserialize("{}"u8.ToArray()).Theme == AppTheme.Auto,
                "Existing settings without appearance preference follow Windows by default");
            foreach (var theme in Enum.GetValues<AppTheme>())
            {
                settings.Theme = theme; store.Save(settings);
                Check(store.Load().Theme == theme, "Appearance preference roundtrip: " + theme);
            }
            bool invalidTheme = false;
            try { SettingsStore.Serialize(new AppSettings { Theme = (AppTheme)99 }); }
            catch (InvalidDataException) { invalidTheme = true; }
            Check(invalidTheme, "Invalid appearance values rejected");
            Check(loaded.Mappings[0].Id == settings.Mappings[0].Id && loaded.StartMinimized, "Settings roundtrip preserves cache identity and preferences");
        Check(!loaded.Mappings[0].NetworkMode, "Existing settings use fixed-disk presentation by default");
        settings.Mappings[0].NetworkMode = true; store.Save(settings);
        Check(store.Load().Mappings[0].NetworkMode, "Network-drive preference persists across restart");
            settings.StartMinimized = false; store.Save(settings);
            Check(File.Exists(file + ".bak"), "Atomic settings replacement preserves previous configuration");
            string customBackup = Path.Combine(dir, "custom-backups"); Directory.CreateDirectory(customBackup);
            string customCache = Path.Combine(dir, "custom-cache");
            var portable = new SettingsStore(file, () => customBackup);
            var beforeDraft = portable.Load();
            var draft = SettingsStore.Deserialize(SettingsStore.Serialize(beforeDraft));
            draft.DefaultCacheDirectory = customCache; draft.BackupDirectory = customBackup;
            draft.Mappings[0].Name = "Draft";
            Check(beforeDraft.Mappings[0].Name != draft.Mappings[0].Name && portable.Load().Mappings[0].Name == beforeDraft.Mappings[0].Name,
                "Wizard draft is detached from both the original settings object and persisted configuration");
            portable.Save(draft);
            Check(File.Exists(Path.Combine(customBackup, "settings.json")) && portable.Load().BackupDirectory == customBackup &&
                portable.Load().DefaultCacheDirectory == customCache && portable.Load().Mappings[0].Id == beforeDraft.Mappings[0].Id,
                "Custom backup destination and default cache path persist without changing mapping identity");
            // Exercise both directions of each startup preference with existing storage/mappings.
            for (int mask = 7; mask >= 0; mask--)
            {
                var next = portable.Load();
                next.StartWithWindows = (mask & 1) != 0;
                next.StartMinimized = (mask & 2) != 0;
                next.CloseToTray = (mask & 4) != 0;
                portable.Save(next);
                var reloaded = new SettingsStore(file).Load();
                Check(reloaded.StartWithWindows == next.StartWithWindows && reloaded.StartMinimized == next.StartMinimized &&
                    reloaded.CloseToTray == next.CloseToTray && reloaded.BackupDirectory == customBackup &&
                    reloaded.DefaultCacheDirectory == customCache && reloaded.Mappings[0].Id == beforeDraft.Mappings[0].Id,
                    "Startup preferences persist in both directions without changing storage or mapping identity");
            }
            draft.BackupDirectory = "relative";
            bool relativeRejected = false;
            try { SettingsStore.Validate(draft); } catch (InvalidDataException) { relativeRejected = true; }
            Check(relativeRejected, "Relative backup paths are rejected");
            string broken = "{\"SchemaVersion\":99}"; File.WriteAllText(file, broken);
            bool rejected = false;
            try { store.Load(); } catch (InvalidDataException) { rejected = true; }
            Check(rejected && File.ReadAllText(file) == broken, "Future schema is rejected without overwriting the file");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static void CheckDriveRows()
    {
        var plain = new DriveMapping { DriveLetter = "O", RemoteName = "OneDrive" };
        var crypt = new DriveMapping { DriveLetter = "Y", RemoteName = "Vault" };
        IReadOnlyList<RemoteInfo> remotes = [new("OneDrive", "onedrive"), new("Vault", "crypt", "OneDrive:encrypted")];
        var first = new MappingRow(plain, remotes);
        var second = new MappingRow(crypt, remotes);
        var vm = new MainViewModel();
        vm.Mappings.Add(first); vm.Mappings.Add(second);
        Check(!first.IsEncrypted && second.IsEncrypted, "Drive icons distinguish Crypt from unencrypted profiles");
        Check(!first.IsConnected && first.CanEdit && first.ConnectionAction == L.Text("Connect"), "Disconnected drive can connect and be edited");
        first.Update(new(plain.Id, MountState.Connected, "mounted", 123));
        Check(first.IsConnected && first.NeedsDisconnect && !first.CanEdit && first.ConnectionAction == L.Text("Disconnect"), "Connected drive offers disconnect and not edit");
        Check(vm.ConnectedSummary == L.Text("UiConnectedSummary", 1, 2), "Summary counts actual connected drives only");
        second.Update(new(crypt.Id, MountState.Reconnecting, "retry"));
        Check(second.NeedsDisconnect && second.CanToggleConnection && !second.CanEdit, "Pending reconnect can be stopped but not edited");
        second.Update(new(crypt.Id, MountState.Error, "active process", 456));
        Check(second.NeedsDisconnect && !second.IsConnected && !second.CanEdit, "Error with a live process still offers controlled disconnect");
        second.Update(new(crypt.Id, MountState.Error, "no process"));
        Check(!second.NeedsDisconnect && second.CanEdit && second.ConnectionAction == L.Text("Connect"), "Inactive error offers retry");
        first.Update(new(plain.Id, MountState.Disconnecting, "stopping", 123));
        Check(!first.CanToggleConnection && !first.IsConnected, "Disconnect-in-progress prevents duplicate operation");
        first.Update(new(plain.Id, MountState.Disconnected, "stopped"));
        Check(vm.ConnectedSummary == L.Text("UiConnectedSummary", 0, 2), "Summary reflects disconnects");
        L.Select("de");
        Check(first.ConnectionAction == L.Text("Connect") && vm.ConnectedSummary == "0 von 2 verbunden", "Row action and summary use the live language catalog");
        L.Select("en");
    }

    private static void CheckLocalizationAndArchives()
    {
        int languageChanges = 0;
        EventHandler listener = (_, _) => languageChanges++;
        L.Select("en");
        L.LanguageChanged += listener;
        try
        {
            L.Select("de");
            Check(L.Text("Settings") == "Einstellungen", "German catalog resolves settings label");
            var detail = MountMessage.Key("DriveMounted");
            string german = detail.ToString();
            L.Select("en");
            Check(L.Text("Settings") == "Settings", "English catalog resolves settings label");
            Check(detail.ToString() == L.Text("DriveMounted") && detail.ToString() != german,
                "Existing localized mount details follow the active language");
            L.Select("unsupported");
            Check(L.Text("Settings") == "Settings", "Unknown language falls back to English");
            Check(languageChanges == 2, "Language change fires only when the resolved language changes");
        }
        finally { L.LanguageChanged -= listener; }
        string dir = Path.Combine(Path.GetTempPath(), "rcloneWinLE-archive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            AppSettings settings = new() { Language = "de", Theme = AppTheme.Dark, StartWithWindows = true, StartMinimized = true,
                CloseToTray = false, AutoCheckForUpdates = false, BackupDirectory = Path.Combine(dir, "backups"), DefaultCacheDirectory = Path.Combine(dir, "cache"),
                Mappings = [new() { RemoteName = "OneDrive", AutoConnect = true }] };
            string plain = Path.Combine(dir, "plain.zip");
            using var settingsOnly = new PortableSettings(settings, null, null);
            SettingsArchive.Write(plain, settingsOnly, null);
            using var restored = SettingsArchive.Read(plain, null);
            Check(restored.Config is null && restored.Key is null && restored.Settings.Language == "de" && restored.Settings.Theme == AppTheme.Dark &&
                restored.Settings.StartWithWindows && restored.Settings.StartMinimized && !restored.Settings.CloseToTray && !restored.Settings.AutoCheckForUpdates &&
                restored.Settings.Mappings[0].Id == settings.Mappings[0].Id && restored.Settings.Mappings[0].AutoConnect &&
                restored.Settings.BackupDirectory == settings.BackupDirectory && restored.Settings.DefaultCacheDirectory == settings.DefaultCacheDirectory,
                "Plain settings archive preserves language, appearance, startup behavior and mapping identity without credentials");
            // ANCHOR VISUAL_THEME_ARCHIVE: selected imported JSON follows the portable settings;
            // legacy archives default to no effect and never require a preset entry.
            Check(restored.Settings.VisualThemeId == PortableThemes.Core.ThemeCatalog.DefaultId &&
                !restored.Settings.VisualThemeReducedMotion && restored.ThemePreset is null, "Legacy/default appearance fallback");
            var themeCatalog = new PortableThemes.Core.ThemeCatalog("rcloneWinLE", Path.Combine(dir, "themes"));
            Check(themeCatalog.List().Count(x => !x.IsImported) == 16, "All toolkit presets are available");
            byte[] preset = """{"Name":"Archive check","DockBackgroundColor":"#141C24"}"""u8.ToArray();
            var imported = themeCatalog.ImportBytes("TestTheme", preset);
            var importedAgain = themeCatalog.ImportBytes("TestTheme", preset);
            Check(imported.Id != importedAgain.Id && themeCatalog.ReadImported(imported.Id)!.SequenceEqual(preset),
                "Non-destructive theme import");
            var themedSettings = SettingsStore.Deserialize(SettingsStore.Serialize(settings));
            themedSettings.VisualThemeId = imported.Id;
            themedSettings.VisualThemeReducedMotion = true;
            string themeArchive = Path.Combine(dir, "theme.zip");
            using (var themed = new PortableSettings(themedSettings, null, null, preset))
                SettingsArchive.Write(themeArchive, themed, null);
            using (var themeResult = SettingsArchive.Read(themeArchive, null))
                Check(themeResult.Settings.VisualThemeId == imported.Id && themeResult.Settings.VisualThemeReducedMotion &&
                    themeResult.ThemePreset!.SequenceEqual(preset), "Unencrypted selected theme archive roundtrip");
            string themedEncrypted = Path.Combine(dir, "theme-encrypted.zip");
            using (var themed = new PortableSettings(themedSettings, [1, 2, 3], [4, 5, 6], preset))
                SettingsArchive.Write(themedEncrypted, themed, "test-password-123");
            using (var themeResult = SettingsArchive.Read(themedEncrypted, "test-password-123"))
                Check(themeResult.ThemePreset!.SequenceEqual(preset) && themeResult.Config!.SequenceEqual(new byte[] {1, 2, 3}),
                    "Encrypted theme and credential archive roundtrip");
            bool invalidPreset = false;
            try { using var invalid = new PortableSettings(themedSettings, null, null, "{}"u8.ToArray()); SettingsArchive.Write(themeArchive, invalid, null); }
            catch (InvalidDataException) { invalidPreset = true; }
            Check(invalidPreset, "Invalid selected theme JSON rejected");
            string encrypted = Path.Combine(dir, "encrypted.zip");
            using var all = new PortableSettings(settings, [1, 2, 3], [4, 5, 6]);
            bool blocked = false;
            try { SettingsArchive.Write(encrypted, all, null); } catch (InvalidDataException) { blocked = true; }
            Check(blocked && !File.Exists(encrypted), "Unencrypted credential export rejected");
            SettingsArchive.Write(encrypted, all, "test-password-123");
            using var decrypted = SettingsArchive.Read(encrypted, "test-password-123");
            Check(decrypted.Config!.SequenceEqual(all.Config!) && decrypted.Key!.SequenceEqual(all.Key!), "Encrypted archive roundtrip preserves credentials");
            bool badPassword = false;
            try { using var wrong = SettingsArchive.Read(encrypted, "incorrect-password"); }
            catch (InvalidDataException) { badPassword = true; }
            Check(badPassword, "Wrong ZIP password rejected");
            string protectedSettings = Path.Combine(dir, "protected-settings.zip");
            SettingsArchive.Write(protectedSettings, settingsOnly, "test-password-123");
            using var protectedResult = SettingsArchive.Read(protectedSettings, "test-password-123");
            Check(protectedResult.Config is null && protectedResult.Settings.Language == "de" && protectedResult.Settings.Theme == AppTheme.Dark, "Settings-only AES archive roundtrip");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static async Task CheckProcessRunnerAsync()
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("No process path");
        List<string> prefix = [];
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) prefix.Add(typeof(Program).Assembly.Location);
        var runner = new RcloneProcessRunner();
        string? previous = Environment.GetEnvironmentVariable("RCLONE_RC");
        Environment.SetEnvironmentVariable("RCLONE_RC", "true");
        try
        {
            var result = await runner.RunAsync(executable, [.. prefix, "--child-env"], new Dictionary<string,string> { ["RCLONE_CONFIG_PASS"] = "test-only-key" });
            Check(result.ExitCode == 0 && result.Output.Split('\n')[0].Trim() == "missing", "Inherited RC environment cannot enable a server");
            Check(result.Output.Contains("test-only-key", StringComparison.Ordinal), "Explicit per-child environment is passed");
        }
        finally { Environment.SetEnvironmentVariable("RCLONE_RC", previous); }
        string marker = Path.Combine(Path.GetTempPath(), "rcloneWinLE-child-" + Guid.NewGuid().ToString("N"));
        bool timedOut = false;
        try
        {
            try { await runner.RunAsync(executable, [.. prefix, "--child-wait", marker], timeout: TimeSpan.FromSeconds(2)); }
            catch (TimeoutException) { timedOut = true; }
            Check(timedOut && File.Exists(marker), "Timed-out CLI command reports a timeout after child startup");
            int pid = int.Parse(await File.ReadAllTextAsync(marker));
            bool gone;
            try { using var process = Process.GetProcessById(pid); gone = process.HasExited; } catch (ArgumentException) { gone = true; }
            Check(gone, "Timed-out bounded CLI child was reaped");
        }
        finally { if (File.Exists(marker)) File.Delete(marker); }
    }
}

internal static class ListExtensions
{
    public static int IndexOf(this IReadOnlyList<string> list, string item)
    {
        for (int i = 0; i < list.Count; i++) if (list[i] == item) return i;
        return -1;
    }
}
