using System.Text.Json;
using System.Text.RegularExpressions;

namespace RcloneWinLE.Core;

public enum TransferDirection { Unknown, Upload, Download, Move }
public enum TransferPhase { Active, Waiting, Failed, Cancelled, InactiveRead }
public sealed record TrayTransfer(string File, TransferDirection Direction, int? Percent)
{
    public string FullPath { get; init; } = "";
    public Guid MappingId { get; init; }
    public DateTimeOffset Session { get; init; }
    public string Drive { get; init; } = "";
    public string Provider { get; init; } = "";
    public TransferPhase Phase { get; init; }
    public long? QueueId { get; init; }
    public int? EligibilitySeconds { get; init; }
    public bool CanLimit { get; init; }
    public long? Bytes { get; init; }
    public long? Size { get; init; }
    public int? NoProgressSeconds { get; init; }
    /// <summary>Listed in the upload queue, so the name is a path on the drive.</summary>
    public bool Queued { get; init; }
    public bool Stalled => Phase == TransferPhase.Active && NoProgressSeconds >= 60;
}
public sealed record TrayTransferSnapshot(DateTimeOffset Time, IReadOnlyList<TrayTransfer> Transfers)
{
    public bool RcAvailable { get; init; }
    public bool CacheRead { get; init; }
    public bool CacheWrite { get; init; }
    public bool CacheTelemetryAvailable { get; init; }
    public bool? CachePathVerified { get; init; }
    public string? CachePath { get; init; }
    public bool Error { get; init; }
    public TransferDiagnostic? Diagnostic { get; init; }
    public IReadOnlyList<TransferLogEntry> Completed { get; init; } = [];
    public int RecentMoves { get; init; }
}

