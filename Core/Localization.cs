using System.Globalization;
using System.Text.Json;

namespace RcloneWinLE.Core;

// SSOT-LOCALIZATION: language catalogs contain all application-owned display text.
// English is authoritative; missing or empty translations fall back per key.
public static class L
{
    private const string Fallback = "en";
    public const string Automatic = "auto";
    // Supported language codes, display-name keys and catalogs are defined only here.
    private static readonly (string Code, string NameKey)[] Supported =
        [("de", "LanguageGerman"), (Fallback, "LanguageEnglish")];
    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Catalogs =
        Supported.ToDictionary(item => item.Code, item => Load(item.Code), StringComparer.Ordinal);
    public static string Language { get; private set; } = Fallback;
    public static string NormalizeSelection(string? code) => code == Automatic ? Automatic :
        code is not null && Catalogs.ContainsKey(code) ? code : Fallback;
    public static string Resolve(string? code)
    {
        string selection = NormalizeSelection(code);
        if (selection != Automatic) return selection;
        string system = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return Catalogs.ContainsKey(system) ? system : Fallback;
    }
    public static event EventHandler? LanguageChanged;
    public static void Select(string? code)
    {
        string next = Resolve(code);
        if (next == Language) return;
        Language = next;
        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }
    public static IReadOnlyList<LanguageChoice> Choices() =>
        [new(Automatic, Text("LanguageAuto")), .. Supported.Select(item => new LanguageChoice(item.Code, Text(item.NameKey)))];
    public static string Text(string key, params object?[] args)
    {
        string value = Catalogs[Language].TryGetValue(key, out var translated) && !string.IsNullOrEmpty(translated)
            ? translated : Catalogs[Fallback].TryGetValue(key, out var fallback) ? fallback : key;
        return args.Length == 0 ? value : string.Format(CultureInfo.CurrentCulture, value, args);
    }
    private static IReadOnlyDictionary<string, string> Load(string code)
    {
        // The shipped JSON is the sole authoring source. The embedded copy guarantees fallback
        // if an external catalog is missing, incomplete or malformed.
        using var stream = typeof(L).Assembly.GetManifestResourceStream($"RcloneWinLE.Core.Languages.{code}.json");
        var result = stream is null ? new Dictionary<string, string>() :
            JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new Dictionary<string, string>();
        string file = Path.Combine(AppContext.BaseDirectory, "languages", code + ".json");
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(file)) is { } external)
                foreach (var pair in external) if (!string.IsNullOrEmpty(pair.Value)) result[pair.Key] = pair.Value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return result;
    }
}

public sealed record LanguageChoice(string Code, string DisplayName);
