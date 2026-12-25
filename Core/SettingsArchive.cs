using System.Security.Cryptography;
using ICSharpCode.SharpZipLib.Zip;
using PortableThemes.Core;

namespace RcloneWinLE.Core;

// ANCHOR PORTABLE_SETTINGS_FORMAT: settings.json is authoritative; account material is
// an optional pair (rclone.conf and its portable key); the selected imported theme
// may accompany the settings as validated JSON. No engine binaries, caches or logs.
public sealed record PortableSettings(AppSettings Settings, byte[]? Config, byte[]? Key, byte[]? ThemePreset = null) : IDisposable
{
    // Imported themes other than the selected one, keyed by theme ID.
    public IReadOnlyDictionary<string, byte[]> OtherThemes { get; init; } = new Dictionary<string, byte[]>();

    public byte[]? TransferLog { get; init; }

    public void Dispose()
    {
        if (Config is not null) CryptographicOperations.ZeroMemory(Config);
        if (Key is not null) CryptographicOperations.ZeroMemory(Key);
    }
}

public static class SettingsArchive
{
    private const string SettingsName = "settings.json";
    private const string ConfigName = "rclone.conf";
    private const string KeyName = "config.key";
    private const string ThemeName = "theme.json";
    private const string ThemePrefix = "themes/";
    private const string LogName = RcloneWinLE.Core.TransferLog.FileName;
    public const int MaxOtherThemes = 40;
    private const int MaxEntry = 8 * 1024 * 1024;
    private const int MaxArchive = 25 * 1024 * 1024;