// ANCHOR TRAY_TRANSFER_TELEMETRY: bounded logs plus the owned RC endpoint.
// A successful cached-handle read/write trace proves recent VFS cache I/O, not
// continuous activity or upload completion. Never infer direction from a file name.
public static class TrayTransferStatus
{
    public static TrayTransferSnapshot? Read(string path, DateTimeOffset started, DateTimeOffset now)
    {
        string[]? lines = ReadLines(path);
        if (lines is null) return null;
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            var snapshot = Parse(lines[i], started, now);
            if (snapshot is not null) return snapshot;
        }
        return null;
    }

    private static string[]? ReadLines(string path, int limit = 128 * 1024)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long offset = Math.Max(0, stream.Length - limit);
            stream.Position = offset;
            using var reader = new StreamReader(stream);
            if (offset > 0) reader.ReadLine();
            // Bound reading even if the engine appends while we read.
            char[] buffer = new char[limit];
            int count = reader.ReadBlock(buffer, 0, buffer.Length);
            string[] lines = new string(buffer, 0, count).Split('\n');
            return lines[..^1]; // A partial trailing record is never used.
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    // Bounded scan of current log and the two native rotated files. Only this
    // session's recent records are classified; no raw lines leave the process.
    private static NativeLogDiagnostic ReadNativeDiagnostic(string path, DateTimeOffset start, DateTimeOffset now)
    {
        List<string> files = [path];
        bool incomplete = false;
        try
        {
            string directory = Path.GetDirectoryName(path) ?? ".";
            string stem = Path.GetFileNameWithoutExtension(path);
            files.AddRange(Directory.EnumerateFiles(directory, stem + "-*.log")
                .Where(f => Regex.IsMatch(Path.GetFileName(f), "^" + Regex.Escape(stem) + @"-\d{4}-\d{2}-\d{2}T[0-9.\-]+\.log$"))
                .OrderByDescending(f => f, StringComparer.Ordinal).Take(2));
        }
        catch (IOException) { incomplete = true; }
        catch (UnauthorizedAccessException) { incomplete = true; }
        List<string> lines = [];
        int read = 0;
        foreach (string file in files)
        {
            if (ReadLines(file, 2 * 1024 * 1024) is { } entries) { lines.AddRange(entries); read++; }
            else incomplete = true;
        }
        return NativeLogDiagnostic.Analyze(lines, start, now) with { FilesRead = read, ReadIncomplete = incomplete };
    }

    public static TrayTransferSnapshot? Parse(string line, DateTimeOffset started, DateTimeOffset now)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("stats", out var stats) || stats.ValueKind != JsonValueKind.Object ||
                !TryStamp(Text(root, "time"), started, now, 8, out var stamp)) return null;
            return new(stamp, ParseTransfers(stats, keepPath: false));
        }
        catch (JsonException) { return null; }
    }

    public static (bool Read, bool Write) ParseCacheActivity(IEnumerable<string> lines, DateTimeOffset started, DateTimeOffset now)
    {
        bool read = false, write = false;
        foreach (var line in lines.Reverse())
        {
            if (!line.Contains(">_readAt:", StringComparison.Ordinal) && !line.Contains(">_writeAt:", StringComparison.Ordinal)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !TryStamp(Text(root, "time"), started, now, 3, out _)) continue;
                // rclone v1.76.0 vfs/read_write.go RWFileHandle._readAt/_writeAt,
                // emitted by fs/log.Trace only on completion. Non-cached handles use other names.
                var match = Regex.Match(Text(root, "msg"), @"^>_(read|write)At: n=([1-9][0-9]*), err=");
                if (!match.Success) continue;
                if (match.Groups[1].Value == "read") read = true; else write = true;
                if (read && write) break;
            }
            catch (JsonException) { }
        }
        return (read, write);
    }

    public static async Task<TrayTransferSnapshot?> ReadLiveAsync(MountRcSession rc, int pid, DriveMapping mapping,
        string logDirectory, DateTimeOffset start, bool mountConnected, CancellationToken ct)
    {
        var pollClock = System.Diagnostics.Stopwatch.StartNew();
        int rcTimeouts = 0, rcTransportFailures = 0, rcResponseFailures = 0;
        async Task<JsonElement?> TryCall(string method)
        {
            try { return await rc.CallAsync(pid, method, ct: ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { Interlocked.Increment(ref rcTimeouts); return null; }
            catch (HttpRequestException) { Interlocked.Increment(ref rcTransportFailures); return null; }
            catch (Exception ex) when (ex is IOException or JsonException)
            { Interlocked.Increment(ref rcResponseFailures); return null; }
        }
        bool cached = mapping.CacheMode != VfsCacheMode.Off;
        bool tracing = false;
        if (cached && mountConnected)
        {
            try { tracing = await rc.EnableCacheTracingAsync(pid, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { rcTimeouts++; }
            catch (HttpRequestException) { rcTransportFailures++; }
            catch (Exception ex) when (ex is IOException or JsonException) { rcResponseFailures++; }
        }
        var statsTask = TryCall("core/stats");
        var vfsTask = cached ? TryCall("vfs/stats") : Task.FromResult<JsonElement?>(null);
        var queueTask = cached ? TryCall("vfs/queue") : Task.FromResult<JsonElement?>(null);
        await Task.WhenAll(statsTask, vfsTask, queueTask).ConfigureAwait(false);
        var stats = await statsTask.ConfigureAwait(false);
        var vfs = await vfsTask.ConfigureAwait(false);
        var queue = await queueTask.ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        List<TransferLogEntry> completed = [];
        // Ask for the history only when rclone finished something, and at most every 10 s.
        long done = stats is { } counted ? Number(counted, "transfers") : -1;
        if (done > 0 && done != rc.CompletedCount && now >= rc.NextCompletedAttempt)
        {
            rc.NextCompletedAttempt = now.AddSeconds(10);
            if (await TryCall("core/transferred").ConfigureAwait(false) is { } finished)
            {
                completed = ParseCompleted(finished, mapping, rc.LastCompleted ?? start, DateTimeOffset.UtcNow);
                if (completed.Count > 0) rc.LastCompleted = completed.Max(e => e.Time);
                rc.CompletedCount = done;
            }
        }
        string path = Path.Combine(logDirectory, mapping.Id.ToString("N") + ".log");
        DateTimeOffset movedUntil = rc.LastMoved ?? start;
        var moves = ParseMoves(ReadMoveLines(path, movedUntil, now), mapping, start, now);
        var moved = moves.Where(m => m.Time > movedUntil).ToList();
        if (moved.Count > 0) rc.LastMoved = moved.Max(m => m.Time);
        completed.AddRange(moved);
        var lines = ReadLines(path);
        (bool Read, bool Write) activity = cached && lines is not null ? ParseCacheActivity(lines, start, now) : default;
        bool rcAvailable = stats is { } && (!cached || vfs is { } && queue is { });
        List<TrayTransfer> items = stats is { } actual ? ParseTransfers(actual, keepPath: true) : [];
        if (stats is null && lines is not null)
            for (int i = lines.Length - 1; i >= 0; i--)
                if (Parse(lines[i], start, now) is { } fallback) { items.AddRange(fallback.Transfers); break; }
        if (queue is { } q) MergeQueue(items, q);
        long? totalBytes = stats is { } totals ? OptionalNumber(totals, "bytes") : null;
        rc.Progress.Observe(items, stats is not null, totalBytes, now);
        ClassifyInactiveReads(items);
        bool error = false;
        long? cacheBytes = null, cacheErrors = null, retries = null;
        bool? cacheFull = null;
        if (queue is { } queueStats && queueStats.TryGetProperty("queue", out var entries) && entries.ValueKind == JsonValueKind.Array)
        {
            var tries = entries.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => OptionalNumber(e, "tries")).ToArray();
            if (tries.All(t => t.HasValue)) retries = tries.Sum(t => Math.Max(0, t.GetValueOrDefault() - 1));
        }
        string? actualCache = null;
        bool? verified = null;
        if (cached && vfs is { } vs && vs.TryGetProperty("diskCache", out var disk) && disk.ValueKind == JsonValueKind.Object)
        {
            cacheBytes = OptionalNumber(disk, "bytesUsed");
            cacheErrors = OptionalNumber(disk, "erroredFiles");
            cacheFull = Flag(disk, "outOfSpace");
            actualCache = Text(disk, "path");
            string meta = Text(disk, "pathMeta");
            verified = VerifyCachePath(actualCache, meta, mapping.EffectiveCacheDirectory);
            error = verified == false || Number(disk, "erroredFiles") > 0 || Flag(disk, "outOfSpace");
        }
        if (stats is { } current && Number(current, "errors") > 0)
        {
            error |= Flag(current, "fatalError");
            // The documented completed-transfer endpoint is bounded to the last 100 items.
            // Only refresh history when the cumulative error count changes; avoid massive DEBUG replies every poll.
            if (rc.HistoryErrors != Number(current, "errors") && now >= rc.NextHistoryAttempt)
            {
                rc.NextHistoryAttempt = now.AddSeconds(60);
                if (await TryCall("core/transferred").ConfigureAwait(false) is { } history)
                { rc.HistoryErrors = Number(current, "errors"); rc.History = history; }
            }
            if (rc.History is { } savedHistory) AddRecentFailures(items, savedHistory, start, now);
        }
        else if (stats is not null) { rc.HistoryErrors = 0; rc.History = null; }
        // A paused/open VFS read can retain a transfer entry without being an error.
        error |= items.Any(i => i.Phase == TransferPhase.Failed);
        if (rc.NativeLog is null || now >= rc.NextNativeLogScan)
        {
            rc.NativeLog = ReadNativeDiagnostic(path, start, now);
            rc.NextNativeLogScan = now.AddSeconds(10);
        }
        var native = rc.NativeLog;
        var codes = native.HttpStatusCodes;
        var downloads = items.Where(i => i.Direction == TransferDirection.Download &&
            i.Phase is TransferPhase.Active or TransferPhase.InactiveRead).ToArray();
        long? newErrors = rc.Progress.ObserveErrors(stats is { } e ? OptionalNumber(e, "errors") : null);

        return new(now, items.Select(i => i with
        {
            MappingId = mapping.Id, Session = start, Drive = mapping.MountPoint,
            CanLimit = stats is not null && i.Phase == TransferPhase.Active
        }).ToArray())
        {
            RcAvailable = rcAvailable, CacheRead = activity.Read, CacheWrite = activity.Write,
            CacheTelemetryAvailable = !cached || tracing && lines is not null,
            CachePath = actualCache, CachePathVerified = verified, Error = error, Completed = completed,
            RecentMoves = moves.Count(m => m.Time >= now.AddMinutes(-1)),
            Diagnostic = new TransferDiagnostic(stats is not null, rcAvailable,
                totalBytes,
                rc.Progress.BytesPerSecond, items.Count(i => i.Phase == TransferPhase.Active),
                items.Count(i => i.Stalled), items.Where(i => i.Stalled).Select(i => i.NoProgressSeconds!.Value).DefaultIfEmpty().Max(),
                stats is { } es ? OptionalNumber(es, "errors") : null, retries, cacheBytes, cacheErrors, cacheFull, codes)
            {
                VfsAvailable = cached ? vfs is not null : null,
                QueueAvailable = cached ? queue is not null : null,
                CacheTelemetryAvailable = !cached || tracing && lines is not null,
                CachePathVerified = verified,
                FatalError = stats is { } fatal ? Flag(fatal, "fatalError") : null,
                RetryError = stats is { } retry ? Flag(retry, "retryError") : null,
                NewErrors = newErrors,
                CacheRead = activity.Read, CacheWrite = activity.Write,
                WaitingUploads = items.Count(i => i.Phase == TransferPhase.Waiting),
                DownloadsWithoutProgress = items.Count(i => i.NoProgressSeconds >= 60 && i.Direction == TransferDirection.Download),
                InactiveReads = items.Count(i => i.Phase == TransferPhase.InactiveRead),
                DownloadEntries = downloads.Length,
                DownloadsMissingByteCounter = downloads.Count(i => i.Bytes is null),
                DownloadsWithUnknownProgress = downloads.Count(i => i.NoProgressSeconds is null),
                DownloadsWithMatchedCacheInvalidation = downloads.Count(i => HasNativeEvent(native, i, NativeTransferEvent.FingerprintInvalidation)),
                DownloadsWithMatchedDirtyConflict = downloads.Count(i => HasNativeEvent(native, i, NativeTransferEvent.DirtyConflict)),
                DownloadsWithMatchedCancellation = downloads.Count(i => HasNativeEvent(native, i, NativeTransferEvent.Cancelled)),
                DownloadsWithMatchedReadFailure = downloads.Count(i => HasNativeEvent(native, i, NativeTransferEvent.ReadFailure)),
                InactiveDownloadsWithCancellationSinceProgress = downloads.Count(i => i.Phase == TransferPhase.InactiveRead &&
                    i.NoProgressSeconds is int seconds && HasNativeEvent(native, i, NativeTransferEvent.Cancelled, now.AddSeconds(-seconds))),
                UploadsWithoutProgress = items.Count(i => i.Stalled && i.Direction == TransferDirection.Upload),
                ConfiguredCacheMode = (int)mapping.CacheMode,
                NativeLog = native,
                RcTimeouts = rcTimeouts, RcTransportFailures = rcTransportFailures,
                RcResponseFailures = rcResponseFailures,
                RcPollMilliseconds = (int)Math.Min(int.MaxValue, pollClock.ElapsedMilliseconds),
                LastRcErrorKinds = stats is { } last ? NativeLogDiagnostic.ClassifyMessage(Text(last, "lastError")) : ErrorKinds.None
            }
        };
    }

    // Exact per-mount object correlation is diagnostic evidence, not proof that
    // a particular read handle ended. Never infer identity from basename alone.
    internal static bool HasNativeEvent(NativeLogDiagnostic native, TrayTransfer item, NativeTransferEvent kind, DateTimeOffset? since = null) =>
        item.FullPath.Length != 0 && native.ObjectEvents.TryGetValue(item.FullPath, out var events) &&
        events.Any(e => (e.Kind & kind) != 0 && (!since.HasValue || e.Stamp >= since.Value));

    // Byte inactivity alone cannot establish whether a download is blocked,
    // independently of the configured cache mode. Retain the entry and elapsed
    // time as unconfirmed inactivity; native errors remain separately visible.
    internal static void ClassifyInactiveReads(List<TrayTransfer> items)
    {
        for (int i = 0; i < items.Count; i++)
            if (items[i].Direction == TransferDirection.Download && items[i].Stalled)
                items[i] = items[i] with { Phase = TransferPhase.InactiveRead };
    }

    public static List<TrayTransfer> ParseTransfers(JsonElement stats, bool keepPath)
    {
        List<TrayTransfer> transfers = [];
        if (stats.ValueKind == JsonValueKind.Object && stats.TryGetProperty("transferring", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                int? percent = item.TryGetProperty("percentage", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out double n) && double.IsFinite(n) ? (int)Math.Clamp(n, 0, 100) : null;
                string name = Text(item, "name");
                transfers.Add(new(FileName(name), Direction(item), percent) { FullPath = keepPath ? name : "",
                    Bytes = keepPath ? OptionalNumber(item, "bytes") : null, Size = keepPath ? OptionalNumber(item, "size") : null });
            }
        return transfers;
    }

    public static void MergeQueue(List<TrayTransfer> items, JsonElement result)
    {
        if (!result.TryGetProperty("queue", out var queue) || queue.ValueKind != JsonValueKind.Array) return;
        foreach (var entry in queue.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("uploading", out var state) ||
                state.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) continue;
            string name = Text(entry, "name");
            long id = Number(entry, "id");
            if (name.Length == 0 || id < 0) continue;
            bool uploading = state.GetBoolean();
            if (uploading)
            {
                int index = items.FindIndex(i => i.FullPath == name && i.Direction == TransferDirection.Upload);
                if (index >= 0) { items[index] = items[index] with { Queued = true }; continue; }
                items.Add(new(FileName(name), TransferDirection.Upload, null) { FullPath = name, Size = OptionalNumber(entry, "size"), Queued = true });
            }
            else
            {
                int? seconds = entry.TryGetProperty("expiry", out var expiry) && expiry.ValueKind == JsonValueKind.Number &&
                    expiry.TryGetDouble(out double value) && double.IsFinite(value) ? (int)Math.Clamp(Math.Ceiling(value), 0, int.MaxValue) : null;
                items.Add(new(FileName(name), TransferDirection.Upload, null)
                {
                    FullPath = name, Phase = TransferPhase.Waiting, QueueId = id, EligibilitySeconds = seconds, Size = OptionalNumber(entry, "size"), Queued = true
                });
            }
        }
    }

    public static bool IsWaiting(JsonElement result, long id, string name, bool requireDeferred = false)
    {
        if (!result.TryGetProperty("queue", out var queue) || queue.ValueKind != JsonValueKind.Array) return false;
        foreach (var entry in queue.EnumerateArray())
            if (entry.ValueKind == JsonValueKind.Object && Number(entry, "id") == id && Text(entry, "name") == name &&
                entry.TryGetProperty("uploading", out var state) && state.ValueKind == JsonValueKind.False &&
                (!requireDeferred || entry.TryGetProperty("expiry", out var expiry) && expiry.ValueKind == JsonValueKind.Number && expiry.TryGetDouble(out double value) && value > 60)) return true;
        return false;
    }

    private static void AddRecentFailures(List<TrayTransfer> items, JsonElement history, DateTimeOffset start, DateTimeOffset now)
    {
        if (!history.TryGetProperty("transferred", out var transfers) || transfers.ValueKind != JsonValueKind.Array) return;
        foreach (var item in transfers.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Flag(item, "checked")) continue;
            string error = Text(item, "error");
            if (error.Length == 0 || !TryStamp(Text(item, "completed_at"), start, now, 20, out _)) continue;
            string name = Text(item, "name");
            if (items.Any(i => i.FullPath == name && i.Phase != TransferPhase.Waiting)) continue;
            bool cancelled = error.Equals("context canceled", StringComparison.OrdinalIgnoreCase) || error.EndsWith(": context canceled", StringComparison.OrdinalIgnoreCase);
            items.Add(new(FileName(name), Direction(item), null) { FullPath = name, Phase = cancelled ? TransferPhase.Cancelled : TransferPhase.Failed });
        }
    }

    // Successful, real transfers newer than "after". The cloud path comes from the mapping.
    public static List<TransferLogEntry> ParseCompleted(JsonElement history, DriveMapping mapping, DateTimeOffset after, DateTimeOffset now)
    {
        List<TransferLogEntry> entries = [];
        if (!history.TryGetProperty("transferred", out var transfers) || transfers.ValueKind != JsonValueKind.Array) return entries;
        foreach (var item in transfers.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Flag(item, "checked") || Text(item, "error").Length != 0) continue;
            if (Number(item, "bytes") == 0 && Number(item, "size") > 0) continue;
            var direction = Direction(item);
            string name = Text(item, "name");
            if (direction == TransferDirection.Unknown || name.Length == 0 ||
                !TryStamp(Text(item, "completed_at"), after, now, int.MaxValue, out var stamp) || stamp <= after) continue;
            entries.Add(new(stamp, direction, mapping.RemoteName, CloudPath(mapping, name)));
        }
        return entries;
    }

    private static string CloudPath(DriveMapping mapping, string name)
    {
        string root = mapping.RemotePath.Trim('/');
        string path = root.Length == 0 ? name : root + "/" + name;
        return path.Length > TransferLog.MaxPathLength ? "…" + path[^(TransferLog.MaxPathLength - 1)..] : path;
    }

    // ANCHOR TRANSFER_MOVES: server-side moves move no data and never count as transfers,
    // so only rclone's own log line (v1.76.0 fs/operations move) reports them.
    // A folder moved as a whole in one step writes no such line.
    private const string MovedPrefix = "Moved (server-side) to: ";

    public static List<TransferLogEntry> ParseMoves(IEnumerable<string> lines, DriveMapping mapping, DateTimeOffset started, DateTimeOffset now)
    {
        List<TransferLogEntry> entries = [];
        foreach (string line in lines)
        {
            if (!line.Contains(MovedPrefix, StringComparison.Ordinal)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !TryStamp(Text(root, "time"), started, now, int.MaxValue, out var stamp)) continue;
                string message = Text(root, "msg"), source = Text(root, "object");
                if (source.Length == 0 || !message.StartsWith(MovedPrefix, StringComparison.Ordinal)) continue;
                string target = message[MovedPrefix.Length..].Trim();
                if (target.Length == 0) continue;
                entries.Add(new(stamp, TransferDirection.Move, mapping.RemoteName, CloudPath(mapping, source)) { Target = CloudPath(mapping, target) });
            }
            catch (JsonException) { }
        }
        return entries;
    }

    // Current log, plus the last rotated one when the current file does not reach back far enough.
    private static IEnumerable<string> ReadMoveLines(string path, DateTimeOffset seen, DateTimeOffset now)
    {
        const int limit = 2 * 1024 * 1024;
        string[] lines = ReadLines(path, limit) ?? [];
        DateTimeOffset needed = seen < now.AddMinutes(-1) ? seen : now.AddMinutes(-1);
        if (lines.Length > 0 && LineTime(lines[0]) is { } first && first <= needed) return lines;
        string? rotated = null;
        try
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            rotated = Directory.EnumerateFiles(Path.GetDirectoryName(path) ?? ".", stem + "-*.log")
                .OrderByDescending(f => f, StringComparer.Ordinal).FirstOrDefault();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return rotated is null ? lines : (ReadLines(rotated, limit) ?? []).Concat(lines);
    }

    private static DateTimeOffset? LineTime(string line)
    {
        var match = Regex.Match(line, "\"time\":\"([^\"]+)\"");
        return match.Success && DateTimeOffset.TryParse(Regex.Replace(match.Groups[1].Value, @"(\.\d{7})\d+", "$1"),
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var time) ? time : null;
    }

    public static bool VerifyCachePath(string data, string metadata, string expectedRoot)
    {
        try
        {
            return Within(data, Path.Combine(expectedRoot, "vfs")) && Within(metadata, Path.Combine(expectedRoot, "vfsMeta"));
            static bool Within(string path, string expected)
            {
                if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
                return Path.IsPathFullyQualified(path) && (CentralCacheMigration.SamePath(path, expected) || CentralCacheMigration.IsInside(path, expected));
            }
        }
        catch (ArgumentException) { return false; }
        catch (IOException) { return false; }
    }

    private static bool TryStamp(string time, DateTimeOffset started, DateTimeOffset now, int seconds, out DateTimeOffset stamp) =>
        DateTimeOffset.TryParse(Regex.Replace(time, @"(\.\d{7})\d+", "$1"), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out stamp) && stamp >= started && stamp <= now.AddSeconds(1) && now - stamp <= TimeSpan.FromSeconds(seconds);
    private static string FileName(string name) => name.Replace('\\', '/').Split('/').Last();
    private static TransferDirection Direction(JsonElement item)
    {
        string src = Text(item, "srcFs"), dst = Text(item, "dstFs");
        return (src.Length == 0 || IsLocal(src)) && IsRemote(dst) ? TransferDirection.Upload : IsRemote(src) && (dst.Length == 0 || IsLocal(dst)) ? TransferDirection.Download : TransferDirection.Unknown;
    }
    private static string Text(JsonElement item, string key) => item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static long Number(JsonElement item, string key) => item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : -1;
    private static long? OptionalNumber(JsonElement item, string key)
    {
        long n = Number(item, key);
        return n >= 0 ? n : null;
    }
    private static bool Flag(JsonElement item, string key) => item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
    private static bool IsLocal(string value) => (value.StartsWith(":local:", StringComparison.OrdinalIgnoreCase) || value.StartsWith(":local{", StringComparison.OrdinalIgnoreCase)) || value.StartsWith('/') || value.StartsWith('\\') || (value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '/' or '\\');
    private static bool IsRemote(string value) => !IsLocal(value) && value.IndexOf(':') > 0;
}
