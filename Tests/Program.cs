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
            CheckDataRoot();
            CheckTrayTransfers();
            CheckCentralCache();
            CheckSettings();
            CheckAppReleases();
            CheckLocalizationAndArchives();
            CheckBackupSchedule();
            CheckDriveRows();
            await CheckProcessRunnerAsync();
            await EngineChecks.RunAsync(Check);
            await MountChecks.RunAsync(Check);
            await StatusFeedChecks.RunAsync(Check);
            await CheckPipeChecks.RunAsync(Check);
            UploadJournalChecks.Run(Check);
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

    private static void CheckDataRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "rcloneWinLE-data-" + Guid.NewGuid().ToString("N"));
        string app = Path.Combine(root, "app"), data = Path.Combine(root, "data"), copy = Path.Combine(root, "copy");
        try
        {
            Directory.CreateDirectory(app);
            Check(DataRootArgument.Resolve([], app) == new DataRootArgument.Result(null), "No --data and no pointer keep the portable default");
            Check(DataRootArgument.Resolve(["--data"], app).InvalidPath is not null, "--data without a folder is refused");
            Check(DataRootArgument.Resolve(["--data", "relative"], app).InvalidPath is not null, "--data needs an absolute path");
            Directory.CreateDirectory(Path.Combine(data, "Settings"));
            Check(DataRootArgument.Resolve(["--data", data], app).InvalidPath is not null, "--data refuses a folder without settings");
            File.WriteAllText(Path.Combine(data, "Settings", "settings.json"), "{}");
            Check(DataRootArgument.Resolve(["--autostart", "--data", data], app) == new DataRootArgument.Result(data, true), "--data accepts an existing installation");
            Check(DataRootArgument.Resolve(["--data", data + "\""], app).Root == data, "--data tolerates the stray quote of a trailing backslash");
            DataRootArgument.WritePointer(app, data);
            Check(DataRootArgument.Resolve([], app) == new DataRootArgument.Result(data), "The pointer file selects the data folder");
            Check(DataRootArgument.Resolve(["--data", app], copy) == new DataRootArgument.Result(data, true), "--data follows the installation's pointer");
            Directory.CreateDirectory(Path.Combine(data, "config", ".wizard-x"));
            File.WriteAllText(Path.Combine(data, "config", "rclone.conf"), "x");
            File.WriteAllText(Path.Combine(data, "config", ".wizard-x", "stale"), "x");
            DataRootArgument.Copy(data, copy, path => Directory.CreateDirectory(path));
            Check(DataRootArgument.HasData(copy) && File.Exists(Path.Combine(copy, "config", "rclone.conf"))
                && !Directory.Exists(Path.Combine(copy, "config", ".wizard-x")) && DataRootArgument.HasData(data), "Data is copied, originals are kept");
            bool refused = false;
            try { DataRootArgument.Copy(data, copy, path => Directory.CreateDirectory(path)); }
            catch (IOException) { refused = true; }
            Check(refused, "A used target is never overwritten");
            using (var queued = System.Text.Json.JsonDocument.Parse("{\"queue\":[{},{}]}"))
                Check(RcloneWinLE.Services.MountService.CountQueued(queued.RootElement) == 2 && RcloneWinLE.Services.MountService.CountQueued(default) == 0, "Waiting uploads are counted from the queue");
            Check(!AutostartEntry.IsSourceBuild(app), "An installed copy may own the autostart");
            File.WriteAllText(Path.Combine(app, "rcloneWinLE.csproj"), "");
            Check(AutostartEntry.IsSourceBuild(Path.Combine(app, "bin", "Debug")), "Build outputs never own the autostart");
            File.Delete(Path.Combine(app, "rcloneWinLE.csproj"));
            Check(NativeLogDiagnostic.IsSignInExpired("couldn't fetch token: invalid_grant: maybe token expired?") && !NativeLogDiagnostic.IsSignInExpired("HTTP 403 access denied") && !NativeLogDiagnostic.IsSignInExpired(null), "Only a dead sign-in asks for signing in again");
            Check(DataRootArgument.Anchor(["--data", data + "\""], app) == data && DataRootArgument.Anchor([], app) == app, "The pointer belongs to the --data folder, else to the app folder");
            DataRootArgument.RemoveData(copy, [Path.Combine(copy, "config", "cache")]);
            Check(!DataRootArgument.HasData(copy) && Directory.Exists(Path.Combine(copy, "config")), "A move removes the old data but never a folder holding cache or backups");
            Directory.Delete(data, true);
            Check(DataRootArgument.Resolve([], app).InvalidPath is not null, "A missing data folder never starts an empty setup");
            DataRootArgument.WritePointer(app, app);
            Check(!File.Exists(Path.Combine(app, DataRootArgument.PointerFile)), "The application folder needs no pointer");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static void CheckTrayTransfers()
    {
        var now = DateTimeOffset.Parse("2026-12-01T12:00:02Z");
        var start = now.AddMinutes(-1);
        const string active = """
            {"time":"2026-12-01T12:00:01.123456789Z","stats":{"transferring":[{"name":"folder/a.txt","dstFs":"cloud:","percentage":42},{"name":"b.txt","srcFs":"cloud:","percentage":73},{"name":"c.txt"}]}}
            """;
        var snapshot = TrayTransferStatus.Parse(active, start, now);
        Check(snapshot is not null && snapshot.Transfers.Count == 3, "Tray parses active JSON stats including nanosecond timestamp");
        Check(snapshot!.Transfers[0] == new TrayTransfer("a.txt", TransferDirection.Upload, 42), "Streaming upload and file name");
        Check(snapshot.Transfers[1].Direction == TransferDirection.Download, "VFS download without destination filesystem");
        Check(snapshot.Transfers[2].Direction == TransferDirection.Unknown && snapshot.Transfers[2].Percent is null, "Missing direction/progress stays unknown");
        Check(TrayTransferStatus.Parse(active, now, now) is null, "Previous mount session ignored");
        Check(TrayTransferStatus.Parse(active, start, now.AddSeconds(10)) is null, "Stale snapshot ignored");
        Check(TrayTransferStatus.Parse("{", start, now) is null, "Partial log record ignored");
        Check(TrayTransferStatus.Parse("""{"time":"2026-12-01T12:00:02Z","stats":{}}""", start, now)?.Transfers.Count == 0, "Idle snapshot clears activity");
        using var live = JsonDocument.Parse("""{"bytes":100,"transferring":[{"name":"private/path.txt","srcFs":":local{ABC}://?/D:/cache","dstFs":"cloud:","bytes":100,"size":1000}]}""");
        var progress = new TransferProgress();
        for (int i = 0; i <= 30; i++)
        {
            var sample = TrayTransferStatus.ParseTransfers(live.RootElement, true);
            progress.Observe(sample, true, 100, now.AddSeconds(i * 2));
            Check(sample[0].Direction == TransferDirection.Upload, "Disambiguated local filesystem is recognized");
            Check(sample[0].Stalled == (i == 30), "Stall threshold uses consecutive byte observations");
        }
        var resumed = TrayTransferStatus.ParseTransfers(live.RootElement, true);
        resumed[0] = resumed[0] with { Bytes = 200 };
        progress.Observe(resumed, true, 200, now.AddSeconds(62));
        Check(!resumed[0].Stalled && progress.BytesPerSecond == 50, "Progress clears stall and computes observed byte rate");
        var lost = TrayTransferStatus.ParseTransfers(live.RootElement, true);
        progress.Observe(lost, false, null, now.AddSeconds(64));
        Check(!lost[0].Stalled && progress.BytesPerSecond is null, "Missing RC sample is not interpreted as zero speed");
        var again = TrayTransferStatus.ParseTransfers(live.RootElement, true);
        progress.Observe(again, true, 100, now.AddSeconds(66));
        Check(!again[0].Stalled && progress.BytesPerSecond is null, "Recovery after RC failure starts a new baseline");
        var inactive = new List<TrayTransfer> { new("read.bin", TransferDirection.Download, 4) { NoProgressSeconds = 60 }, new("write.bin", TransferDirection.Upload, 8) { NoProgressSeconds = 60 }, new("read2.bin", TransferDirection.Download, 4) { NoProgressSeconds = 59 } };
        TrayTransferStatus.ClassifyInactiveReads(inactive);
        Check(inactive[0].Phase == TransferPhase.InactiveRead && !inactive[0].Stalled, "Download inactivity is not a confirmed stall regardless of cache mode");
        Check(inactive[1].Stalled && inactive[2].Phase == TransferPhase.Active, "Uploads and recent downloads retain their state");
        var log = new[] { """{"time":"2026-12-01T12:00:01Z","msg":"HTTP status 429: private/path.txt"}""",
            """{"time":"2026-12-01T12:00:01Z","msg":"rc: reply status 503 private/path.txt"}""" };
        var codes = TransferDiagnostic.Classify(log, start, now);
        Check(codes.SequenceEqual(new[] { 429 }), "Diagnostic classification ignores RC history and emits only recognized numeric codes");
        var native = NativeLogDiagnostic.Analyze(new[] {
            """{"time":"2026-12-01T12:00:01Z","level":"error","msg":"failed to download: connection reset by peer private/path.txt"}""",
            """{"time":"2026-12-01T12:00:01Z","level":"debug","msg":"rc: reply status 503"}""",
            """{"time":"2026-12-01T12:00:01Z","level":"warning","msg":"HTTP status 429"}""",
            """{"time":"2026-12-01T11:00:01Z","level":"error","msg":"disk full"}"""
        }, start, now);
        Check(native.Errors == 1 && native.RecentErrors == 1 && native.Connection == 1 && native.VfsRead == 1 && native.DiskSpace == 0 && native.HttpStatusCodes.SequenceEqual(new[] { 429 }), "Native log classification excludes stale and RC debug records");
        var downloader = NativeLogDiagnostic.Analyze(new[] {
            """{"time":"2026-12-01T12:00:01Z","level":"error","msg":"vfs cache: failed to download: context canceled"}""",
            """{"time":"2026-12-01T12:00:01Z","level":"info","msg":"vfs cache: downloader: error count now 1: context canceled"}""",
            """{"time":"2026-12-01T12:00:01Z","level":"info","msg":"vfs cache: downloader: resetting error count to 0"}"""
        }, start, now);
        Check(downloader.DownloaderCancelled == 1 && downloader.DownloaderErrorCountReports == 1 && downloader.DownloaderRecoveries == 1, "Native downloader stages include INFO counter and recovery records");
        var fingerprints = NativeLogDiagnostic.Analyze(new[] {
            """{"time":"2026-12-01T12:00:01Z","level":"debug","msg":"vfs cache: checking remote fingerprint PRIVATE against cached fingerprint PRIVATE"}""",
            """{"time":"2026-12-01T12:00:01Z","level":"debug","msg":"vfs cache: removing cached entry as stale (remote fingerprint PRIVATE != cached fingerprint PRIVATE)"}""",
            """{"time":"2026-12-01T12:00:01Z","level":"debug","msg":"vfs cache: remote object has changed but local object modified - keeping it (remote fingerprint PRIVATE != cached fingerprint PRIVATE)"}""",
            """{"time":"2026-12-01T12:00:01Z","level":"error","msg":"vfs cache item: corrupt metadata: PRIVATE"}"""
        }, start, now);
        Check(fingerprints.FingerprintChecks == 1 && fingerprints.FingerprintInvalidations == 1 && fingerprints.FingerprintDirtyConflicts == 1 && fingerprints.CacheMetadataErrors == 1, "Native fingerprint diagnostics distinguish checks, invalidations and dirty conflicts");
        Check(!JsonSerializer.Serialize(fingerprints).Contains("PRIVATE", StringComparison.Ordinal), "No fingerprint values exported");
        var correlated = NativeLogDiagnostic.Analyze(new[] {
            """{"time":"2026-12-01T12:00:01Z","level":"error","object":"private/a/read.bin","msg":"vfs cache: failed to download: context canceled"}""",
            """{"time":"2026-12-01T12:00:01Z","level":"debug","object":"private/b/read.bin","msg":"vfs cache: removing cached entry as stale (remote fingerprint PRIVATE != cached fingerprint PRIVATE)"}""",
            """{"time":"2026-12-01T12:00:01Z","level":"error","msg":"context canceled"}"""
        }, start, now);
        var readA = new TrayTransfer("read.bin", TransferDirection.Download, 4) { FullPath = "private/a/read.bin" };
        var readB = readA with { FullPath = "private/b/read.bin" };
        Check(TrayTransferStatus.HasNativeEvent(correlated, readA, NativeTransferEvent.Cancelled) &&
            !TrayTransferStatus.HasNativeEvent(correlated, readB, NativeTransferEvent.Cancelled), "Same basename does not merge unrelated native events");
        Check(TrayTransferStatus.HasNativeEvent(correlated, readB, NativeTransferEvent.FingerprintInvalidation) &&
            !TrayTransferStatus.HasNativeEvent(correlated, readA, NativeTransferEvent.FingerprintInvalidation), "Fingerprint invalidation is attributed only to matching object");
        Check(!TrayTransferStatus.HasNativeEvent(correlated, readA, NativeTransferEvent.Cancelled, now), "Older cancellations do not count after later progress");
        Check(correlated.UnattributedTransferEvents == 1 && !JsonSerializer.Serialize(correlated).Contains("private/", StringComparison.Ordinal), "Unmatched events counted and object names never exported");
        Check(!JsonSerializer.Serialize(native).Contains("private/path.txt", StringComparison.Ordinal), "Native diagnostic does not export raw text");
        Check(progress.ObserveErrors(116) is null && progress.ObserveErrors(116) == 0 && progress.ObserveErrors(118) == 2 && progress.ObserveErrors(0) is null, "Error deltas distinguish historical errors and resets");
        var diagnostic = new TransferDiagnostic(true, true, 100, 0, 1, 1, 60, 2, 1, 1000, 0, false, codes);
        string report = JsonSerializer.Serialize(diagnostic);
        Check(!report.Contains("private/path.txt", StringComparison.Ordinal) && report.Contains("429", StringComparison.Ordinal), "Diagnostic DTO contains no source text");

    }

    private static void CheckCentralCache()
    {
        string dir = Path.Combine(Path.GetTempPath(), "rcloneWinLE-cache-migration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var mapping = new DriveMapping { RemoteName = "OneDrive", CacheMode = VfsCacheMode.Full, CentralCacheDirectory = dir };
            var settings = new AppSettings { DefaultCacheDirectory = dir, Mappings = [mapping] };
            var bytes = SettingsStore.Serialize(settings);
            using var json = JsonDocument.Parse(bytes);
            Check(!json.RootElement.GetProperty("Mappings")[0].TryGetProperty("CacheDirectory", out _), "Normal mappings do not persist a duplicate cache root");
            Check(SettingsStore.Deserialize(bytes).Mappings[0].EffectiveCacheDirectory == mapping.EffectiveCacheDirectory, "Central root and mapping identity survive roundtrip");
            mapping.LegacyCacheDirectory = Path.Combine(dir, "old");
            Check(SettingsStore.Deserialize(SettingsStore.Serialize(settings)).Mappings[0].LegacyCacheDirectory == mapping.LegacyCacheDirectory, "Legacy recovery root is retained exactly");
            string source = mapping.EffectiveCacheDirectory, destination = Path.Combine(dir, "new", mapping.Id.ToString("N"));
            string data = Path.Combine(source, "vfs", "file"), meta = Path.Combine(source, "vfsMeta", "file");
            Directory.CreateDirectory(Path.GetDirectoryName(data)!); Directory.CreateDirectory(Path.GetDirectoryName(meta)!);
            File.WriteAllText(data, "content");
            Check(!CentralCacheMigration.IsClean(source), "Missing VFS metadata blocks cache migration");
            File.WriteAllText(meta, """{"Dirty":true}""");
            Check(!CentralCacheMigration.IsClean(source), "Dirty metadata blocks cache migration");
            bool blocked = false;
            try { CentralCacheMigration.CopyCleanCache(source, destination, p => Directory.CreateDirectory(p), CancellationToken.None); }
            catch (IOException) { blocked = true; }
            Check(blocked && !Directory.Exists(destination), "Pending cache is not relocated");
            File.WriteAllText(meta, """{"Dirty":false}""");
            Check(CentralCacheMigration.IsClean(source), "Paired clean VFS metadata permits offline copy");
            CentralCacheMigration.CopyCleanCache(source, destination, p => Directory.CreateDirectory(p), CancellationToken.None);
            Check(File.ReadAllText(Path.Combine(destination, "vfs", "file")) == "content" && File.Exists(data), "Offline copy retains source cache");
            Check(TrayTransferStatus.VerifyCachePath(Path.Combine(destination, "vfs", "remote"), Path.Combine(destination, "vfsMeta", "remote"), destination), "Actual VFS paths verify against the isolated root");
            Check(!TrayTransferStatus.VerifyCachePath(Path.Combine(source, "vfs"), Path.Combine(source, "vfsMeta"), destination), "Wrong RC cache path is detected");
            var args = MountArguments.Build(mapping, "config", "log", "127.0.0.1:12345");
            Check(args.Contains("--rc") && args.Contains("--rc-no-auth=false") && args.Contains("127.0.0.1:12345") && !args.Contains("--rc-pass"), "Owned loopback RC arguments do not expose credentials");
            Check(args[args.IndexOf("--log-level") + 1] == "INFO", "Startup logging does not reveal RC environment credentials");
            var now = DateTimeOffset.Parse("2026-12-01T12:00:02Z");
            var traces = new[] { """{"time":"2026-12-01T12:00:01Z","msg":">_readAt: n=3, err=<nil>"}""", """{"time":"2026-12-01T12:00:01Z","msg":">_writeAt: n=5, err=<nil>"}""" };
            Check(TrayTransferStatus.ParseCacheActivity(traces, now.AddMinutes(-1), now) == (true, true), "Positive completed cache read and write traces are recognized");
            Check(TrayTransferStatus.ParseCacheActivity(traces, now.AddMinutes(-1), now.AddSeconds(5)) == (false, false), "Stale cache traces do not indicate activity");
            using var queue = JsonDocument.Parse("""{"queue":[{"id":1,"name":"file","uploading":false,"expiry":900}]}""");
            List<TrayTransfer> items = [];
            TrayTransferStatus.MergeQueue(items, queue.RootElement);
            Check(items.Count == 1 && items[0].Phase == TransferPhase.Waiting && items[0].QueueId == 1, "Actual queued upload is distinct from active transfer");
            Check(TrayTransferStatus.IsWaiting(queue.RootElement, 1, "file", true) && !TrayTransferStatus.IsWaiting(queue.RootElement, 2, "file"), "Queue controls verify the upload ID and name");

            var estimate = new UploadEstimate();
            TrayTransfer Upload(string file, long size, long bytes) => new(file, TransferDirection.Upload, null) { FullPath = file, Size = size, Bytes = bytes };
            UploadTotal? total = null;
            for (int second = 0; second <= 20; second += 2)
                total = estimate.Observe([Upload("a", 1000, second * 10)], true, now.AddSeconds(second));
            Check(total is { Files: 1, Bytes: 800, Left: { } left } && Math.Abs(left.TotalSeconds - 80) < 0.1, "Upload time left follows the measured rate");
            Check(estimate.Observe([Upload("a", 1000, 200)], true, now.AddSeconds(60)) is { Left: null, Calculating: false }, "Stalled uploads show no time");
            Check(estimate.Observe([], false, now) is null && estimate.Observe([Upload("a", 1000, 0)], true, now) is { Calculating: true }, "Lost telemetry restarts the estimate");

            var legacy = new AppSettings { Mappings = [new DriveMapping { RemoteName = "OneDrive", CacheMode = VfsCacheMode.Minimal, CacheMaxSizeGiB = 25 }] };
            var global = SettingsStore.Clone(legacy);
            Check(global.Mappings[0] is { CacheMode: VfsCacheMode.Full, CacheMaxSizeGiB: 25 } && global.CacheMaxSizeGiB == 25, "Older drives get upload and download cache and keep their limit");
            var uploadOnly = new AppSettings { DownloadCache = false, CacheMaxSizeGiB = -1, Mappings = [new DriveMapping { RemoteName = "OneDrive" }] };
            var limits = SettingsStore.Clone(uploadOnly);
            limits.Mappings[0].CacheDirectory = dir;
            var uploadArgs = MountArguments.Build(limits.Mappings[0], "config", "log");
            Check(uploadArgs[uploadArgs.IndexOf("--vfs-cache-mode") + 1] == "writes" && uploadArgs[uploadArgs.IndexOf("--vfs-cache-max-size") + 1] == "off"
                && uploadArgs[uploadArgs.IndexOf("--vfs-cache-max-age") + 1] == "1m", "Without download cache only uploads are buffered, unlimited size is passed through");
            var added = new DriveMapping();
            new AppSettings().ApplyCachePolicy(added);
            Check(added is { CacheMode: VfsCacheMode.Full, CacheMaxSizeGiB: 10, CacheMaxAgeHours: 24 }, "New drives use upload and download cache");
        }
        finally { Directory.Delete(dir, recursive: true); }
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
        Check(!args.Any(x => x.StartsWith("--rc", StringComparison.Ordinal)), "Default argument builder does not enable RC without an owned endpoint");
        Check(!args.Contains("--cache-dir") && args[args.IndexOf("--vfs-cache-mode") + 1] == "off", "Disabled cache does not silently opt in");
        mapping.CacheMode = VfsCacheMode.Writes; mapping.CacheDirectory = Path.Combine(Path.GetTempPath(), "rcloneWinLE-cache-tests");
        var cached = MountArguments.Build(mapping, Path.GetFullPath("rclone.conf"), Path.GetFullPath("log.txt"));
        Check(cached[cached.IndexOf("--cache-dir") + 1].EndsWith(mapping.Id.ToString("N")), "Per-mapping VFS cache identity is stable and isolated");
        Check(!args.Contains("--buffer-size") && !cached.Contains("--buffer-size"), "Non-full cache retains native buffering defaults");
        var fullMapping = mapping.Copy(); fullMapping.CacheMode = VfsCacheMode.Full;
        var full = MountArguments.Build(fullMapping, "config", "log");
        Check(full.Contains("--buffer-size") && full[full.IndexOf("--buffer-size") + 1] == "0", "Full cache avoids asynchronous memory read buffering");
        Check(full[full.IndexOf("--vfs-cache-mode") + 1] == "full" && full[full.IndexOf("--cache-dir") + 1] == cached[cached.IndexOf("--cache-dir") + 1] && full[full.IndexOf("--vfs-write-back") + 1] == "5s", "Read-buffer mitigation preserves full disk cache, identity and writeback");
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

    private static void CheckBackupSchedule()
    {
        string dir = Path.Combine(Path.GetTempPath(), "rcloneWinLE-checks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var start = new DateTime(2026, 1, 1, 12, 0, 0);
            for (int i = 0; i < 5; i++) File.WriteAllText(Path.Combine(dir, BackupSchedule.FileName(start.AddDays(i))), "x");
            string foreign = Path.Combine(dir, "rcloneWinLE-backup-mine.zip");
            File.WriteAllText(foreign, "x");
            BackupSchedule.Prune(dir);
            var left = BackupSchedule.List(dir);
            Check(left.Count == BackupSchedule.Keep && left[0].Time == start.AddDays(4) && left[^1].Time == start.AddDays(2),
                "Backup retention keeps the newest three");
            Check(File.Exists(foreign), "Backup retention never deletes differently named files");
            Check(!BackupSchedule.IsReminderDue(0, 20) && !BackupSchedule.IsReminderDue(19, 20) && BackupSchedule.IsReminderDue(20, 20) &&
                !BackupSchedule.IsReminderDue(21, 20) && BackupSchedule.IsReminderDue(40, 20) && !BackupSchedule.IsReminderDue(20, 0),
                "Backup reminder is due on every n-th start only");

            byte[] preset;
            using (var stream = typeof(PortableThemes.Core.ThemeCatalog).Assembly.GetManifestResourceStream("PortableThemes.Core.Presets.Campfire.json")!)
            using (var memory = new MemoryStream()) { stream.CopyTo(memory); preset = memory.ToArray(); }
            string archive = Path.Combine(dir, "themes.zip");
            using (var data = new PortableSettings(new AppSettings(), [1, 2, 3], [4, 5, 6])
                { OtherThemes = new Dictionary<string, byte[]> { ["MyFire"] = preset } })
                SettingsArchive.Write(archive, data, "test-password-123");
            using var restored = SettingsArchive.Read(archive, "test-password-123");
            Check(restored.OtherThemes.Count == 1 && restored.OtherThemes["MyFire"].SequenceEqual(preset),
                "Further imported themes survive a backup roundtrip");

            var mapping = new DriveMapping { RemoteName = "Work", RemotePath = "Docs" };
            var begin = DateTimeOffset.Parse("2026-01-01T10:00:00+00:00", System.Globalization.CultureInfo.InvariantCulture);
            using var history = System.Text.Json.JsonDocument.Parse("""
                {"transferred":[
                 {"name":"a.txt","size":5,"bytes":5,"error":"","dstFs":"Work{x}:Docs","completed_at":"2026-01-01T10:01:00Z"},
                 {"name":"b.txt","size":5,"bytes":5,"error":"","srcFs":"Work:Docs","completed_at":"2026-01-01T10:02:00Z"},
                 {"name":"failed.txt","size":5,"bytes":5,"error":"boom","srcFs":"Work:Docs","completed_at":"2026-01-01T10:03:00Z"},
                 {"name":"listed.txt","checked":true,"srcFs":"Work:Docs","completed_at":"2026-01-01T10:03:00Z"}]}
                """);
            var done = TrayTransferStatus.ParseCompleted(history.RootElement, mapping, begin, begin.AddHours(1));
            Check(done.Count == 2 && done[0] is { Direction: TransferDirection.Upload, Account: "Work", Path: "Docs/a.txt" } &&
                done[1].Direction == TransferDirection.Download, "Transfer log keeps successful transfers with account and cloud path");

            string log = Path.Combine(dir, "logs", TransferLog.FileName);
            TransferLog.Add(log, done);
            TransferLog.Add(log, [done[0] with { Time = done[0].Time.AddMinutes(1) }]);
            File.AppendAllText(log, "not json\n");
            Check(TransferLog.Read(log).SequenceEqual(done), "Transfer log folds repeats and skips damaged lines");

            string movedLine = "{\"time\":\"2026-01-01T10:05:00.123456789Z\",\"level\":\"info\",\"msg\":\"Moved (server-side) to: tiles/new/1.blp\",\"object\":\"tiles/1.blp\"}";
            var movedFiles = TrayTransferStatus.ParseMoves([movedLine, "{\"time\":\"2026-01-01T10:05:00Z\",\"msg\":\"Copied (new)\",\"object\":\"a\"}", "Moved (server-side) to: broken"],
                mapping, begin, begin.AddHours(1));
            Check(movedFiles.Count == 1 && movedFiles[0] is { Direction: TransferDirection.Move, Account: "Work", Path: "Docs/tiles/1.blp", Target: "Docs/tiles/new/1.blp" },
                "Server-side moves are read with old and new cloud path");
            string moveLog = Path.Combine(dir, "logs", "moves.jsonl");
            TransferLog.Add(moveLog, [movedFiles[0], movedFiles[0] with { Target = "Docs/other.blp" }]);
            Check(TransferLog.Read(moveLog).Count == 2 && TransferLog.Read(moveLog).Contains(movedFiles[0]), "Transfer log keeps moves with their target");

            using (var data = new PortableSettings(new AppSettings(), [1, 2, 3], [4, 5, 6]) { TransferLog = File.ReadAllBytes(log) })
                SettingsArchive.Write(archive, data, "test-password-123");
            using var withLog = SettingsArchive.Read(archive, "test-password-123");
            Check(TransferLog.Parse(withLog.TransferLog!).SequenceEqual(done), "Transfer log survives a backup roundtrip");
        }
        finally { Directory.Delete(dir, recursive: true); }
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
