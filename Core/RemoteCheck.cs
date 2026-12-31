using System.Text.Json;

namespace RcloneWinLE.Core;

/// <summary>Files below Folder on a mounted drive. Download names those to fetch back and hash,
/// Cache those to compare with their copy in the mount cache.</summary>
public sealed record CheckRequest(string Mount, string Folder, IReadOnlyList<string> Files, IReadOnlyList<string>? Download = null,
    IReadOnlyList<string>? Cache = null);

/// <summary>Size is the size of the file, Hash the fingerprint of what the cloud stores (encrypted for crypt).
/// Error is a short code, never a remote name or a server answer.</summary>
public sealed record CheckFile(string File, long? Size = null, string? HashType = null, string? Hash = null,
    string? Sha256 = null, string? Error = null, string? Cache = null, string? CacheSha256 = null);

// ANCHOR REMOTE_CHECK: asks the remote itself through the mount's RC, never through the VFS cache.
public static class RemoteCheck
{
    public const int MaxFiles = 2000;
    public delegate Task<JsonElement> Rc(string method, object parameters, CancellationToken token);
    /// <summary>Compares one local file with the remote (cryptcheck or check): "match", "differs" or "error".</summary>
    public delegate Task<string> Compare(bool crypt, string localFolder, string remoteFolder, string name, CancellationToken token);
    private static readonly string[] Preferred = ["quickxor", "sha256", "sha1", "md5"];

    public static bool IsSafe(CheckRequest request) =>
        request.Files is { Count: > 0 and <= MaxFiles } && request.Folder is not null &&
        (request.Folder.Length == 0 || IsRelative(request.Folder)) && request.Files.All(IsRelative) &&
        (request.Download?.All(request.Files.Contains) ?? true) && (request.Cache?.All(request.Files.Contains) ?? true);

    private static bool IsRelative(string path) => !string.IsNullOrWhiteSpace(path) && !path.Contains(':') &&
        !path.Contains('\\') && path.Split('/').All(part => part is not ("" or "." or ".."));

    /// <param name="source">Remote and folder of the drive, as used for the mount.</param>
    public static async Task<CheckFile> FileAsync(Rc rc, IReadOnlyList<RemoteInfo> remotes, string source,
        string path, string file, bool download, TimeSpan poll, CancellationToken token, Compare? compare = null)
    {
        try
        {
            var plain = await StatAsync(rc, source, path, hashes: false, token).ConfigureAwait(false);
            if (plain is not { } item) return new(file, Error: "missing");
            long? size = item.TryGetProperty("Size", out var value) && value.TryGetInt64(out long bytes) && bytes >= 0 ? bytes : null;

            var (fs, stored) = await StoredAsync(rc, remotes, source, path, token).ConfigureAwait(false);
            string? type = null, hash = null;
            if (await StatAsync(rc, fs, stored, hashes: true, token).ConfigureAwait(false) is { } raw &&
                raw.TryGetProperty("Hashes", out var all) && all.ValueKind == JsonValueKind.Object)
                foreach (string name in Preferred)
                    if (all.TryGetProperty(name, out var found) && found.GetString() is { Length: > 0 } text)
                    { type = name; hash = text; break; }

            var result = new CheckFile(file, size, type, hash);
            if (compare is not null)
            {
                // Without a hash at the storage there is nothing the cache could be compared with.
                var (state, cached) = hash is null ? ("error", null) : await CacheAsync(rc, compare, remotes, source, path, token).ConfigureAwait(false);
                result = result with { Cache = state, CacheSha256 = cached };
            }
            if (!download) return result;
            string? sha = await DownloadHashAsync(rc, Join(source, path), poll, token).ConfigureAwait(false);
            return sha is null ? result with { Error = "download" } : result with { Sha256 = sha };
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or JsonException
            or KeyNotFoundException or OperationCanceledException && !token.IsCancellationRequested)
        {
            return new(file, Error: "rclone");
        }
    }

