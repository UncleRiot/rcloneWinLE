using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace RcloneWinLE.Core;

public sealed record TransferLogEntry(DateTimeOffset Time, TransferDirection Direction, string Account, string Path)
{
    // New cloud path of a moved file; Path is the old one.
    public string? Target { get; init; }
}

// ANCHOR TRANSFER_LOG: completed transfers and moves only, one JSON line each, newest last.
// Stores account name and cloud path on the user's request; never local source paths.
public static class TransferLog
{
    public const string FileName = "transfers.jsonl";
    public const int MaxEntries = 5000;
    public const int MaxPathLength = 500;
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static List<TransferLogEntry> Read(string file) =>
        File.Exists(file) ? Parse(File.ReadAllBytes(file)) : [];

    // Damaged or foreign lines are skipped.
    public static List<TransferLogEntry> Parse(byte[] data)
    {
        List<TransferLogEntry> entries = [];
        foreach (string line in Encoding.UTF8.GetString(data).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                if (JsonSerializer.Deserialize<TransferLogEntry>(line, Options) is { Account: not null, Path: not null } entry)
                    entries.Add(entry);
            }
            catch (JsonException) { }
        }
        return entries;
    }

    // Rclone reopens a file for further reads; one entry per file within a few minutes is enough.
    public static List<TransferLogEntry> Merge(IEnumerable<TransferLogEntry> existing, IEnumerable<TransferLogEntry> added)
    {
        List<TransferLogEntry> result = [];
        Dictionary<(string, string, string?, TransferDirection), DateTimeOffset> last = [];
        foreach (var entry in existing.Concat(added).OrderBy(e => e.Time))
        {
            var key = (entry.Account, entry.Path, entry.Target, entry.Direction);
            if (last.TryGetValue(key, out var time) && entry.Time - time < RepeatWindow) continue;
            last[key] = entry.Time;
            result.Add(entry);
        }
        if (result.Count > MaxEntries) result.RemoveRange(0, result.Count - MaxEntries);
        return result;
    }

    public static void Add(string file, IEnumerable<TransferLogEntry> added)
    {
        var entries = Merge(Read(file), added);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        string temporary = file + ".tmp";
        File.WriteAllLines(temporary, entries.Select(e => JsonSerializer.Serialize(e, Options)));
        File.Move(temporary, file, overwrite: true);
    }
}
