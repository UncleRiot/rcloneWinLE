using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace RcloneWinLE.Core;

public sealed record StatusUpload(string Path, string Phase, int? Percent);
/// <summary>An upload rclone has finished (Ok) or failed, with the time from its log.</summary>
public sealed record StatusDone(string Path, DateTimeOffset At, bool Ok);

/// <summary>Known: the drive answers, so an empty upload list really means nothing is left.</summary>
public sealed record StatusDrive(string Mount, string Name, string State, bool Connected, bool Known, string CacheMode,
    IReadOnlyList<StatusUpload> Uploads, bool Truncated, long? BytesPerSecond, bool Verifies = false,
    IReadOnlyList<StatusDone>? Done = null, long? CacheUsed = null, long? CacheMax = null);

public sealed record StatusMessage(int Version, string App, IReadOnlyList<StatusDrive> Drives);

// ANCHOR STATUS_FEED: read-only drive status for companion apps (c2ZipZip) over a named pipe.
// Only the current Windows user can connect; nothing is received and no credential, remote name
// or RC address is sent. One JSON line per update; the receiver treats silence as unknown.
public sealed class StatusFeed : IDisposable
{
    public const string PipeName = "rcloneWinLE.status";
    public const int MaxUploads = 2000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _name;
    private readonly CancellationTokenSource _stop = new();
    private volatile string _line = "";

    public StatusFeed(string name = PipeName)
    {
        _name = name;
        _ = Task.Run(AcceptAsync);
    }

    public static string Serialize(StatusMessage message) => JsonSerializer.Serialize(message, Json);

    public void Publish(StatusMessage message) => _line = Serialize(message);

    /// <summary>State uses the same order as the tray icon; a waiting upload counts as uploading.</summary>
    public static StatusDrive Drive(string mount, string name, bool connected, bool mounting, bool failed, VfsCacheMode cache,
        TrayTransferSnapshot? snapshot, IReadOnlyList<StatusUpload>? unconfirmed = null,
        IReadOnlyList<StatusDone>? done = null, int cacheMaxGiB = -1, long? cacheDiskFree = null)
    {
        var uploads = (snapshot?.Transfers ?? []).Where(t => t.Direction == TransferDirection.Upload)
            .Select(t => new StatusUpload(t.FullPath.Replace('\\', '/'), t.Phase switch
            {
                TransferPhase.Active => "active", TransferPhase.Waiting => "waiting", _ => "failed"
            }, t.Percent)).ToList();
        // Missing files first, so that they survive the upper limit.
        var listed = uploads.Select(u => u.Path).ToHashSet(StringComparer.Ordinal);
        uploads.InsertRange(0, (unconfirmed ?? []).Where(u => u.Phase == "missing"));
        uploads.AddRange((unconfirmed ?? []).Where(u => u.Phase != "missing" && !listed.Contains(u.Path)));
        bool error = failed || snapshot?.Error == true;
        string state = mounting ? "mounting" : error ? "error" : !connected ? "off"
            : uploads.Count > 0 ? "upload"
            : snapshot?.Transfers.Any(t => t.Direction == TransferDirection.Download && t.Phase == TransferPhase.Active) == true ? "download"
            : "idle";
        // Without a limit of its own the cache may grow as far as its disk allows.
        long? used = cache == VfsCacheMode.Off ? null : snapshot?.Diagnostic?.CacheBytes;
        long? max = used is null ? null : cacheMaxGiB > 0 ? (long)cacheMaxGiB << 30 : used + cacheDiskFree;
        return new(mount, name, state, connected, connected && snapshot?.RcAvailable == true, cache.ToString(),
            uploads.Take(MaxUploads).ToArray(), uploads.Count > MaxUploads, snapshot?.Diagnostic?.BytesPerSecond, unconfirmed is not null, done, used, max);
    }

    private async Task AcceptAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(_name, PipeDirection.Out, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                var client = pipe;
                pipe = null;
                _ = Task.Run(() => SendAsync(client, token));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(10), token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
            finally { pipe?.Dispose(); }
        }
    }

    private async Task SendAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        using (pipe)
            try
            {
                while (!token.IsCancellationRequested)
                {
                    if (_line is { Length: > 0 } line)
                        await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), token).ConfigureAwait(false);
                    await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    public void Dispose() => _stop.Cancel();
}