    // ANCHOR CACHE_CHECK: the file still lying in the mount cache, compared with what the cloud stores.
    // Only a complete, uploaded cache file counts; a partly read one would look damaged.
    private static async Task<(string State, string? Sha256)> CacheAsync(Rc rc, Compare compare, IReadOnlyList<RemoteInfo> remotes,
        string source, string path, CancellationToken token)
    {
        try
        {
            var stats = await rc("vfs/stats", new { }, token).ConfigureAwait(false);
            if (!stats.TryGetProperty("diskCache", out var disk) || disk.ValueKind != JsonValueKind.Object) return ("none", null);
            string data = Local(disk, "path", path), meta = Local(disk, "pathMeta", path);
            if (!File.Exists(data) || !IsComplete(meta, new FileInfo(data).Length)) return ("none", null);
            string sha;
            await using (var stream = new FileStream(data, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
                sha = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream, token).ConfigureAwait(false)).ToLowerInvariant();
            int colon = source.IndexOf(':');
            bool crypt = colon > 0 && remotes.Any(r => r.Name == source[..colon] && r.IsCrypt);
            string full = Join(source, path);
            int cut = full.LastIndexOf('/');
            string folder = cut < 0 ? full[..(colon + 1)] : full[..cut];
            return (await compare(crypt, Path.GetDirectoryName(data)!, folder, Path.GetFileName(data), token).ConfigureAwait(false), sha);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or HttpRequestException
            or JsonException or KeyNotFoundException or TimeoutException or ArgumentException
            or OperationCanceledException && !token.IsCancellationRequested)
        {
            return ("error", null);
        }
    }

    private static string Local(JsonElement disk, string key, string path)
    {
        string root = disk.GetProperty(key).GetString() ?? "";
        if (root.StartsWith(@"\\?\", StringComparison.Ordinal)) root = root[4..];
        if (!Path.IsPathFullyQualified(root)) throw new IOException();
        return Path.Combine(root, path.Replace('/', '\\'));
    }

    private static bool IsComplete(string meta, long length)
    {
        if (!File.Exists(meta)) return false;
        using var document = JsonDocument.Parse(File.ReadAllText(meta));
        var root = document.RootElement;
        if (root.GetProperty("Dirty").GetBoolean() || root.GetProperty("Size").GetInt64() != length) return false;
        if (length == 0) return true;
        var ranges = root.GetProperty("Rs");
        return ranges.ValueKind == JsonValueKind.Array && ranges.GetArrayLength() == 1 &&
            ranges[0].GetProperty("Pos").GetInt64() == 0 && ranges[0].GetProperty("Size").GetInt64() == length;
    }

    private static async Task<JsonElement?> StatAsync(Rc rc, string fs, string remote, bool hashes, CancellationToken token)
    {
        object parameters = hashes
            ? new { fs, remote, opt = new { showHash = true } }
            : new { fs, remote };
        var result = await rc("operations/stat", parameters, token).ConfigureAwait(false);
        var item = result.GetProperty("item");
        return item.ValueKind == JsonValueKind.Object ? item : null;
    }

    // Unwraps crypt remotes: the hash lives at the storage below, under the encrypted name.
    private static async Task<(string Fs, string Path)> StoredAsync(Rc rc, IReadOnlyList<RemoteInfo> remotes,
        string source, string path, CancellationToken token)
    {
        string fs = source;
        for (int depth = 0; depth < 3; depth++)
        {
            int colon = fs.IndexOf(':');
            if (colon < 0) break;
            var remote = remotes.FirstOrDefault(r => r.Name == fs[..colon]);
            if (remote is not { IsCrypt: true, Target: { Length: > 0 } target } || !target.Contains(':')) break;
            // The encode command ignores the folder of fs, so the whole path below the crypt root goes in.
            string full = string.Join('/', new[] { fs[(colon + 1)..], path }.Where(p => p.Length > 0));
            var encoded = await rc("backend/command", new { command = "encode", fs = remote.Name + ":", arg = new[] { full } }, token).ConfigureAwait(false);
            path = encoded.GetProperty("result")[0].GetString() ?? throw new JsonException();
            fs = target;
        }
        return (fs, path);
    }

    private static async Task<string?> DownloadHashAsync(Rc rc, string file, TimeSpan poll, CancellationToken token)
    {
        var start = await rc("operations/hashsum", new Dictionary<string, object>
        {
            ["fs"] = file, ["hashType"] = "sha256", ["download"] = true, ["_async"] = true
        }, token).ConfigureAwait(false);
        long job = start.GetProperty("jobid").GetInt64();
        bool finished = false;
        try
        {
            while (true)
            {
                await Task.Delay(poll, token).ConfigureAwait(false);
                var status = await rc("job/status", new { jobid = job }, token).ConfigureAwait(false);
                if (!status.GetProperty("finished").GetBoolean()) continue;
                finished = true;
                if (!status.GetProperty("success").GetBoolean()) return null;
                var lines = status.GetProperty("output").GetProperty("hashsum");
                return lines.GetArrayLength() == 1 && lines[0].GetString()?.Split(' ')[0] is { Length: 64 } sha ? sha : null;
            }
        }
        finally
        {
            // A cancelled check must not keep downloading.
            if (!finished)
                try { await rc("job/stop", new { jobid = job }, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or JsonException) { }
        }
    }

    public static string Join(string source, string path) =>
        source.EndsWith(':') || source.EndsWith('/') ? source + path : source + "/" + path;
}
