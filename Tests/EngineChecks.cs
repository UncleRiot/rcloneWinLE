using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using RcloneWinLE.Core;

namespace RcloneWinLE.Checks;

/// <summary>
/// Exercises engine validation/selection with a fake runner and a non-executable PE fixture.
/// These checks never launch a Windows executable, contact OneDrive or claim a mount test.
/// </summary>
public static class EngineChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        check(EngineManager.ParseVersionOutput("rclone v1.76.0\n- os/type: windows") == "1.76.0", "engine version: actual first line parsed");
        check(EngineManager.ParseVersionOutput("rclone v1.76.0-beta.123\n") == "1.76.0-beta.123", "engine version: prerelease preserved");
        check(EngineManager.ParseVersionOutput("other v1.76.0") is null, "engine version: unrelated program rejected");
        check(EngineManager.ParseVersionOutput("rclone v1.76.0/../../other") is null, "engine version: unsafe version rejected");
        var hash = new string('a', 64);
        check(EngineManager.ParseExpectedSha256($"-----BEGIN PGP SIGNED MESSAGE-----\n{hash}  engine.zip\n", "engine.zip") == hash,
            "checksum: exact archive selected");
        check(EngineManager.ParseExpectedSha256($"{hash}  engine.zip\n{hash}  engine.zip\n", "engine.zip") is null,
            "checksum: duplicate archive entries rejected");
        check(EngineManager.ParseExpectedSha256($"{hash}  other-engine.zip", "engine.zip") is null,
            "checksum: similar archive name is not accepted");

        var root = Path.Combine(Path.GetTempPath(), "rcloneWinLE-engine-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var sourceA = WriteFixture(root, "source-a.exe", (byte)'A');
            var sourceB = WriteFixture(root, "source-b.exe", (byte)'B');
            var invalid = WriteFixture(root, "unsupported.exe", (byte)'X');
            var sourceHash = SHA256.HashData(await File.ReadAllBytesAsync(sourceA));
            bool busy = false;
            var runner = new FakeRunner();
            var managed = Path.Combine(root, "managed");
            var manager = new EngineManager(managed, runner, () => busy);
            await manager.LoadAsync();
            check(!manager.HasEngine && manager.ActivePath is null, "engine: empty installation has no fabricated version");

            int callsBefore = runner.Calls;
            await MustThrowAsync<InvalidDataException>(() => manager.ImportAsync(sourceA, new string('0', 64)), check,
                "engine import: hash mismatch rejected before execution");
            check(runner.Calls == callsBefore && manager.ActivePath is null, "engine import: mismatched binary was not probed or activated");

            var first = await manager.ImportAsync(sourceA);
            check(first.Version == "1.70.0" && manager.ActivePath == first.Path && File.Exists(first.Path), "engine import: validated copy activated");
            check(first.Path != sourceA && SHA256.HashData(await File.ReadAllBytesAsync(sourceA)).SequenceEqual(sourceHash),
                "engine import: external source remains unchanged");
            var firstPath = manager.ActivePath;
            var firstManifest = await File.ReadAllTextAsync(Path.Combine(managed, "engine.json"));

            await MustThrowAsync<InvalidDataException>(() => manager.ImportAsync(invalid), check, "engine import: missing mount capability rejected");
            check(manager.ActivePath == firstPath && await File.ReadAllTextAsync(Path.Combine(managed, "engine.json")) == firstManifest,
                "engine import: failed probe keeps active manifest unchanged");

            busy = true;
            callsBefore = runner.Calls;
            await MustThrowAsync<InvalidOperationException>(() => manager.ImportAsync(sourceB), check, "engine import: running mounts block switch");
            check(manager.ActivePath == firstPath && runner.Calls == callsBefore, "engine import: busy guard runs before probe");
            busy = false;

            // A mount appearing during staging must also block the final selection change.
            runner.OnRun = () => busy = true;
            await MustThrowAsync<InvalidOperationException>(() => manager.ImportAsync(sourceB), check,
                "engine import: idle state rechecked before activation");
            check(manager.ActivePath == firstPath, "engine import: late busy state preserves active engine");
            busy = false;
            runner.OnRun = null;

            var second = await manager.ImportAsync(sourceB);
            check(second.Version == "1.71.0" && manager.PreviousPath == firstPath, "engine update: previous version retained");
            var reloaded = new EngineManager(managed, runner, () => busy);
            await reloaded.LoadAsync();
            check(reloaded.ActivePath == second.Path && reloaded.PreviousPath == firstPath, "engine manifest: selection survives restart");
            var rollback = await reloaded.RollbackAsync();
            check(rollback.Path == firstPath && reloaded.PreviousPath == second.Path, "engine rollback: previous validated binary activated");
            check((await reloaded.GetActiveInfoAsync()).Version == "1.70.0", "engine About: actual active version probed");

            var beforeWizardSelection = await File.ReadAllTextAsync(Path.Combine(managed, "engine.json"));
            await MustThrowAsync<IOException>(() => reloaded.ImportWithConfigurationAsync(sourceB,
                () => Task.FromException<bool>(new IOException("Injected wizard commit failure"))), check,
                "wizard engine: failed configuration commit is reported");
            check(reloaded.ActivePath == firstPath && reloaded.PreviousPath == second.Path &&
                await File.ReadAllTextAsync(Path.Combine(managed, "engine.json")) == beforeWizardSelection,
                "wizard engine: failed configuration commit restores exact active and previous engine selection");

            runner.FailSelfUpdate = true;
            await MustThrowAsync<InvalidOperationException>(() => reloaded.UpdateAsync(), check,
                "engine update: failed verified updater rejected");
            check(reloaded.ActivePath == firstPath, "engine update: failed updater preserves active version");
            check(!reloaded.IsChangingEngine, "engine lifecycle: mutation guard released after failure");

            var unsafeRoot = Path.Combine(root, "unsafe");
            Directory.CreateDirectory(unsafeRoot);
            await File.WriteAllTextAsync(Path.Combine(unsafeRoot, "engine.json"),
                JsonSerializer.Serialize(new { SchemaVersion = 1, ActiveRelativePath = "../rclone.exe" }));
            var unsafeManager = new EngineManager(unsafeRoot, runner, () => false);
            await MustThrowAsync<InvalidDataException>(() => unsafeManager.LoadAsync(), check,
                "engine manifest: path traversal rejected");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task MustThrowAsync<T>(Func<Task> operation, Action<bool, string> check, string name) where T : Exception
    {
        try { await operation(); check(false, name); }
        catch (T) { check(true, name); }
    }

    private static string WriteFixture(string root, string name, byte versionMarker)
    {
        var bytes = new byte[256];
        bytes[0] = (byte)'M'; bytes[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(60), 64);
        bytes[64] = (byte)'P'; bytes[65] = (byte)'E';
        ushort architecture = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => 0x8664,
            Architecture.X86 => 0x014c,
            Architecture.Arm64 => 0xaa64,
            _ => throw new PlatformNotSupportedException()
        };
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(68), architecture);
        bytes[128] = versionMarker;
        var path = Path.Combine(root, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private sealed class FakeRunner : IRcloneRunner
    {
        public int Calls { get; private set; }
        public Action? OnRun { get; set; }
        public bool FailSelfUpdate { get; set; }

        public async Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments,
            IReadOnlyDictionary<string, string>? environment = null, string? standardInput = null,
            TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            OnRun?.Invoke();
            var marker = (await File.ReadAllBytesAsync(executable, cancellationToken))[128];
            if (arguments[0] == "version")
                return new(0, $"rclone v{(marker == 'A' ? "1.70.0" : "1.71.0")}\n- os/type: windows", "");
            if (arguments[0] == "mount")
                return new(0, marker == 'X' ? "unsupported" : "--vfs-cache-mode --vfs-cache-max-size --vfs-cache-max-age --vfs-write-back --volname --network-mode", "");
            if (arguments.SequenceEqual(new[] { "help", "flags" }))
                return new(0, "--log-file-max-size --log-file-max-backups --log-file-max-age --use-json-log --password-command", "");
            if (arguments[0] == "config") return new(0, "--non-interactive --continue --state --result --all --obscure", "");
            if (arguments[0] == "lsjson") return new(0, "--dirs-only --stat --no-modtime --no-mimetype", "");
            if (arguments.SequenceEqual(new[] { "selfupdate", "--help" })) return new(0, "--output", "");
            if (arguments[0] == "selfupdate" && FailSelfUpdate) return new(1, "", "simulated verification failure");
            throw new InvalidOperationException("Unexpected fake command: " + string.Join(' ', arguments));
        }
    }
}
