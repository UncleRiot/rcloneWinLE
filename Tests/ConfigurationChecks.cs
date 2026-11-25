using System.Text.Json;
using RcloneWinLE.Core;
using RcloneWinLE.Services;

namespace RcloneWinLE.Checks;

/// <summary>
/// Optional integration checks against a real rclone executable. All configuration commands
/// use temporary local fixtures. A deliberate directory-listing stub returns an empty remote
/// directory, so these checks do not authenticate or access Microsoft/OneDrive.
/// </summary>
public static class ConfigurationChecks
{
    public static async Task RunAsync(Action<bool, string> check, string rclonePath)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "rcloneWinLE-config-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var config = Path.Combine(scratch, "rclone.conf");
            await File.WriteAllTextAsync(config, "[OneDrive]\ntype = onedrive\n[Local]\ntype = local\n");
            var runner = new ConfigurationRunner();
            var service = new RemoteConfigurationService(runner, () => rclonePath, config, () => new Dictionary<string, string>());
            var remotes = await service.GetRemotesAsync();
            check(remotes.Count == 2 && remotes.Count(r => MappingValidation.IsOneDrive(r, remotes)) == 1,
                "Config: all section metadata retained; shared validation filters unsupported backends");

            const string password = "test-only abc ä漢字 !1234567";
            const string salt = "test-only salt";
            runner.TrackedSecrets = [password, salt];
            var crypt = await service.CreateCryptAsync("Encrypted", "OneDrive", "empty-target", password, salt, "standard", true);
            check(crypt.IsCrypt, "Config: real rclone noninteractive Crypt setup completes");
            var raw = await new RcloneProcessRunner().RunAsync(rclonePath, ["config", "dump", "--config", config]);
            using (var doc = JsonDocument.Parse(raw.Output))
            {
                var entry = doc.RootElement.GetProperty("Encrypted");
                check(entry.GetProperty("password").GetString() != password && entry.GetProperty("password2").GetString() != salt,
                    "Config: password and salt are obscured by the engine");
                check(entry.GetProperty("remote").GetString() == "OneDrive:empty-target", "Config: Crypt target persisted");
                check(!entry.TryGetProperty("filename_encryption", out var mode) || mode.GetString() == "standard",
                    "Config: Crypt standard filename mode retained");
            }
            check(runner.SecretSeenInStdin && !runner.SecretSeenInArguments && !runner.ClearSecretSeenInEnvironment,
                "Config: clear Crypt secrets use stdin only; obscured answers use process environment");

            var collisionRejected = false;
            try { await service.CreateCryptAsync("Encrypted", "OneDrive", "empty-target", password, salt, "standard", true); }
            catch (InvalidOperationException) { collisionRejected = true; }
            check(collisionRejected, "Config: an existing remote cannot be overwritten");
            await service.CancelNewRemoteAsync("Encrypted");
            check((await service.GetRemotesAsync()).Any(r => r.Name == "Encrypted"), "Config: cancellation cannot remove a completed remote");

            runner.DirectoryContainsData = true;
            var populatedRejected = false;
            try { await service.CreateCryptAsync("Unsafe", "OneDrive", "populated-target", password, salt, "standard", true); }
            catch (InvalidOperationException) { populatedRejected = true; }
            check(populatedRejected && !(await service.GetRemotesAsync()).Any(r => r.Name == "Unsafe"),
                "Config: populated target rejected before creating a Crypt profile (listing stub)");
            runner.DirectoryContainsData = false;

            runner.DirectoryDoesNotExist = true;
            await service.CreateCryptAsync("EncryptedNew", "OneDrive", "new-target", password, salt, "standard", true);
            check(runner.CreatedDirectories.SequenceEqual(["EncryptedNew:"]),
                "Config: missing target is created through the completed Crypt profile (cloud mkdir stub)");
            runner.DirectoryDoesNotExist = false;

