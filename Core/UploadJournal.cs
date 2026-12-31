using System.Text.Json;

namespace RcloneWinLE.Core;

public sealed record JournalEntry(Guid Mapping, string Source, string Path, long Size, DateTimeOffset Added, DateTimeOffset Session)
{
    public int Failures { get; init; }
    public bool Missing { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public DateTimeOffset NextCheck { get; init; }
}

// ANCHOR UPLOAD_JOURNAL: every upload rclone queued stays here until the remote itself shows the file
// with the right size. It survives a restart, so an interrupted upload is still checked afterwards.
// Holds paths and sizes only. Deleting the file forgets all open checks.
public sealed class UploadJournal
{
    public const string FileName = "upload-journal.json";
    private const int Attempts = 3;
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(30), Later = TimeSpan.FromMinutes(5), Keep = TimeSpan.FromDays(30);
    private readonly string _file;
    private readonly Dictionary<(Guid, string), JournalEntry> _entries = [];
    private bool _changed;

    public UploadJournal(string file)
    {
        _file = file;
        try
        {
            if (File.Exists(file))
                foreach (var entry in JsonSerializer.Deserialize<List<JournalEntry>>(File.ReadAllText(file)) ?? [])
                    if (DateTimeOffset.UtcNow - entry.Added < Keep) _entries[(entry.Mapping, entry.Path)] = entry;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public IEnumerable<JournalEntry> For(Guid mapping) => _entries.Values.Where(e => e.Mapping == mapping);

    public void Observe(Guid mapping, string source, DateTimeOffset session, IEnumerable<TrayTransfer> transfers)
    {
        foreach (var item in transfers.Where(t => t.Queued && t.Direction == TransferDirection.Upload && t.FullPath.Length > 0 && t.Size is not null))
        {
            var key = (mapping, item.FullPath);
            if (_entries.TryGetValue(key, out var known) && known.Size == item.Size && known.Source == source && !known.Missing && known.Session == session) continue;
            _entries[key] = new(mapping, source, item.FullPath, item.Size!.Value, DateTimeOffset.UtcNow, session);
            _changed = true;
        }
    }

    /// <summary>Entries to look up now: no longer in the upload list and not looked at recently.</summary>
    public IReadOnlyList<JournalEntry> Due(Guid mapping, string source, IEnumerable<TrayTransfer> open, DateTimeOffset now, int max)
    {
        // The drive was pointed somewhere else; the old entries cannot be checked any more.
        foreach (var stale in For(mapping).Where(e => e.Source != source).ToArray()) Remove(stale);
        var busy = open.Select(t => t.FullPath).ToHashSet(StringComparer.Ordinal);
        return For(mapping).Where(e => !busy.Contains(e.Path) && e.NextCheck <= now).OrderBy(e => e.NextCheck).Take(max).ToList();
    }

    /// <summary>Result of one look at the remote. Returns true if the file is newly reported as missing.</summary>
    /// <param name="remoteSize">null: not there; negative: there, size unknown.</param>
    public bool Report(JournalEntry entry, long? remoteSize, bool onDrive, DateTimeOffset session, DateTimeOffset now)
    {
        // Replaced by a newer upload meanwhile.
        if (!_entries.TryGetValue((entry.Mapping, entry.Path), out var current) || !ReferenceEquals(current, entry)) return false;
        // Confirmed; or deleted or renamed by the user while this session was watching.
        if (remoteSize is { } size && (size < 0 || size == entry.Size) || remoteSize is null && !onDrive && entry.Session == session)
        {
            Remove(entry);
            return false;
        }
        int failures = entry.Failures + 1;
        bool missing = entry.Missing || failures >= Attempts;
        _entries[(entry.Mapping, entry.Path)] = entry with { Failures = failures, Missing = missing, NextCheck = now + (missing ? Later : Retry) };
        _changed |= missing != entry.Missing;
        return missing && !entry.Missing;
    }

    private void Remove(JournalEntry entry) => _changed |= _entries.Remove((entry.Mapping, entry.Path));

    public void Save()
    {
        if (!_changed) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file + ".part", JsonSerializer.Serialize(_entries.Values.ToList()));
            File.Move(_file + ".part", _file, overwrite: true);
            _changed = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
