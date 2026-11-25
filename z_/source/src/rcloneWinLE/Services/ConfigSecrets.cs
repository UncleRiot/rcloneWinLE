using System.Security.Cryptography;
using System.Text;
using RcloneWinLE.Core;

namespace RcloneWinLE.Services;

public sealed class ConfigSecrets(AppPaths paths)
{
    public string CreateImportBackup()
    {
        // IMPORT-RECOVERY-PAIR: encrypted config and its DPAPI key must be backed up together.
        string directory = Path.Combine(paths.ConfigDirectory, "backups", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        if (File.Exists(paths.ConfigFile)) File.Copy(paths.ConfigFile, Path.Combine(directory, "rclone.conf"));
        if (File.Exists(paths.SecretFile)) File.Copy(paths.SecretFile, Path.Combine(directory, "password.dpapi"));
        File.WriteAllText(Path.Combine(directory, "backup-complete.txt"), "rcloneWinLE configuration and matching current-user DPAPI key.\n");
        return directory;
    }

    public string? ReadPassword()
    {
        if (!File.Exists(paths.SecretFile)) return null;
        byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(paths.SecretFile), null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public void SavePassword(string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            if (File.Exists(paths.SecretFile)) File.Delete(paths.SecretFile);
            return;
        }
        byte[] clear = Encoding.UTF8.GetBytes(password);
        string temporary = paths.SecretFile + ".tmp";
        try
        {
            byte[] encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(temporary, encrypted);
            if (File.Exists(paths.SecretFile)) File.Replace(temporary, paths.SecretFile, paths.SecretFile + ".bak");
            else File.Move(temporary, paths.SecretFile);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public IReadOnlyDictionary<string, string> EnvironmentForConfig()
    {
        Dictionary<string, string> environment = new(StringComparer.OrdinalIgnoreCase)
        { ["RCLONE_ASK_PASSWORD"] = "false" };
        string? password = ReadPassword();
        if (password is not null) environment["RCLONE_CONFIG_PASS"] = password;
        return environment;
    }

    public bool IsEncrypted()
    {
        using var reader = File.OpenText(paths.ConfigFile);
        while (reader.ReadLine() is { } line)
        {
            string value = line.Trim().TrimStart('\uFEFF');
            if (value.Length == 0 || value.StartsWith('#') || value.StartsWith(';')) continue;
            return value == "RCLONE_ENCRYPT_V0:";
        }
        return false;
    }

    /// <summary>Uses rclone's own config encryption. The key stays out of command-line arguments.</summary>
    public async Task EncryptAsync(IRcloneRunner runner, string enginePath, CancellationToken cancellationToken = default)
    {
        if (IsEncrypted()) return;
        string key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        string? oldKey = ReadPassword();
        string temporary = Path.Combine(paths.ConfigDirectory, "encrypt-" + Guid.NewGuid().ToString("N") + ".conf");
        File.Copy(paths.ConfigFile, temporary);
        try
        {
            string app = Environment.ProcessPath ?? throw new InvalidOperationException("App-Pfad fehlt.");
            Dictionary<string, string> environment = new(EnvironmentForConfig())
            {
                ["RCLONE_PASSWORD_COMMAND"] = "\"" + app + "\" --supply-config-key",
                ["RCLONEWINLE_NEW_CONFIG_KEY"] = key
            };
            CommandResult result = await runner.RunAsync(enginePath,
                ["config", "encryption", "set", "--config", temporary], environment,
                timeout: TimeSpan.FromSeconds(45), cancellationToken: cancellationToken);
            if (result.ExitCode != 0) throw new InvalidOperationException("Rclone konnte die Konfiguration nicht verschlüsseln; die bisherige Datei bleibt erhalten.");
            using (var header = File.OpenText(temporary))
            {
                bool encrypted = false;
                for (int i = 0; i < 12 && header.ReadLine() is { } line; i++)
                    if (line.Trim() == "RCLONE_ENCRYPT_V0:") encrypted = true;
                if (!encrypted) throw new InvalidDataException("Rclone hat keine verschlüsselte Konfiguration erstellt.");
            }
            SavePassword(key);
            try { File.Move(temporary, paths.ConfigFile, overwrite: true); }
            catch { SavePassword(oldKey); throw; }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
