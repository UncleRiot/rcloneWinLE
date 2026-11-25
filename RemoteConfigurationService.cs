// Adapted for rcloneWinLE from Rclone UI 3.7.7, lib/rclone/interactive.ts and cli.ts.
// Original: https://github.com/rclone-ui/rclone-ui, Apache-2.0.
// Changed: native .NET CLI state machine, protected process environment, staged imports;
// no RC HTTP daemon, no browser UI. See NOTICE.txt and licenses/Rclone-UI-Apache-2.0.txt.
using System.Text.Json;
using System.Text.RegularExpressions;
using RcloneWinLE.Core;

namespace RcloneWinLE.Services;

/// <summary>OneDrive/crypt configuration and directory selection using the original rclone engine.</summary>
public sealed class RemoteConfigurationService
{
    private readonly IRcloneRunner _runner;
    private readonly Func<string> _enginePath;
    private readonly string _configPath;
    private readonly Func<IReadOnlyDictionary<string, string>> _configEnvironment;
    private readonly bool _keepInternalBackup;
    private readonly SemaphoreSlim _configGate = new(1, 1);
    private readonly HashSet<string> _newRemoteNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reconnectingRemoteNames = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public RemoteConfigurationService(IRcloneRunner runner, Func<string> enginePath, string configPath,
        Func<IReadOnlyDictionary<string, string>> configEnvironment, bool keepInternalBackup = true)
    {
        _runner = runner;
        _enginePath = enginePath;
        _configPath = configPath;
        _configEnvironment = configEnvironment;
        _keepInternalBackup = keepInternalBackup;
    }

