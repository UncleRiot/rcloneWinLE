using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RcloneWinLE.Core;

internal static class CheckPipeChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        check(RemoteCheck.IsSafe(new("Y:", "Backups/Job", ["a.zip"])), "Check request with relative paths is accepted");
        foreach (var bad in new[] { "../a.zip", "/a.zip", "c:/a.zip", "a\\b.zip", "x//a.zip", "" })
            check(!RemoteCheck.IsSafe(new("Y:", "", [bad])), "Check request rejects " + bad);
        check(!RemoteCheck.IsSafe(new("Y:", "", ["a.zip"], ["b.zip"])), "Only requested files can be downloaded");

        var calls = new List<string>();
        Task<JsonElement> Rc(string method, object parameters, CancellationToken token)
        {
            string p = JsonSerializer.Serialize(parameters);
            calls.Add(method + " " + p);
            string answer = method switch
            {
                "operations/stat" when p.Contains("showHash") => "{\"item\":{\"Size\":148,\"Hashes\":{\"quickxor\":\"abc\"}}}",
                "operations/stat" when p.Contains("gone") => "{\"item\":null}",
                "operations/stat" => "{\"item\":{\"Size\":100}}",
                "backend/command" => "{\"result\":[\"enc/name\"]}",
                "operations/hashsum" => "{\"jobid\":7}",
                "job/status" => "{\"finished\":true,\"success\":true,\"output\":{\"hashsum\":[\"" + new string('a', 64) + "  a.zip\"]}}",
                _ => throw new IOException()
            };
            return Task.FromResult(JsonDocument.Parse(answer).RootElement.Clone());
        }
        RemoteInfo[] remotes = [new("secret", "crypt", "od:vault"), new("od", "onedrive")];
        var file = await RemoteCheck.FileAsync(Rc, remotes, "secret:Data", "Job/a.zip", "a.zip", true, TimeSpan.Zero, default);
        check(file is { Size: 100, HashType: "quickxor", Hash: "abc", Error: null } && file.Sha256 == new string('a', 64), "Crypt file is checked at the storage below");
        check(calls.Any(c => c.StartsWith("backend/command") && c.Contains("\"Data/Job/a.zip\"")) &&
              calls.Any(c => c.StartsWith("operations/stat {\"fs\":\"od:vault\",\"remote\":\"enc/name\"")) &&
              calls.Any(c => c.StartsWith("operations/hashsum {\"fs\":\"secret:Data/Job/a.zip\"")), "Encoded name and full path are used");
        check((await RemoteCheck.FileAsync(Rc, remotes, "od:", "gone.zip", "gone.zip", false, TimeSpan.Zero, default)).Error == "missing", "Missing file is reported");

        string cache = Directory.CreateTempSubdirectory().FullName, data = Path.Combine(cache, "vfs"), meta = Path.Combine(cache, "vfsMeta");
        Directory.CreateDirectory(Path.Combine(data, "Job"));
        Directory.CreateDirectory(Path.Combine(meta, "Job"));
        File.WriteAllText(Path.Combine(data, "Job", "a.zip"), "1234");
        void Meta(int cached, bool dirty) => File.WriteAllText(Path.Combine(meta, "Job", "a.zip"),
            JsonSerializer.Serialize(new { Size = 4, Rs = new[] { new { Pos = 0, Size = cached } }, Dirty = dirty }));
        Task<JsonElement> CacheRc(string method, object parameters, CancellationToken token) => method == "vfs/stats"
            ? Task.FromResult(JsonSerializer.SerializeToElement(new { diskCache = new { path = data, pathMeta = meta } }))
            : Rc(method, parameters, token);
        (bool Crypt, string Folder, string Name)? compared = null;
        Task<string> Compare(bool crypt, string local, string remote, string file, CancellationToken token)
        {
            compared = (crypt, remote, file);
            return Task.FromResult("match");
        }
        Task<CheckFile> Cached() => RemoteCheck.FileAsync(CacheRc, remotes, "secret:Data", "Job/a.zip", "a.zip", false, TimeSpan.Zero, default, Compare);
        Meta(4, false);
        var held = await Cached();
        check(held is { Cache: "match", CacheSha256: "03ac674216f3e15c761ee1a5e255f067953623c8b388b4459e13f978d7c846f4" } &&
              compared == (true, "secret:Data/Job", "a.zip"), "Cache file is compared with the encrypted remote");
        Meta(2, false);
        check((await Cached()).Cache == "none", "Partly cached file does not count");
        Meta(4, true);
        check((await Cached()).Cache == "none", "File waiting for upload does not count");
        Directory.Delete(cache, true);

        string name = "rcloneWinLE.check." + Guid.NewGuid().ToString("N");
        static async IAsyncEnumerable<CheckReply> Answer(CheckRequest r, [EnumeratorCancellation] CancellationToken token)
        {
            await Task.Yield();
            foreach (var f in r.Files) yield return new(new CheckFile(f, 1));
        }
        using var server = new CheckPipe(Answer, name);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.ConnectAsync(limit.Token);
        await client.WriteAsync("{\"mount\":\"Y:\",\"folder\":\"Job\",\"files\":[\"a.zip\"]}\n"u8.ToArray(), limit.Token);
        using var reader = new StreamReader(client);
        string? first = await reader.ReadLineAsync(limit.Token), last = await reader.ReadLineAsync(limit.Token);
        check(first?.Contains("\"file\":\"a.zip\"") == true && last?.Contains("\"end\":true") == true, "Check pipe answers each file and ends");
    }
}