    // SECURITY-PORTABLE-KEY: credentials never enter an unencrypted archive or argv.
    // AES-256 is the standard WinZip AES format; reject legacy ZipCrypto on import.
    public static void Write(string destination, PortableSettings data, string? password)
    {
        if ((data.Config is null) != (data.Key is null) ||
            (data.Config is not null && string.IsNullOrEmpty(password)))
            throw new InvalidDataException(L.Text("ArchiveCredentialsRequirePassword"));
        ValidateTheme(data.Settings, data.ThemePreset);
        if (data.OtherThemes.Count > MaxOtherThemes) throw new InvalidDataException(L.Text("ArchiveInvalid"));
        foreach (var theme in data.OtherThemes) ValidateOtherTheme(theme.Key, theme.Value);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipOutputStream(file))
            {
                if (!string.IsNullOrEmpty(password)) zip.Password = password;
                void Add(string name, byte[] bytes)
                {
                    if (bytes.Length > MaxEntry) throw new InvalidDataException(L.Text("ArchiveInvalid"));
                    var entry = new ZipEntry(name) { Size = bytes.Length, AESKeySize = string.IsNullOrEmpty(password) ? 0 : 256 };
                    zip.PutNextEntry(entry);
                    zip.Write(bytes, 0, bytes.Length);
                    zip.CloseEntry();
                }
                Add(SettingsName, SettingsStore.Serialize(data.Settings));
                if (data.Config is not null && data.Key is not null)
                {
                    Add(ConfigName, data.Config);
                    Add(KeyName, data.Key);
                }
                if (data.ThemePreset is not null) Add(ThemeName, data.ThemePreset);
                foreach (var theme in data.OtherThemes) Add(ThemePrefix + theme.Key + ".json", theme.Value);
                if (data.TransferLog is not null) Add(LogName, data.TransferLog);
                zip.Finish();
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void ValidateTheme(AppSettings settings, byte[]? preset)
    {
        if (preset is null) return;
        try
        {
            if (!ThemeCatalog.IsValidId(settings.VisualThemeId) ||
                settings.VisualThemeId.Equals(ThemeCatalog.DefaultId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            _ = ThemeDefinition.Parse(preset, settings.VisualThemeId);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or ArgumentException)
        {
            throw new InvalidDataException(L.Text("VisualThemeInvalid"), ex);
        }
    }

    private static void ValidateOtherTheme(string id, byte[] data)
    {
        try
        {
            if (!ThemeCatalog.IsValidId(id) || data.Length > ThemeCatalog.MaxFileBytes) throw new InvalidDataException();
            _ = ThemeDefinition.Parse(data, id);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or ArgumentException)
        {
            throw new InvalidDataException(L.Text("VisualThemeInvalid"), ex);
        }
    }

    private static string? OtherThemeId(string entryName) =>
        entryName.StartsWith(ThemePrefix, StringComparison.Ordinal) && entryName.EndsWith(".json", StringComparison.Ordinal) &&
        ThemeCatalog.IsValidId(entryName[ThemePrefix.Length..^5]) ? entryName[ThemePrefix.Length..^5] : null;

    public static PortableSettings Read(string source, string? password)
    {
        using var file = File.OpenRead(source);
        if (file.Length > MaxArchive) throw new InvalidDataException(L.Text("ArchiveInvalid"));
        using var zip = new ZipFile(file);
        if (!string.IsNullOrEmpty(password)) zip.Password = password;
        Dictionary<string, byte[]> entries = new(StringComparer.Ordinal);
        HashSet<string> names = new(StringComparer.Ordinal);
        try
        {
            if (zip.Count is < 1 or > 5 + MaxOtherThemes) throw new InvalidDataException(L.Text("ArchiveInvalid"));
            foreach (ZipEntry entry in zip)
            {
                if (!entry.IsFile || (entry.Name is not (SettingsName or ConfigName or KeyName or ThemeName or LogName) &&
                    OtherThemeId(entry.Name) is null) ||
                    !names.Add(entry.Name) || entry.Size < 0 || entry.Size > MaxEntry ||
                    (entry.IsCrypted && entry.AESKeySize != 256) ||
                    ((entry.Name is ConfigName or KeyName) && !entry.IsCrypted) ||
                    (entry.Name == ThemeName && entry.Size > ThemeCatalog.MaxFileBytes))
                    throw new InvalidDataException(L.Text("ArchiveInvalid"));
                using var input = zip.GetInputStream(entry);
                using var buffer = new MemoryStream();
                byte[] block = new byte[8192];
                try
                {
                    int read;
                    while ((read = input.Read(block, 0, block.Length)) != 0)
                    {
                        if (buffer.Length + read > MaxEntry) throw new InvalidDataException(L.Text("ArchiveInvalid"));
                        buffer.Write(block, 0, read);
                    }
                    if (buffer.Length != entry.Size) throw new InvalidDataException(L.Text("ArchiveInvalid"));
                    entries.Add(entry.Name, buffer.ToArray());
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(block);
                    CryptographicOperations.ZeroMemory(buffer.GetBuffer());
                }
            }
            if (!entries.TryGetValue(SettingsName, out var settings) ||
                entries.ContainsKey(ConfigName) != entries.ContainsKey(KeyName))
                throw new InvalidDataException(L.Text("ArchiveInvalid"));
            // Verify CRC/authentication before any settings or credentials are installed.
            if (!zip.TestArchive(true)) throw new InvalidDataException(L.Text("ArchiveInvalid"));
            var appSettings = SettingsStore.Deserialize(settings);
            byte[]? theme = entries.GetValueOrDefault(ThemeName);
            ValidateTheme(appSettings, theme);
            Dictionary<string, byte[]> others = new(StringComparer.OrdinalIgnoreCase);
            foreach (string name in entries.Keys.ToArray())
            {
                if (OtherThemeId(name) is not string id) continue;
                ValidateOtherTheme(id, entries[name]);
                others.Add(id, entries[name]);
                entries.Remove(name);
            }
            var result = new PortableSettings(appSettings, entries.GetValueOrDefault(ConfigName), entries.GetValueOrDefault(KeyName), theme)
            { OtherThemes = others, TransferLog = entries.GetValueOrDefault(LogName) };
            entries.Remove(ConfigName); entries.Remove(KeyName); entries.Remove(ThemeName); entries.Remove(LogName);
            return result;
        }
        catch (ZipException) { throw new InvalidDataException(L.Text("ArchivePasswordOrInvalid")); }
        finally { foreach (var bytes in entries.Values) CryptographicOperations.ZeroMemory(bytes); }
    }
}
