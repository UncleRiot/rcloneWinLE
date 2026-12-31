using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace RcloneWinLE.Core;

/// <summary>One answer line: a checked file, a sign of life during a long download, or the end.</summary>
public sealed record CheckReply(CheckFile? File = null, bool Busy = false, bool End = false, string? Error = null);

// ANCHOR CHECK_PIPE: companion apps (c2ZipZip) ask whether uploaded files are intact in the cloud.
// Only the current Windows user can connect. One request line with a mount letter and relative
// paths; nothing can be changed, and no credential, remote name or RC address is sent.
public sealed class CheckPipe : IDisposable
{
    public const string PipeName = "rcloneWinLE.check";
    private const int MaxRequest = 512 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan Alive = TimeSpan.FromSeconds(5);
    private readonly string _name;
    private readonly Func<CheckRequest, CancellationToken, IAsyncEnumerable<CheckReply>> _handler;
    private readonly CancellationTokenSource _stop = new();

    public CheckPipe(Func<CheckRequest, CancellationToken, IAsyncEnumerable<CheckReply>> handler, string name = PipeName)
    {
        _handler = handler;
        _name = name;
        _ = Task.Run(AcceptAsync);
    }

    private async Task AcceptAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(_name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                var client = pipe;
                pipe = null;
                _ = Task.Run(() => ServeAsync(client, token));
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

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        using (pipe)
        using (var gone = CancellationTokenSource.CreateLinkedTokenSource(token))
        using (var write = new SemaphoreSlim(1, 1))
            try
            {
                var request = await ReadRequestAsync(pipe, gone.Token).ConfigureAwait(false);
                if (request is null || !RemoteCheck.IsSafe(request))
                {
                    await SendAsync(pipe, write, new(End: true, Error: "request"), gone.Token).ConfigureAwait(false);
                    return;
                }
                var heartbeat = Task.Run(async () =>
                {
                    try
                    {
                        while (true)
                        {
                            await Task.Delay(Alive, gone.Token).ConfigureAwait(false);
                            await SendAsync(pipe, write, new(Busy: true), gone.Token).ConfigureAwait(false);
                        }
                    }
                    // The client left: stop the running check and its download.
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException) { gone.Cancel(); }
                    catch (OperationCanceledException) { }
                });
                await foreach (var reply in _handler(request, gone.Token).ConfigureAwait(false))
                    await SendAsync(pipe, write, reply, gone.Token).ConfigureAwait(false);
                await SendAsync(pipe, write, new(End: true), gone.Token).ConfigureAwait(false);
                gone.Cancel();
                await heartbeat.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or JsonException) { gone.Cancel(); }
    }

    private static async Task<CheckRequest?> ReadRequestAsync(Stream pipe, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var buffer = new byte[4096];
        using var line = new MemoryStream();
        while (line.Length < MaxRequest)
        {
            int read = await pipe.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
            if (read == 0) break;
            int end = Array.IndexOf(buffer, (byte)'\n', 0, read);
            line.Write(buffer, 0, end < 0 ? read : end);
            if (end >= 0) return JsonSerializer.Deserialize<CheckRequest>(line.ToArray(), Json);
        }
        return null;
    }

    private static async Task SendAsync(Stream pipe, SemaphoreSlim write, CheckReply reply, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply, Json) + "\n");
        await write.WaitAsync(token).ConfigureAwait(false);
        try { await pipe.WriteAsync(bytes, token).ConfigureAwait(false); }
        finally { write.Release(); }
    }

    public void Dispose() => _stop.Cancel();
}