    public async Task<IReadOnlyList<RemoteInfo>> GetRemotesAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(["config", "dump"], cancellationToken: cancellationToken);
        EnsureSuccess(result, L.Text("TheRcloneConfigurationCouldNotBeRead"));
        return ReadRemotes(result.Output);
    }

    // ANCHOR CONFIG_SUPPORTED_REMOTES: imported configuration remains byte-for-byte intact.
    // Return metadata for every section; Core.MappingValidation.IsOneDrive is the only scope rule.
    private static IReadOnlyList<RemoteInfo> ReadRemotes(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(L.Text("RcloneDidNotReturnAValidConfiguration"));
        return document.RootElement.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object)
            .Select(p => new RemoteInfo(p.Name, GetString(p.Value, "type"), GetNullableString(p.Value, "remote")))
            .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    // ANCHOR CRYPT_PROFILE_DIAGNOSTICS: read only the non-secret crypt options from
    // rclone's existing encrypted configuration. Missing keys use documented defaults.
    // Passwords, salt and tokens must never be returned to the UI or diagnostics.
    public async Task<CryptProfileOptions> GetCryptOptionsAsync(string name, CancellationToken cancellationToken = default)
    {
        await _configGate.WaitAsync(cancellationToken);
        try
        {
            using var document = await ReadConfigDocumentAsync(cancellationToken);
            var remote = RequireCryptRemote(document.RootElement, name);
            string? mode = GetNullableString(remote, "filename_encryption");
            string? directoryMode = GetNullableString(remote, "directory_name_encryption");
            if (mode is not null && mode is not ("standard" or "obfuscate" or "off"))
                throw new InvalidDataException(L.Text("UnknownCryptFilenameModeTheConfigurationWasNot"));
            if (directoryMode is not null && !bool.TryParse(directoryMode, out _))
                throw new InvalidDataException(L.Text("InvalidCryptDirectoryNameSettingTheConfigurationWas"));
            return new CryptProfileOptions(name, GetString(remote, "remote"), mode ?? "standard",
                directoryMode is null || bool.Parse(directoryMode), mode is not null, directoryMode is not null);
        }
        finally { _configGate.Release(); }
    }

    // ANCHOR CRYPT_OPTIONS_UPDATE: caller requires disconnected mounts, explicit user
    // confirmation and paired config/DPAPI backup. Never set passwords or change target.
    // Reject unexpected backend mutations instead of claiming a successful repair.
    public async Task UpdateCryptOptionsAsync(string name, string filenameMode, bool encryptDirectoryNames,
        CancellationToken cancellationToken = default)
    {
        if (filenameMode is not ("standard" or "obfuscate" or "off"))
            throw new ArgumentException(L.Text("InvalidFilenameMode"), nameof(filenameMode));
        await _configGate.WaitAsync(cancellationToken);
        try
        {
            using var beforeDocument = await ReadConfigDocumentAsync(cancellationToken);
            var before = RequireCryptRemote(beforeDocument.RootElement, name);
            // Snapshot all existing fields (including opaque obscured credentials) for
            // equality checking; do not log, display or serialize them to a new file.
            var original = before.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText(), StringComparer.Ordinal);
            var result = await RunAsync(["config", "update", name,
                    "filename_encryption", filenameMode,
                    "directory_name_encryption", encryptDirectoryNames ? "true" : "false",
                    "--non-interactive"], timeout: TimeSpan.FromSeconds(45), cancellationToken: cancellationToken);
            EnsureSuccess(result, L.Text("CryptSettingsCouldNotBeSaved"));
            // A non-interactive update may return an unresolved question as JSON.
            if (!string.IsNullOrWhiteSpace(result.Output))
            {
                try
                {
                    var step = ReadStep(result.Output);
                    if (!string.IsNullOrEmpty(step.State) || !string.IsNullOrEmpty(step.Error))
                        throw new InvalidOperationException(L.Text("RcloneRequiresAdditionalInputSettingsWereNotConfirmed"));
                }
                catch (JsonException) { /* Some engine versions do not output a step. Verify via config dump below. */ }
            }
            using var afterDocument = await ReadConfigDocumentAsync(cancellationToken);
            var after = RequireCryptRemote(afterDocument.RootElement, name);
            var changed = after.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText(), StringComparer.Ordinal);
            foreach (var pair in original)
            {
                if (pair.Key is "filename_encryption" or "directory_name_encryption") continue;
                if (!changed.TryGetValue(pair.Key, out var current) || current != pair.Value)
                    throw new InvalidOperationException(L.Text("RcloneChangedAdditionalProfileValuesCheckTheConfiguration"));
            }
            if (changed.Keys.Except(original.Keys).Any(key => key is not ("filename_encryption" or "directory_name_encryption")) ||
                GetString(after, "filename_encryption") != filenameMode ||
                GetString(after, "directory_name_encryption") != (encryptDirectoryNames ? "true" : "false"))
                throw new InvalidOperationException(L.Text("CryptSettingsWereNotFullyConfirmedCheckThe"));
        }
        finally { _configGate.Release(); }
    }

    private async Task<JsonDocument> ReadConfigDocumentAsync(CancellationToken cancellationToken)
    {
        var result = await RunAsync(["config", "dump"], cancellationToken: cancellationToken);
        EnsureSuccess(result, L.Text("TheRcloneConfigurationCouldNotBeRead"));
        return JsonDocument.Parse(result.Output);
    }

    private static JsonElement RequireCryptRemote(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var remote) || remote.ValueKind != JsonValueKind.Object ||
            !string.Equals(GetString(remote, "type"), "crypt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.Text("TheSelectedCryptProfileNoLongerExists"));
        return remote;
    }

    public async Task<IReadOnlyList<FolderEntry>> ListFoldersAsync(string remoteName, string path,
        CancellationToken cancellationToken = default)
    {
        var target = BuildTarget(remoteName, path);
        var result = await RunAsync(["lsjson", target, "--dirs-only", "--max-depth", "1", "--no-modtime", "--no-mimetype"],
            timeout: TimeSpan.FromSeconds(45), cancellationToken: cancellationToken);
        EnsureSuccess(result, L.Text("FoldersCouldNotBeLoadedCheckConnectionAnd"));
        using var document = JsonDocument.Parse(result.Output);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(L.Text("RcloneDidNotReturnAValidFolderList"));
        return document.RootElement.EnumerateArray().Where(item => item.TryGetProperty("IsDir", out var isDir) && isDir.GetBoolean())
            .Select(item => new FolderEntry(GetString(item, "Name"), JoinPath(path, GetString(item, "Path"))))
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task ProbeFolderAsync(string remoteName, string path, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(["lsjson", BuildTarget(remoteName, path), "--stat", "--no-modtime", "--no-mimetype"],
            timeout: TimeSpan.FromSeconds(45), cancellationToken: cancellationToken);
        EnsureSuccess(result, L.Text("TheDestinationFolderIsInaccessibleCheckSignIn"));
        using var document = JsonDocument.Parse(result.Output);
        if (!document.RootElement.TryGetProperty("IsDir", out var isDir) || !isDir.GetBoolean())
            throw new InvalidDataException(L.Text("TheSelectedDestinationIsAFileNotA"));
    }

    public async Task<ConfigStep> StartOneDriveAsync(string name, CancellationToken cancellationToken = default)
    {
        await _configGate.WaitAsync(cancellationToken);
        try
        {
            await EnsureNewNameAsync(name, cancellationToken);
            // Record ownership before creating. Cancellation must never delete a pre-existing remote.
            _newRemoteNames.Add(name);
            var result = await RunAsync(["config", "create", name, "onedrive", "--non-interactive", "--obscure"],
                timeout: TimeSpan.FromMinutes(10), cancellationToken: cancellationToken);
            EnsureSuccess(result, L.Text("OnedriveSetupCouldNotBeStarted"));
            return CompleteIfFinished(name, ReadStep(result.Output));
        }
        finally { _configGate.Release(); }
    }

    // ANCHOR ONEDRIVE_DRIVE_IDENTITY: read only the configured Drive-ID from the
    // existing remote before reconnect. Do not expose token/config dump to the UI.
    public async Task<string?> GetConfiguredDriveIdAsync(string name, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(["config", "dump"], cancellationToken: cancellationToken);
        EnsureSuccess(result, L.Text("ThePreviousDriveIdCouldNotBeChecked"));
        using var document = JsonDocument.Parse(result.Output);
        if (!document.RootElement.TryGetProperty(name, out var remote) ||
            remote.ValueKind != JsonValueKind.Object ||
            !string.Equals(GetString(remote, "type"), "onedrive", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.Text("TheSelectedOnedriveProfileNoLongerExists"));
        return GetNullableString(remote, "drive_id");
    }

    // ANCHOR ONEDRIVE_REAUTH: update the existing profile in place. Never create/delete it,
    // and never alter the crypt remote referencing this name. The engine owns OAuth state.
    public async Task<ConfigStep> StartReconnectAsync(string name, CancellationToken cancellationToken = default)
    {
        await _configGate.WaitAsync(cancellationToken);
        try
        {
            var existing = (await GetRemotesAsync(cancellationToken)).FirstOrDefault(r =>
                r.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && r.Type == "onedrive");
            if (existing is null) throw new InvalidOperationException(L.Text("SelectAnExistingOnedriveProfile"));
            var result = await RunAsync(["config", "update", existing.Name, "--non-interactive"],
                timeout: TimeSpan.FromMinutes(10), cancellationToken: cancellationToken);
            EnsureSuccess(result, L.Text("MicrosoftSignInCouldNotBeRestarted"));
            var step = ReadStep(result.Output);
            if (!string.IsNullOrEmpty(step.State)) _reconnectingRemoteNames.Add(existing.Name);
            return step;
        }
        finally { _configGate.Release(); }
    }

    public async Task FinishReconnectAsync(string name, CancellationToken cancellationToken = default)
    {
        await _configGate.WaitAsync(cancellationToken);
        try { _reconnectingRemoteNames.Remove(name); }
        finally { _configGate.Release(); }
    }

    public async Task<ConfigStep> ContinueAsync(string remoteName, ConfigStep step, string answer,
        CancellationToken cancellationToken = default)
    {
        await _configGate.WaitAsync(cancellationToken);
        try
        {
            if (!_newRemoteNames.Contains(remoteName) && !_reconnectingRemoteNames.Contains(remoteName))
                throw new InvalidOperationException(L.Text("ThisSetupIsNoLongerActive"));
            var next = await ContinueCoreAsync(remoteName, step, answer, cancellationToken);
            if (string.IsNullOrEmpty(next.State) && string.IsNullOrEmpty(next.Error))
                _reconnectingRemoteNames.Remove(remoteName);
            return CompleteIfFinished(remoteName, next);
        }
        finally { _configGate.Release(); }
    }

    private async Task<ConfigStep> ContinueCoreAsync(string name, ConfigStep step, string answer, CancellationToken cancellationToken)
    {
        // ANCHOR CONFIG_SECRET_TRANSPORT: --result/--state defaults are supplied via process-only
        // RCLONE_RESULT/RCLONE_STATE. Never log arguments, environment, config dump or state JSON.
        var environment = new Dictionary<string, string>
        {
            ["RCLONE_STATE"] = step.State,
            ["RCLONE_RESULT"] = answer
        };
        var result = await RunAsync(["config", "update", name, "--continue", "--non-interactive"], environment,
            timeout: TimeSpan.FromMinutes(10), cancellationToken: cancellationToken);
        EnsureSuccess(result, L.Text("RcloneDidNotCompleteSetupTryAgain"));
        return ReadStep(result.Output);
    }

    private ConfigStep CompleteIfFinished(string name, ConfigStep step)
    {
        if (string.IsNullOrEmpty(step.State) && string.IsNullOrEmpty(step.Error)) _newRemoteNames.Remove(name);
        return step;
    }

    public async Task CancelNewRemoteAsync(string name, CancellationToken cancellationToken = default)
    {
        await _configGate.WaitAsync(cancellationToken);
        try
        {
            if (!_newRemoteNames.Contains(name)) return;
            var result = await RunAsync(["config", "delete", name], timeout: TimeSpan.FromSeconds(30), cancellationToken: cancellationToken);
            EnsureSuccess(result, L.Text("TheIncompleteProfileCouldNotBeRemoved"));
            _newRemoteNames.Remove(name);
        }
        finally { _configGate.Release(); }
    }

    public async Task<RemoteInfo> CreateCryptAsync(string name, string targetRemoteName, string targetPath,
        string password, string? salt, string filenameEncryption, bool directoryNameEncryption,
        CancellationToken cancellationToken = default)
    {
        ValidateNewName(name);
        if (string.IsNullOrEmpty(password)) throw new ArgumentException(L.Text("EnterACryptPassword"));
        if (filenameEncryption is not ("standard" or "obfuscate" or "off"))
            throw new ArgumentException(L.Text("InvalidFilenameEncryption"));
        if (password.Contains('\n') || password.Contains('\r') || (salt?.IndexOfAny(['\n', '\r']) ?? -1) >= 0)
            throw new ArgumentException(L.Text("PasswordAndSaltMustNotContainLineBreaks"));
        var target = BuildTarget(targetRemoteName, targetPath);
        if (string.IsNullOrWhiteSpace(targetPath.Trim('/')))
            throw new ArgumentException(L.Text("SelectADedicatedSubfolderForANewCrypt"));

        await _configGate.WaitAsync(cancellationToken);
        try
        {
            await EnsureNewNameAsync(name, cancellationToken);
            var remotes = await GetRemotesAsync(cancellationToken);
            if (!remotes.Any(r => r.Name == targetRemoteName && r.Type == "onedrive"))
                throw new InvalidOperationException(L.Text("ANewCryptProfileRequiresABaseOnedrive"));

            // ANCHOR CRYPT_NO_IN_PLACE_CONVERSION: a new crypt profile must not wrap an occupied
            // plaintext directory. Existing encrypted stores are adopted through config import.
            var listing = await RunAsync(["lsjson", target, "--max-depth", "1", "--no-modtime", "--no-mimetype"],
                timeout: TimeSpan.FromSeconds(45), cancellationToken: cancellationToken);
            var createTargetDirectory = listing.ExitCode == 3;
            if (listing.ExitCode == 0)
            {
                using var doc = JsonDocument.Parse(listing.Output);
                if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() != 0)
                    throw new InvalidOperationException(L.Text("TheDestinationFolderAlreadyContainsDataUseAn"));
            }
            else if (listing.ExitCode != 3)
            {
                EnsureSuccess(listing, L.Text("TheCryptDestinationFolderCouldNotBeChecked"));
            }

            _newRemoteNames.Add(name);
            var create = await RunAsync(["config", "create", name, "crypt", "--all", "--non-interactive", "--obscure"],
                cancellationToken: cancellationToken);
            EnsureSuccess(create, L.Text("TheCryptProfileCouldNotBeCreated"));
            var step = ReadStep(create.Output);
            var answers = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["remote"] = target,
                ["filename_encryption"] = filenameEncryption,
                ["directory_name_encryption"] = directoryNameEncryption ? "true" : "false",
                ["password"] = password,
                ["password2"] = salt ?? "",
                ["config_advanced"] = "false"
            };
            for (var transitions = 0; !string.IsNullOrEmpty(step.State); transitions++)
            {
                if (transitions >= 40 || step.Option is null || !string.IsNullOrEmpty(step.Error))
                    throw new InvalidOperationException(L.Text("TheEngineDidNotConfirmTheCryptProfile"));
                var option = step.Option;
                var answer = answers.TryGetValue(option.Name, out var configured) ? configured : option.DefaultValue;
                if (option.Required && string.IsNullOrEmpty(answer))
                    throw new InvalidOperationException(L.Text("TheEngineRequiresAdditionalInput", option.Name));
                // rclone's generic *all-set state writes the answer verbatim (fs/backend_config.go).
                // Match its native ChoosePassword path: obscure password fields first, through stdin.
                // Post-config/OAuth questions use the normal clear-answer continuation protocol.
                if (option.IsPassword && answer.Length > 0)
                {
                    var obscure = await RunAsync(["obscure", "-"], standardInput: answer + "\n", cancellationToken: cancellationToken);
                    EnsureSuccess(obscure, L.Text("TheCryptPasswordCouldNotBePreparedFor"));
                    answer = obscure.Output.Trim();
                    if (answer.Length == 0) throw new InvalidDataException(L.Text("RcloneDidNotReturnAnObscuredCryptPassword"));
                }
                step = await ContinueCoreAsync(name, step, answer, cancellationToken);
            }
            if (!string.IsNullOrEmpty(step.Error)) throw new InvalidOperationException(L.Text("TheEngineCouldNotCompleteTheCryptProfile"));
            if (createTargetDirectory)
            {
                // A newly entered cloud folder must exist before the mount source can be probed.
                // Never remove cloud folders on cancellation/failure; only the new config is cleaned up.
                var mkdir = await RunAsync(["mkdir", name + ":"], timeout: TimeSpan.FromSeconds(60), cancellationToken: cancellationToken);
                EnsureSuccess(mkdir, L.Text("TheCryptProfileWasPreparedButTheNew"));
            }
            _newRemoteNames.Remove(name);
            return new RemoteInfo(name, "crypt", target);
        }
        finally { _configGate.Release(); }
    }

    public Task<bool> ImportAsync(string sourcePath, string? sourcePassword, CancellationToken cancellationToken = default) =>
        ImportAsync(sourcePath, sourcePassword, null, cancellationToken);

    public async Task<bool> ImportAsync(string sourcePath, string? sourcePassword, Action<string?>? persistPassword,
        CancellationToken cancellationToken = default, bool allowNoSupportedProfiles = false)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException(L.Text("TheConfigurationFileWasNotFound"));
        if (new FileInfo(sourcePath).Length > 8 * 1024 * 1024)
            throw new InvalidDataException(L.Text("TheConfigurationFileIsUnusuallyLargeOver8"));
        await _configGate.WaitAsync(cancellationToken);
        var directory = Path.GetDirectoryName(_configPath) ?? throw new InvalidOperationException(L.Text("InvalidConfigurationPath"));
        var staging = Path.Combine(directory, $"import-{Guid.NewGuid():N}.conf");
        try
        {
            Directory.CreateDirectory(directory);
            await using (var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            {
                await input.CopyToAsync(output, cancellationToken);
                await output.FlushAsync(cancellationToken);
            }
            var header = await File.ReadAllTextAsync(staging, cancellationToken);
            var encrypted = header.Split('\n').Any(line => line.TrimEnd('\r') == "RCLONE_ENCRYPT_V0:");
            header = string.Empty;
            if (encrypted && string.IsNullOrEmpty(sourcePassword))
                throw new InvalidDataException(L.Text("ThisRcloneConfIsEncryptedEnterItsConfiguration"));
            var env = new Dictionary<string, string>
            {
                ["RCLONE_CONFIG"] = staging,
                ["RCLONE_ASK_PASSWORD"] = "false",
                ["RCLONE_CONFIG_PASS"] = encrypted ? sourcePassword! : ""
            };
            var result = await _runner.RunAsync(_enginePath(), ["config", "dump", "--config", staging, "--ask-password=false"],
                env, timeout: TimeSpan.FromSeconds(30), cancellationToken: cancellationToken);
            EnsureSuccess(result, L.Text("TheConfigurationCouldNotBeOpenedCheckFile"));
            var remotes = ReadRemotes(result.Output);
            if (!allowNoSupportedProfiles && !remotes.Any(remote => MappingValidation.IsOneDrive(remote, remotes)))
                throw new InvalidDataException(L.Text("TheFileContainsNoSupportedOnedriveOrOnedrive"));

            // ANCHOR CONFIG_IMPORT_ATOMIC: validate a private staging copy first, never edit the
            // source. Keep original keys, salts, encoding options and unsupported remote sections.
            cancellationToken.ThrowIfCancellationRequested();
            var previousEnvironment = _configEnvironment();
            previousEnvironment.TryGetValue("RCLONE_CONFIG_PASS", out var previousPassword);
            try
            {
                // Persist the new secret before the atomic replacement. If either write fails,
                // the previous secret is restored while the previous config remains in place.
                persistPassword?.Invoke(encrypted ? sourcePassword : null);
                if (File.Exists(_configPath))
                    File.Replace(staging, _configPath, _keepInternalBackup ? _configPath + ".before-import" : null, ignoreMetadataErrors: false);
                else
                    File.Move(staging, _configPath);
            }
            catch (Exception importError)
            {
                try { persistPassword?.Invoke(previousPassword); }
                catch (Exception restoreError)
                {
                    throw new AggregateException(L.Text("ImportDidNotCompleteAndThePreviousConfiguration"), importError, restoreError);
                }
                throw;
            }
            return encrypted;
        }
        finally
        {
            try { if (File.Exists(staging)) File.Delete(staging); }
            finally { _configGate.Release(); }
        }
    }

    private async Task EnsureNewNameAsync(string name, CancellationToken cancellationToken)
    {
        ValidateNewName(name);
        // Check every configured remote, including unsupported types, to avoid overwrites.
        var result = await RunAsync(["config", "dump"], cancellationToken: cancellationToken);
        EnsureSuccess(result, L.Text("ExistingProfilesCouldNotBeChecked"));
        using var doc = JsonDocument.Parse(result.Output);
        if (doc.RootElement.EnumerateObject().Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(L.Text("AProfileWithThisNameAlreadyExists"));
    }

    public static void ValidateNewName(string name)
    {
        if (!Regex.IsMatch(name, "^[A-Za-z][A-Za-z0-9_-]{1,63}$", RegexOptions.CultureInvariant))
            throw new ArgumentException(L.Text("ProfileNames264CharactersStartingWithA"));
    }

    public static string BuildTarget(string remoteName, string path)
    {
        if (string.IsNullOrWhiteSpace(remoteName) || remoteName.StartsWith('-') || remoteName.Any(char.IsControl) || remoteName.IndexOfAny([':', '/', '\\']) >= 0)
            throw new ArgumentException(L.Text("InvalidProfileName"));
        var normalized = NormalizePath(path);
        return remoteName + ":" + normalized;
    }

    public static string NormalizePath(string path)
    {
        var normalized = DriveMapping.NormalizeRemotePath(path ?? "");
        if (normalized.Any(char.IsControl) || normalized.Split('/').Any(part => part is "." or ".."))
            throw new ArgumentException(L.Text("TheFolderPathMustNotContainRelativeJumps"));
        return normalized;
    }

    private static string JoinPath(string parent, string child) => string.Join('/', new[] { NormalizePath(parent), NormalizePath(child) }.Where(p => p.Length > 0));

    private async Task<CommandResult> RunAsync(IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? extraEnvironment = null,
        TimeSpan? timeout = null, string? standardInput = null, CancellationToken cancellationToken = default)
    {
        var environment = new Dictionary<string, string>(_configEnvironment(), StringComparer.OrdinalIgnoreCase)
        {
            ["RCLONE_CONFIG"] = _configPath,
            ["RCLONE_ASK_PASSWORD"] = "false"
        };
        if (extraEnvironment is not null)
            foreach (var pair in extraEnvironment) environment[pair.Key] = pair.Value;
        var args = arguments.Concat(["--config", _configPath, "--ask-password=false", "--log-level", "ERROR"]).ToArray();
        return await _runner.RunAsync(_enginePath(), args, environment, standardInput: standardInput,
            timeout: timeout ?? TimeSpan.FromSeconds(45), cancellationToken: cancellationToken);
    }

    private static ConfigStep ReadStep(string json) => JsonSerializer.Deserialize<ConfigStep>(json, JsonOptions)
        ?? throw new InvalidDataException(L.Text("TheEngineDidNotReturnAValidSetup"));

    private static void EnsureSuccess(CommandResult result, string message)
    {
        // stdout can contain complete tokens/passwords: error messages deliberately never echo it.
        if (result.ExitCode != 0) throw new InvalidOperationException(L.Text("RcloneErrorCode", message, result.ExitCode));
    }

    private static string GetString(JsonElement element, string name) => GetNullableString(element, name) ?? "";
    private static string? GetNullableString(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

public sealed class ConfigStep
{
    public string State { get; set; } = "";
    public ConfigQuestion? Option { get; set; }
    public string Error { get; set; } = "";
    public string Result { get; set; } = "";
}

public sealed class ConfigQuestion
{
    public string Name { get; set; } = "";
    public string Help { get; set; } = "";
    public string Type { get; set; } = "";
    public JsonElement Default { get; set; }
    public string? DefaultStr { get; set; }
    public bool Required { get; set; }
    public bool IsPassword { get; set; }
    public bool Sensitive { get; set; }
    public bool Exclusive { get; set; }
    public List<ConfigExample> Examples { get; set; } = [];
    public string DefaultValue => Default.ValueKind switch
    {
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.String => Default.GetString() ?? "",
        JsonValueKind.Number => Default.GetRawText(),
        _ => DefaultStr ?? ""
    };
}

public sealed class ConfigExample
{
    public string Value { get; set; } = "";
    public string Help { get; set; } = "";
    public string Label => string.IsNullOrWhiteSpace(Help) ? Value : Help.Replace('\n', ' ').Trim();
    public bool ShowDriveId { get; set; }
    public string DisplayLabel => ShowDriveId ? L.Text("DriveIdLabel", Label, Value) : Label;
}

/// <summary>Non-secret metadata only; missing fields are resolved to Rclone defaults.</summary>
public sealed record CryptProfileOptions(string Name, string Remote, string FilenameEncryption,
    bool DirectoryNameEncryption, bool ExplicitFilenameMode, bool ExplicitDirectoryMode);
