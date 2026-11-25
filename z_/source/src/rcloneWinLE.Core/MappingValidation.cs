using System.Text.RegularExpressions;

namespace RcloneWinLE.Core;

public static partial class MappingValidation
{
    // SSOT-REMOTE-SCOPE: Only OneDrive and crypt chains ending in OneDrive may be mounted.
    public static bool IsOneDrive(RemoteInfo remote, IReadOnlyList<RemoteInfo> remotes)
    {
        HashSet<string> visited = new(StringComparer.Ordinal);
        RemoteInfo? current = remote;
        while (current is not null && visited.Add(current.Name))
        {
            if (current.Type.Equals("onedrive", StringComparison.OrdinalIgnoreCase)) return true;
            if (!current.IsCrypt || string.IsNullOrWhiteSpace(current.Target)) return false;
            int separator = current.Target.IndexOf(':');
            if (separator <= 0) return false;
            string parent = current.Target[..separator];
            current = remotes.FirstOrDefault(x => x.Name == parent);
        }
        return false;
    }

    public static IReadOnlyList<string> Validate(DriveMapping mapping, IEnumerable<DriveMapping> mappings,
        IReadOnlyList<RemoteInfo>? remotes = null)
    {
        List<string> errors = [];
        // JSON can explicitly contain null even for non-nullable properties. Reject it before use.
        if (mapping.Name is null || mapping.DriveLetter is null || mapping.RemoteName is null ||
            mapping.RemotePath is null || mapping.CacheDirectory is null)
            return ["Die Laufwerkskonfiguration enthält fehlende Textwerte."];
        if (mapping.Id == Guid.Empty) errors.Add("Die Laufwerkskennung fehlt.");
        if (string.IsNullOrWhiteSpace(mapping.Name) || mapping.Name.Length > 64 || mapping.Name.Any(char.IsControl))
            errors.Add("Der Anzeigename muss 1–64 Zeichen ohne Steuerzeichen enthalten.");
        if (!DriveLetterRegex().IsMatch(mapping.DriveLetter)) errors.Add("Bitte einen Laufwerksbuchstaben von A bis Z wählen.");
        if (mappings.Any(x => x.Id != mapping.Id && string.Equals(x.DriveLetter, mapping.DriveLetter, StringComparison.OrdinalIgnoreCase)))
            errors.Add("Dieser Laufwerksbuchstabe ist bereits einem anderen Mapping zugeordnet.");
        if (!RemoteNameRegex().IsMatch(mapping.RemoteName)) errors.Add("Bitte ein gültiges OneDrive- oder Crypt-Remote wählen.");
        if (mapping.RemotePath.Any(char.IsControl) || DriveMapping.NormalizeRemotePath(mapping.RemotePath).Split('/').Any(x => x is "." or ".."))
            errors.Add("Der Cloud-Pfad darf keine Steuerzeichen oder relativen . / .. Segmente enthalten.");
        if (!Enum.IsDefined(mapping.CacheMode)) errors.Add("Der Cache-Modus ist ungültig.");
        if (mapping.CacheMode != VfsCacheMode.Off)
        {
            if (string.IsNullOrWhiteSpace(mapping.CacheDirectory) || !Path.IsPathFullyQualified(mapping.CacheDirectory))
                errors.Add("Für den Dateicache ist ein absoluter lokaler Ordner erforderlich.");
            if (mapping.CacheMaxSizeGiB < 1 || mapping.CacheMaxSizeGiB > 1_048_576) errors.Add("Cache-Größe: 1 bis 1.048.576 GiB.");
            if (mapping.CacheMaxAgeHours < 1 || mapping.CacheMaxAgeHours > 87600) errors.Add("Cache-Alter: 1 bis 87.600 Stunden.");
            // Cached data must never live on one of the mounts managed by this app.
            foreach (DriveMapping item in mappings.Append(mapping))
                if (item.DriveLetter is not null && mapping.CacheDirectory.StartsWith(item.DriveLetter + ":", StringComparison.OrdinalIgnoreCase))
                { errors.Add("Der Cache darf nicht auf einem verwalteten Cloud-Laufwerk liegen."); break; }
            if (mapping.CacheDirectory.Replace('/', '\\').StartsWith(@"\\", StringComparison.Ordinal))
                errors.Add("Für den Cache bitte einen lokalen Datenträger wählen.");
        }
        if (remotes is not null)
        {
            RemoteInfo? remote = remotes.FirstOrDefault(x => x.Name == mapping.RemoteName);
            if (remote is null || !IsOneDrive(remote, remotes)) errors.Add("Das gewählte Remote muss auf OneDrive oder auf Crypt über OneDrive zeigen.");
        }
        return errors;
    }

    [GeneratedRegex("^[A-Za-z]$", RegexOptions.CultureInvariant)]
    private static partial Regex DriveLetterRegex();
    [GeneratedRegex("^[\\p{L}\\p{N}_][\\p{L}\\p{N}_. -]*$", RegexOptions.CultureInvariant)]
    private static partial Regex RemoteNameRegex();
}