            var import = Path.Combine(scratch, "incoming.conf");
            const string incoming = "[Other]\ntype = onedrive\n[OtherCrypt]\ntype = crypt\nremote = Other:data\npassword = exact-existing-obscured-value\nfilename_encoding = base64\n";
            await File.WriteAllTextAsync(import, incoming);
            string? currentSecret = "previous-test-key";
            var importer = new RemoteConfigurationService(runner, () => rclonePath, config,
                () => new Dictionary<string, string> { ["RCLONE_CONFIG_PASS"] = currentSecret ?? "" });
            var before = await File.ReadAllTextAsync(config);
            var failureRaised = false;
            try
            {
                await importer.ImportAsync(import, null, secret =>
                {
                    if (secret is null) throw new IOException("Injected secret persistence failure.");
                    currentSecret = secret;
                });
            }
            catch (IOException) { failureRaised = true; }
            check(failureRaised && await File.ReadAllTextAsync(config) == before && currentSecret == "previous-test-key",
                "Config: failed secret persistence keeps previous config and restores its secret");

            await importer.ImportAsync(import, null, secret => currentSecret = secret);
            check(await File.ReadAllTextAsync(import) == incoming && await File.ReadAllTextAsync(config) == incoming,
                "Config: import preserves source bytes including existing Crypt encoding/key parameters");
            check(currentSecret is null && await File.ReadAllTextAsync(config + ".before-import") == before,
                "Config: plaintext import clears prior password and preserves previous config backup");

            var occupiedDestination = Path.Combine(scratch, "occupied.conf");
            Directory.CreateDirectory(occupiedDestination);
            currentSecret = "old-key-before-file-failure";
            var blockedImporter = new RemoteConfigurationService(runner, () => rclonePath, occupiedDestination,
                () => new Dictionary<string, string> { ["RCLONE_CONFIG_PASS"] = currentSecret ?? "" });
            var fileFailureRaised = false;
            try { await blockedImporter.ImportAsync(import, null, secret => currentSecret = secret); }
            catch (IOException) { fileFailureRaised = true; }
            check(fileFailureRaised && currentSecret == "old-key-before-file-failure",
                "Config: failed atomic file replacement restores the previous secret");
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    private sealed class ConfigurationRunner : IRcloneRunner
    {
        private readonly RcloneProcessRunner _real = new();
        public string[] TrackedSecrets { get; set; } = [];
        public bool SecretSeenInStdin { get; private set; }
        public bool SecretSeenInArguments { get; private set; }
        public bool ClearSecretSeenInEnvironment { get; private set; }
        public bool DirectoryContainsData { get; set; }
        public bool DirectoryDoesNotExist { get; set; }
        public List<string> CreatedDirectories { get; } = [];

        public async Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments,
            IReadOnlyDictionary<string, string>? environment = null, string? standardInput = null,
            TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            if (TrackedSecrets.Any(secret => arguments.Any(arg => arg.Contains(secret, StringComparison.Ordinal)))) SecretSeenInArguments = true;
            if (TrackedSecrets.Any(secret => standardInput?.Contains(secret, StringComparison.Ordinal) == true)) SecretSeenInStdin = true;
            if (environment is not null && TrackedSecrets.Any(secret => environment.Values.Any(value => value.Contains(secret, StringComparison.Ordinal))))
                ClearSecretSeenInEnvironment = true;
            if (arguments[0] == "lsjson")
                return DirectoryDoesNotExist ? new CommandResult(3, "", "Test fixture: directory not found") :
                    new CommandResult(0, DirectoryContainsData ? "[{\"Name\":\"existing.txt\",\"IsDir\":false}]" : "[]", "");
            if (arguments[0] == "mkdir")
            {
                CreatedDirectories.Add(arguments[1]);
                return new CommandResult(0, "", "");
            }
            return await _real.RunAsync(executable, arguments, environment, standardInput, timeout, cancellationToken);
        }
    }
}
