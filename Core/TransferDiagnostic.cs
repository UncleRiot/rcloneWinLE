using System.Text.Json;
using System.Text.RegularExpressions;

namespace RcloneWinLE.Core;

// ANCHOR TRANSFER_DIAGNOSTIC_PRIVACY: this export DTO accepts only numeric/boolean
// observations. Never serialize transfer snapshots, paths, raw messages or RC bodies.
public sealed record TransferDiagnostic(bool StatsAvailable, bool RcAvailable, long? TotalBytes,
    long? BytesPerSecond, int Active, int Stalled, int MaxNoProgressSeconds, long? Errors,
    long? QueueRetries, long? CacheBytes, long? CacheErrors, bool? CacheFull, int[] RecentHttpStatusCodes)
{
    public bool? VfsAvailable { get; init; }
    public bool? QueueAvailable { get; init; }
    public bool? CacheTelemetryAvailable { get; init; }
    public bool? CachePathVerified { get; init; }
    public bool? FatalError { get; init; }
    public bool? RetryError { get; init; }
    public long? NewErrors { get; init; }
    public bool? CacheRead { get; init; }
    public bool? CacheWrite { get; init; }
    public int WaitingUploads { get; init; }
    public int DownloadsWithoutProgress { get; init; }
    public int InactiveReads { get; init; }
    public int DownloadEntries { get; init; }
    public int DownloadsMissingByteCounter { get; init; }
    public int DownloadsWithUnknownProgress { get; init; }
    public int DownloadsWithMatchedCacheInvalidation { get; init; }
    public int DownloadsWithMatchedDirtyConflict { get; init; }
    public int DownloadsWithMatchedCancellation { get; init; }
    public int DownloadsWithMatchedReadFailure { get; init; }
    public int InactiveDownloadsWithCancellationSinceProgress { get; init; }
    public int? ConfiguredCacheMode { get; init; }
    public int UploadsWithoutProgress { get; init; }
    public NativeLogDiagnostic? NativeLog { get; init; }
    public int RcTimeouts { get; init; }
    public int RcTransportFailures { get; init; }
    public int RcResponseFailures { get; init; }
    public int RcPollMilliseconds { get; init; }
    public ErrorKinds LastRcErrorKinds { get; init; }

    internal static int[] Classify(string[]? lines, DateTimeOffset start, DateTimeOffset now)
    {
        return NativeLogDiagnostic.Analyze(lines, start, now).HttpStatusCodes;
    }
}

// Session-local byte progress. Unknown or duplicate identity is not evidence of a stall.
internal sealed class TransferProgress
{
    private Dictionary<(string, TransferDirection, long?), (long Bytes, DateTimeOffset Changed)> _previous = [];
    private DateTimeOffset? _sample;
    private long? _totalBytes;
    private long? _errors;
    public long? ObserveErrors(long? errors)
    {
        long? delta = errors is long count && _errors is long previous && count >= previous ? count - previous : null;
        _errors = errors;
        return delta;
    }
    public long? BytesPerSecond { get; private set; }
    public void Observe(List<TrayTransfer> items, bool live, long? totalBytes, DateTimeOffset now)
    {
        var next = new Dictionary<(string, TransferDirection, long?), (long Bytes, DateTimeOffset Changed)>();
        BytesPerSecond = null;
        if (!live || (_sample is { } last && (now <= last || now - last > TimeSpan.FromSeconds(15))))
        {
            _previous.Clear();
            _totalBytes = null;
        }
        var duplicates = items.Where(i => i.Phase == TransferPhase.Active && i.Bytes.HasValue)
            .GroupBy(i => (i.FullPath, i.Direction, i.Size)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        if (live)
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Phase != TransferPhase.Active || item.Bytes is not long bytes || item.FullPath.Length == 0) continue;
                var key = (item.FullPath, item.Direction, item.Size);
                if (duplicates.Contains(key)) continue;
                DateTimeOffset changed = now;
                if (_previous.TryGetValue(key, out var previous) && bytes >= previous.Bytes)
                {
                    if (bytes == previous.Bytes) changed = previous.Changed;
                }
                next[key] = (bytes, changed);
                items[i] = item with { NoProgressSeconds = (int)Math.Clamp((now - changed).TotalSeconds, 0, int.MaxValue) };
            }
        if (live && totalBytes is long total && _totalBytes is long previousTotal && total >= previousTotal &&
            _sample is { } prior && now > prior)
            BytesPerSecond = (long)Math.Clamp((total - previousTotal) / (now - prior).TotalSeconds, 0, long.MaxValue / 2d);
        _totalBytes = live ? totalBytes : null;
        _previous = next;
        _sample = live ? now : null;
    }
}
