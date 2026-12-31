using System.Text;
using System.Text.Json;

namespace RcloneWinLE.Core;

// ANCHOR UPLOAD_LOG: when rclone finished or failed an upload, read from its own JSON log.
// The log is rotated by rclone, so old entries can be gone; nothing is guessed then.
public sealed class UploadLog(string logFile)
{
    private const string Succeeded = "vfs cache: upload succeeded", Failed = "vfs cache: failed to upload";
    private readonly Dictionary<string, StatusDone> _done = new(StringComparer.Ordinal);
    private long _position = -1;

    public IReadOnlyList<StatusDone> Read(int max = StatusFeed.MaxUploads)
    {
        try
        {
            long length = File.Exists(logFile) ? new FileInfo(logFile).Length : 0;
            // First look, or rclone started a new file: the rotated ones are read as well.
            if (_position < 0 || length < _position)
            {
                string folder = Path.GetDirectoryName(logFile)!;
                if (Directory.Exists(folder))
                    foreach (string old in Directory.EnumerateFiles(folder, Path.GetFileNameWithoutExtension(logFile) + "-*.log").Order(StringComparer.Ordinal))
                        ReadFrom(old, 0);
                _position = 0;
            }
            if (length > _position) _position = ReadFrom(logFile, _position);
        }
        // Read again with the next look.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return _done.Values.OrderByDescending(d => d.At).Take(max).ToArray();
    }

    // Returns the position after the last complete line.
    private long ReadFrom(string file, long start)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Position = start;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        byte[] bytes = buffer.ToArray();
        int end = Array.LastIndexOf(bytes, (byte)'\n') + 1;
        foreach (string line in Encoding.UTF8.GetString(bytes, 0, end).Split('\n'))
            if (Parse(line) is { } done) _done[done.Path] = done;
        return start + end;
    }

    public static StatusDone? Parse(string line)
    {
        bool ok = line.Contains(Succeeded, StringComparison.Ordinal);
        if (!ok && !line.Contains(Failed, StringComparison.Ordinal)) return null;
        try
        {
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            return root.TryGetProperty("object", out var name) && name.GetString() is { Length: > 0 } path
                && root.TryGetProperty("time", out var time) && time.TryGetDateTimeOffset(out var at)
                ? new(path.Replace('\\', '/'), at, ok) : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }
}
