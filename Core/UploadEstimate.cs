namespace RcloneWinLE.Core;

// Left is null while calculating, on stalls, failures or unknown sizes.
public sealed record UploadTotal(int Files, long? Bytes, TimeSpan? Left, bool Calculating);

// ANCHOR UPLOAD_ESTIMATE: total remaining time of all uploads rclone already knows.
// The rate is measured from the shrinking remainder over a sliding window, so
// finished small files count too and the value does not jump with every poll.
public sealed class UploadEstimate
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(60), Warmup = TimeSpan.FromSeconds(15), Stall = TimeSpan.FromSeconds(30);
    private readonly Queue<(DateTimeOffset Time, long Done)> _samples = new();
    private Dictionary<(Guid, string), long> _remaining = [];
    private long _done;
    private DateTimeOffset _lastProgress;

    public UploadTotal? Observe(IReadOnlyList<TrayTransfer> items, bool available, DateTimeOffset now)
    {
        var uploads = items.Where(i => i.Direction == TransferDirection.Upload).ToArray();
        // Deferred uploads (long expiry) are not part of the estimate.
        var pending = uploads.Where(i => i.Phase == TransferPhase.Active ||
            i.Phase == TransferPhase.Waiting && i.EligibilitySeconds is not > 60).ToArray();
        // A drive without data would look like finished files, so start over.
        if (!available || pending.Length == 0) { Reset(); return null; }

        Dictionary<(Guid, string), long> current = [];
        bool unknown = false;
        foreach (var item in pending)
            if (item.Size is long size) current[(item.MappingId, item.FullPath)] = Math.Max(0, size - (item.Bytes ?? 0));
            else unknown = true;

        var listed = uploads.Select(i => (i.MappingId, i.FullPath)).ToHashSet();
        long before = _done;
        foreach (var (key, previous) in _remaining)
            if (current.TryGetValue(key, out long left)) _done += Math.Max(0, previous - left);
            else if (!listed.Contains(key)) _done += previous;
        _remaining = current;

        if (_samples.Count > 0 || pending.Any(i => i.Phase == TransferPhase.Active))
        {
            if (_samples.Count == 0 || _done > before) _lastProgress = now;
            _samples.Enqueue((now, _done));
            while (_samples.Count > 1 && now - _samples.Peek().Time > Window) _samples.Dequeue();
        }

        long? bytes = unknown ? null : current.Values.Sum();
        if (bytes is null || uploads.Any(i => i.Phase == TransferPhase.Failed)) return new(pending.Length, bytes, null, false);
        if (_samples.Count == 0) return new(pending.Length, bytes, null, true);
        if (now - _lastProgress >= Stall) return new(pending.Length, bytes, null, false);
        var (first, start) = _samples.Peek();
        double span = (now - first).TotalSeconds;
        if (span < Warmup.TotalSeconds || _done <= start) return new(pending.Length, bytes, null, true);
        double seconds = bytes.Value / ((_done - start) / span);
        return new(pending.Length, bytes, TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.FromDays(30).TotalSeconds)), false);
    }

    private void Reset()
    {
        _samples.Clear();
        _remaining = [];
        _done = 0;
    }
}
