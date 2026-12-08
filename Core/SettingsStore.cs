using System.Text.Json;
using System.Text.Json.Serialization;

namespace RcloneWinLE.Core;

public sealed class SettingsStore(string path, Func<string>? newBackupDirectory = null)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public AppSettings Load()
    {
        if (!File.Exists(path)) return new AppSettings();
        return Deserialize(File.ReadAllBytes(path));
    }

    // SSOT-SETTINGS-SERIALIZATION: disk and portable archives use the same schema and validation.
    public static AppSettings Deserialize(byte[] data)
    {
        AppSettings settings = JsonSerializer.Deserialize<AppSettings>(data, Options)
            ?? throw new InvalidDataException(L.Text("TheSettingsFileIsEmptyOrInvalid"));
        if (settings.Mappings is not null && settings.DefaultCacheDirectory is not null)
            foreach (var mapping in settings.Mappings)
                if (mapping is not null) mapping.CentralCacheDirectory = settings.DefaultCacheDirectory;
        Validate(settings);
        return settings;
    }

    public static byte[] Serialize(AppSettings settings)
    {
        Validate(settings);
        return JsonSerializer.SerializeToUtf8Bytes(settings, Options);
    }

    public void Save(AppSettings settings)
    {
        byte[] data = Serialize(settings);
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        string temporary = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(fullPath))
            {
                if (newBackupDirectory is not null)
                {
                    File.Copy(fullPath, Path.Combine(newBackupDirectory(), Path.GetFileName(fullPath)), overwrite: true);
                    File.Replace(temporary, fullPath, null);
                }
                else File.Replace(temporary, fullPath, fullPath + ".bak");
            }
            else File.Move(temporary, fullPath);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static void Validate(AppSettings settings)
    {
        // SSOT-SETTINGS-SCHEMA: reject future/corrupt schemas; never silently reset user configuration.
        if (settings.SchemaVersion != AppSettings.CurrentSchemaVersion)
            throw new InvalidDataException(L.Text("UnsupportedSettingsFormat", settings.SchemaVersion));
        if (!PortableThemes.Core.ThemeCatalog.IsValidId(settings.VisualThemeId))
            throw new InvalidDataException(L.Text("VisualThemeInvalid"));
        if (!Enum.IsDefined(settings.Theme))
            throw new InvalidDataException(L.Text("ThemeInvalid"));
        if (settings.Mappings is null || settings.Mappings.Any(x => x is null))
            throw new InvalidDataException(L.Text("InvalidDriveList"));
        if (settings.Mappings.Select(x => x.Id).Distinct().Count() != settings.Mappings.Count)
            throw new InvalidDataException(L.Text("DuplicateDriveIdsInTheConfiguration"));
        foreach (DriveMapping mapping in settings.Mappings)
        {
            IReadOnlyList<string> errors = MappingValidation.Validate(mapping, settings.Mappings);
            if (errors.Count > 0) throw new InvalidDataException(string.Join(Environment.NewLine, errors));
        }
        ValidateStoragePath(settings.BackupDirectory, settings.Mappings, "BackupPathAbsolute", "BackupPathManagedDrive");
        ValidateStoragePath(settings.DefaultCacheDirectory, settings.Mappings, "TheFileCacheRequiresAnAbsoluteLocalFolder", "TheCacheMustNotResideOnAManaged");
    }

    private static void ValidateStoragePath(string value, List<DriveMapping> mappings, string absoluteKey, string managedKey)
    {
        if (value is null || (!string.IsNullOrWhiteSpace(value) && !Path.IsPathFullyQualified(value)))
            throw new InvalidDataException(L.Text(absoluteKey));
        if (!string.IsNullOrWhiteSpace(value) && mappings.Any(m =>
            Path.GetFullPath(value).StartsWith(m.MountPoint, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(L.Text(managedKey));
    }
}
