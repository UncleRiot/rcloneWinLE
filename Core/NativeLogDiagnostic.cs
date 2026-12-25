using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RcloneWinLE.Core;

// Only fixed numeric flags and counts cross the diagnostic export boundary.
[Flags]
public enum ErrorKinds
{
    None = 0, Timeout = 1, Connection = 2, Throttling = 4, Authorization = 8,
    SharingViolation = 16, AccessDenied = 32, DiskSpace = 64, VfsRead = 128,
    VfsWrite = 256, Retry = 512, Cancelled = 1024, Server = 2048,
    Other = 4096
}

[Flags]
internal enum NativeTransferEvent
{
    None = 0, FingerprintInvalidation = 1, DirtyConflict = 2, Cancelled = 4, ReadFailure = 8
}

public sealed record NativeLogDiagnostic(int Records, int Errors, int Warnings, int RecentErrors,
    int Timeout, int Connection, int Throttling, int Authorization, int SharingViolation,
    int AccessDenied, int DiskSpace, int VfsRead, int VfsWrite, int Retry, int Cancelled,
    int Server, int Other, int[] HttpStatusCodes)
{
    // Local-only correlation; never expose object names through the diagnostic DTO.
    [System.Text.Json.Serialization.JsonIgnore]
    internal Dictionary<string, List<(DateTimeOffset Stamp, NativeTransferEvent Kind)>> ObjectEvents { get; init; } = new(StringComparer.Ordinal);
    public int UnattributedTransferEvents { get; init; }
    public int DownloaderCancelled { get; init; }
    public int DownloaderOpenFailures { get; init; }
    public int DownloaderWaiterFailures { get; init; }
    public int DownloaderErrorCountReports { get; init; }
    public int DownloaderRecoveries { get; init; }
    public int FingerprintChecks { get; init; }
    public int FingerprintInvalidations { get; init; }
    public int FingerprintDirtyConflicts { get; init; }
    public int CacheMetadataErrors { get; init; }
    public int FilesRead { get; init; }
    public bool ReadIncomplete { get; init; }
    public int? OldestRecordAgeSeconds { get; init; }
    public int? NewestRecordAgeSeconds { get; init; }
    // ANCHOR ACCOUNT_SIGN_IN_STATE: only texts that mean the stored sign-in itself is dead.
    // Deliberately narrower than ErrorKinds.Authorization, where 403 can be a plain permission issue.
    public static bool IsSignInExpired(string? errorText) => errorText is not null && new[]
        { "invalid_grant", "empty token found", "no refresh token", "config reconnect", "InvalidAuthenticationToken" }
        .Any(x => errorText.Contains(x, StringComparison.OrdinalIgnoreCase));

    internal static ErrorKinds ClassifyMessage(string msg)
    {
        if (string.IsNullOrEmpty(msg)) return ErrorKinds.None;
        ErrorKinds k = ErrorKinds.None;
        bool Has(string value) => msg.Contains(value, StringComparison.OrdinalIgnoreCase);
        if (Has("timeout") || Has("timed out") || Has("deadline exceeded")) k |= ErrorKinds.Timeout;
        if (Has("connection reset") || Has("connection refused") || Has("broken pipe") || Has("unexpected EOF") || Has("no such host") || Has("network is unreachable")) k |= ErrorKinds.Connection;
        if (Has("too many requests") || Has("throttl") || Has("rate limit")) k |= ErrorKinds.Throttling;
        if (Has("invalid_grant") || Has("unauthorized") || Has("authentication failed") || Has("invalid access token")) k |= ErrorKinds.Authorization;
        if (Has("sharing violation") || Has("being used by another process") || Has("lock violation")) k |= ErrorKinds.SharingViolation;
        if (Has("permission denied") || Has("access is denied") || Has("access denied")) k |= ErrorKinds.AccessDenied;
        if (Has("no space left") || Has("disk full") || Has("not enough space")) k |= ErrorKinds.DiskSpace;
        if (Has("failed to read") || Has("read failed") || Has("read error") || Has("failed to download") || Has("download failed")) k |= ErrorKinds.VfsRead;
        if (Has("failed to write") || Has("write failed") || Has("write error") || Has("failed to upload") || Has("upload failed")) k |= ErrorKinds.VfsWrite;
        if (Has("retry") || Has("pacer:")) k |= ErrorKinds.Retry;
        if (Has("context canceled") || Has("context cancelled")) k |= ErrorKinds.Cancelled;
        foreach (int code in Codes(msg)) k |= code switch
        { 429 => ErrorKinds.Throttling, 401 or 403 => ErrorKinds.Authorization, >= 500 => ErrorKinds.Server, _ => ErrorKinds.None };
        return k == ErrorKinds.None ? ErrorKinds.Other : k;
    }

    private static IEnumerable<int> Codes(string msg)
    {
        foreach (Match m in Regex.Matches(msg, @"\b(?:HTTP(?:/\d(?:\.\d)?)?\s*(?:status\s*)?|status(?:\s+code)?\s*[:=]?\s*|got\s+)(401|403|408|429|500|502|503|504)\b", RegexOptions.IgnoreCase))
            yield return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    internal static NativeLogDiagnostic Analyze(IEnumerable<string>? lines, DateTimeOffset start, DateTimeOffset now)
    {
        int records = 0, errors = 0, warnings = 0, recent = 0;
        int downloaderCancelled = 0, downloaderOpen = 0, downloaderWaiter = 0, downloaderErrors = 0, downloaderRecoveries = 0;
        int fingerprintChecks = 0, invalidations = 0, dirtyConflicts = 0, metadataErrors = 0;
        int? oldest = null, newest = null;
        int[] counts = new int[13];
        HashSet<int> codes = [];
        Dictionary<string, List<(DateTimeOffset Stamp, NativeTransferEvent Kind)>> objectEvents = new(StringComparer.Ordinal);
        int unattributed = 0;
        foreach (string line in lines ?? [])
        {
            // Large DEBUG RC replies are never diagnostic inputs.
            if (line.Length > 65536) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                string Text(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                if (!DateTimeOffset.TryParse(Regex.Replace(Text("time"), @"(\.\d{7})\d+", "$1"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp) || stamp < start || stamp < now.AddMinutes(-5) || stamp > now.AddSeconds(1)) continue;
                string msg = Text("msg");
                int age = Math.Max(0, (int)(now - stamp).TotalSeconds);
                oldest = Math.Max(oldest ?? 0, age); newest = Math.Min(newest ?? age, age);
                records++;
                if (msg.StartsWith("rc:", StringComparison.OrdinalIgnoreCase)) continue;
                // Match native VFS downloader messages, including INFO error-counter reports.
                bool Has(string value) => msg.Contains(value, StringComparison.OrdinalIgnoreCase);
                // Native v1.76.0 vfscache/item.go: classify only fixed message prefixes.
                // Fingerprints themselves and object names never leave this method.
                if (msg.StartsWith("vfs cache: checking remote fingerprint ", StringComparison.Ordinal)) fingerprintChecks++;
                bool invalidated = msg.StartsWith("vfs cache: removing cached entry as stale (remote fingerprint ", StringComparison.Ordinal);
                if (invalidated) invalidations++;
                bool conflict = msg.StartsWith("vfs cache: remote object has changed but local object modified - keeping it (remote fingerprint ", StringComparison.Ordinal);
                if (conflict) dirtyConflicts++;
                if (Has("vfs cache item: corrupt metadata") || Has("vfs cache item: failed to read metadata") || Has("vfs cache item: failed to write metadata") || Has("vfs cache item: failed to encode metadata")) metadataErrors++;
                if (Has("vfs cache: failed to download:") && (Has("context canceled") || Has("context cancelled"))) downloaderCancelled++;
                if (Has("failed to open downloader:")) downloaderOpen++;
                if (Has("vfs cache: failed to kick waiters:")) downloaderWaiter++;
                if (Has("vfs cache: downloader: error count now")) downloaderErrors++;
                if (Has("vfs cache: downloader: resetting error count to 0")) downloaderRecoveries++;
                string level = Text("level").ToLowerInvariant();
                bool error = level is "error" or "critical" or "alert" or "emergency";
                bool warning = level is "warning" or "warn";
                if (error) { errors++; if (age <= 60) recent++; }
                if (warning) warnings++;
                NativeTransferEvent eventKind = NativeTransferEvent.None;
                if (invalidated) eventKind |= NativeTransferEvent.FingerprintInvalidation;
                if (conflict) eventKind |= NativeTransferEvent.DirtyConflict;
                if (error || warning)
                {
                    var classification = ClassifyMessage(msg);
                    if (classification.HasFlag(ErrorKinds.Cancelled)) eventKind |= NativeTransferEvent.Cancelled;
                    if (classification.HasFlag(ErrorKinds.VfsRead)) eventKind |= NativeTransferEvent.ReadFailure;
                }
                if (eventKind != NativeTransferEvent.None)
                {
                    // Match only the structured object field; no basename or message-text guesses.
                    string objectName = Text("object");
                    if (objectName.Length == 0) unattributed++;
                    else
                    {
                        if (!objectEvents.TryGetValue(objectName, out var events))
                            objectEvents[objectName] = events = [];
                        events.Add((stamp, eventKind));
                    }
                }
                // Retry/pacer messages can be DEBUG; other classifications require a warning/error.
                bool retry = msg.StartsWith("pacer:", StringComparison.OrdinalIgnoreCase) || msg.Contains("retrying", StringComparison.OrdinalIgnoreCase);
                if (!error && !warning && !retry)
                {
                    // Preserve explicit HTTP status observations even when severity is absent.
                    if (level.Length == 0) foreach (int code in Codes(msg)) codes.Add(code);
                    continue;
                }
                foreach (int code in Codes(msg)) codes.Add(code);
                var kinds = ClassifyMessage(msg);
                for (int bit = 0; bit < counts.Length; bit++) if (((int)kinds & (1 << bit)) != 0) counts[bit]++;
            }
            catch (JsonException) { }
        }
        return new(records, errors, warnings, recent, counts[0], counts[1], counts[2], counts[3], counts[4], counts[5], counts[6], counts[7], counts[8], counts[9], counts[10], counts[11], counts[12], codes.Order().ToArray())
        { ObjectEvents = objectEvents, UnattributedTransferEvents = unattributed, OldestRecordAgeSeconds = oldest, NewestRecordAgeSeconds = newest,
            DownloaderCancelled = downloaderCancelled, DownloaderOpenFailures = downloaderOpen,
            DownloaderWaiterFailures = downloaderWaiter, DownloaderErrorCountReports = downloaderErrors,
            DownloaderRecoveries = downloaderRecoveries, FingerprintChecks = fingerprintChecks,
            FingerprintInvalidations = invalidations, FingerprintDirtyConflicts = dirtyConflicts, CacheMetadataErrors = metadataErrors };
    }
}
