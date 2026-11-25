using System.Text.Json;
using System.Text.Json.Serialization;

namespace RcloneWinLE.Core;

public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public AppSettings Load()
    {
        if (!File.Exists(path)) return new AppSettings();
        AppSettings settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options)
            ?? throw new InvalidDataException("Die Einstellungsdatei ist leer oder ungültig.");
        Validate(settings);
        return settings;
    }

    public void Save(AppSettings settings)
    {
        Validate(settings);
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        string temporary = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, settings, Options);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(fullPath)) File.Replace(temporary, fullPath, fullPath + ".bak");
            else File.Move(temporary, fullPath);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void Validate(AppSettings settings)
    {
        // SSOT-SETTINGS-SCHEMA: reject future/corrupt schemas; never silently reset user configuration.
        if (settings.SchemaVersion != AppSettings.CurrentSchemaVersion)
            throw new InvalidDataException($"Nicht unterstütztes Einstellungsformat {settings.SchemaVersion}.");
        if (settings.Mappings is null || settings.Mappings.Any(x => x is null))
            throw new InvalidDataException("Ungültige Liste der Laufwerke.");
        if (settings.Mappings.Select(x => x.Id).Distinct().Count() != settings.Mappings.Count)
            throw new InvalidDataException("Doppelte Laufwerkskennungen in der Konfiguration.");
        foreach (DriveMapping mapping in settings.Mappings)
        {
            IReadOnlyList<string> errors = MappingValidation.Validate(mapping, settings.Mappings);
            if (errors.Count > 0) throw new InvalidDataException(string.Join(Environment.NewLine, errors));
        }
    }
}
