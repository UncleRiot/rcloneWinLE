using System.Diagnostics;
using System.Text.Json;
using RcloneWinLE.Core;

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
            Check(loaded.Mappings[0].Id == settings.Mappings[0].Id && loaded.StartMinimized, "Settings roundtrip preserves cache identity and preferences");
        Check(!loaded.Mappings[0].NetworkMode, "Existing settings use fixed-disk presentation by default");
        settings.Mappings[0].NetworkMode = true; store.Save(settings);
        Check(store.Load().Mappings[0].NetworkMode, "Network-drive preference persists across restart");
            settings.StartMinimized = false; store.Save(settings);
            Check(File.Exists(file + ".bak"), "Atomic settings replacement preserves previous configuration");
            string broken = "{\"SchemaVersion\":99}"; File.WriteAllText(file, broken);
            bool rejected = false;
            try { store.Load(); } catch (InvalidDataException) { rejected = true; }
            Check(rejected && File.ReadAllText(file) == broken, "Future schema is rejected without overwriting the file");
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
