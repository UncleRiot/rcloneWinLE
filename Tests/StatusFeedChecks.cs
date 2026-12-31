using System.IO.Pipes;
using RcloneWinLE.Core;

internal static class StatusFeedChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        var snapshot = new TrayTransferSnapshot(DateTimeOffset.UtcNow,
        [
            new TrayTransfer("a.zip", TransferDirection.Upload, 40) { FullPath = "c2/Job/a.zip", Phase = TransferPhase.Active },
            new TrayTransfer("b.zip", TransferDirection.Upload, null) { FullPath = "c2/Job/b.zip", Phase = TransferPhase.Waiting },
        ]) { RcAvailable = true };
        var busy = StatusFeed.Drive("Y:", "Cloud", true, false, false, VfsCacheMode.Writes, snapshot);
        check(busy is { State: "upload", Known: true } && busy.Uploads.Count == 2 && busy.Uploads[1].Phase == "waiting", "Status feed lists open uploads");
        check(StatusFeed.Drive("Y:", "Cloud", true, false, false, VfsCacheMode.Writes, null) is { State: "idle", Known: false }, "Status feed without telemetry is unknown");
        check(StatusFeed.Drive("Y:", "Cloud", false, false, true, VfsCacheMode.Off, null).State == "error", "Status feed reports a failed mount");

        var measured = snapshot with { Diagnostic = new(true, true, null, null, 0, 0, 0, null, null, 3L << 30, null, null, []) };
        check(StatusFeed.Drive("Y:", "Cloud", true, false, false, VfsCacheMode.Writes, measured, cacheMaxGiB: 10) is { CacheUsed: 3L << 30, CacheMax: 10L << 30 }, "Status feed reports cache use and limit");
        check(StatusFeed.Drive("Y:", "Cloud", true, false, false, VfsCacheMode.Writes, measured, cacheDiskFree: 1L << 30).CacheMax == 4L << 30, "Without a limit the disk sets it");
        check(StatusFeed.Drive("Y:", "Cloud", true, false, false, VfsCacheMode.Off, measured, cacheMaxGiB: 10) is { CacheUsed: null, CacheMax: null }, "No cache, no cache values");

        string name = "rcloneWinLE.check." + Guid.NewGuid().ToString("N");
        using var feed = new StatusFeed(name);
        feed.Publish(new(1, "test", [busy]));
        using var client = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.ConnectAsync(limit.Token);
        using var reader = new StreamReader(client);
        string? line = await reader.ReadLineAsync(limit.Token);
        check(line == StatusFeed.Serialize(new(1, "test", [busy])), "Status feed sends the published line");

        string folder = Directory.CreateTempSubdirectory().FullName, file = Path.Combine(folder, "m.log");
        static string Line(string msg, string name, string time) => $"{{\"time\":\"{time}\",\"level\":\"info\",\"msg\":\"{msg}\",\"object\":\"{name}\"}}\n";
        File.WriteAllText(Path.Combine(folder, "m-2026-12-24T10-00-00.000.log"), Line("vfs cache: upload succeeded try #1", "c2/old.zip", "2026-12-24T09:00:00+01:00"));
        File.WriteAllText(file, Line("vfs cache: failed to upload try #1, will retry in 10s: x", "c2/a.zip", "2026-12-25T10:00:00.5+01:00") + "{\"half");
        var log = new UploadLog(file);
        var first = log.Read();
        check(first.Count == 2 && first[0] is { Path: "c2/a.zip", Ok: false } && first[1].Path == "c2/old.zip", "Upload log reads current and rotated files");
        File.AppendAllText(file, "\":1}\n" + Line("vfs cache: upload succeeded try #2", "c2/a.zip", "2026-12-25T10:01:00+01:00"));
        check(log.Read()[0] is { Path: "c2/a.zip", Ok: true }, "Upload log keeps the latest result per file");
        check(UploadLog.Parse("{\"msg\":\"Copied (new)\",\"object\":\"a\",\"time\":\"2026-12-25T10:00:00Z\"}") is null, "Upload log ignores other lines");
        Directory.Delete(folder, true);
        Console.WriteLine("SAMPLE: " + line);
    }
}
