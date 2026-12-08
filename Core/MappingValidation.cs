using System.Text.RegularExpressions;

namespace RcloneWinLE.Core;

public static partial class MappingValidation
{
    // SSOT-REMOTE-SCOPE: Only OneDrive and crypt chains ending in OneDrive may be mounted.
    public static bool IsOneDrive(RemoteInfo remote, IReadOnlyList<RemoteInfo> remotes) =>
        string.Equals(ResolveBackend(remote, remotes), "onedrive", StringComparison.OrdinalIgnoreCase);

    public static string? ResolveBackend(RemoteInfo remote, IReadOnlyList<RemoteInfo> remotes)
    {
        HashSet<string> visited = new(StringComparer.Ordinal);
        RemoteInfo? current = remote;
        while (current is not null && visited.Add(current.Name))
        {
            if (!current.IsCrypt) return current.Type;
            if (string.IsNullOrWhiteSpace(current.Target)) return null;
            int separator = current.Target.IndexOf(':');
            if (separator <= 0) return null;
            string parent = current.Target[..separator];
            current = remotes.FirstOrDefault(x => x.Name == parent);
        }
        return null;
    }

    public static IReadOnlyList<string> Validate(DriveMapping mapping, IEnumerable<DriveMapping> mappings,
        IReadOnlyList<RemoteInfo>? remotes = null)
    {
        List<string> errors = [];
        // JSON can explicitly contain null even for non-nullable properties. Reject it before use.
        if (mapping.Name is null || mapping.DriveLetter is null || mapping.RemoteName is null ||
            mapping.RemotePath is null || mapping.CacheDirectory is null)
            return [L.Text("TheDriveConfigurationContainsMissingTextValues")];
        if (mapping.Id == Guid.Empty) errors.Add(L.Text("TheDriveIdIsMissing"));
        if (string.IsNullOrWhiteSpace(mapping.Name) || mapping.Name.Length > 64 || mapping.Name.Any(char.IsControl))
            errors.Add(L.Text("TheDisplayNameMustContain164Characters"));
        if (!DriveLetterRegex().IsMatch(mapping.DriveLetter)) errors.Add(L.Text("SelectADriveLetterFromAToZ"));
        if (mappings.Any(x => x.Id != mapping.Id && string.Equals(x.DriveLetter, mapping.DriveLetter, StringComparison.OrdinalIgnoreCase)))
            errors.Add(L.Text("ThisDriveLetterIsAlreadyAssignedToAnother"));
        if (!RemoteNameRegex().IsMatch(mapping.RemoteName)) errors.Add(L.Text("SelectAValidOnedriveOrCryptRemote"));
        if (mapping.RemotePath.Any(char.IsControl) || DriveMapping.NormalizeRemotePath(mapping.RemotePath).Split('/').Any(x => x is "." or ".."))
            errors.Add(L.Text("TheCloudPathMustNotContainControlCharacters"));
        if (!Enum.IsDefined(mapping.CacheMode)) errors.Add(L.Text("TheCacheModeIsInvalid"));
        if (mapping.CacheMode != VfsCacheMode.Off)
        {
            if (!string.IsNullOrEmpty(mapping.CacheDirectory) && !Path.IsPathFullyQualified(mapping.CacheDirectory))
                errors.Add(L.Text("TheFileCacheRequiresAnAbsoluteLocalFolder"));
            if (mapping.CacheMaxSizeGiB < 1 || mapping.CacheMaxSizeGiB > 1_048_576) errors.Add(L.Text("CacheSize1To1048576Gib"));
            if (mapping.CacheMaxAgeHours < 1 || mapping.CacheMaxAgeHours > 87600) errors.Add(L.Text("CacheAge1To87600Hours"));
            // Cached data must never live on one of the mounts managed by this app.
            foreach (DriveMapping item in mappings.Append(mapping))
                if (item.DriveLetter is not null && mapping.CacheDirectory.StartsWith(item.DriveLetter + ":", StringComparison.OrdinalIgnoreCase))
                { errors.Add(L.Text("TheCacheMustNotResideOnAManaged")); break; }
            if (mapping.CacheDirectory.Replace('/', '\\').StartsWith(@"\\", StringComparison.Ordinal))
                errors.Add(L.Text("SelectALocalDiskForTheCache"));
        }
        if (remotes is not null)
        {
            RemoteInfo? remote = remotes.FirstOrDefault(x => x.Name == mapping.RemoteName);
            if (remote is null || !IsOneDrive(remote, remotes)) errors.Add(L.Text("TheSelectedRemoteMustPointToOnedriveOr"));
        }
        return errors;
    }

    [GeneratedRegex("^[A-Za-z]$", RegexOptions.CultureInvariant)]
    private static partial Regex DriveLetterRegex();
    [GeneratedRegex("^[\\p{L}\\p{N}_][\\p{L}\\p{N}_. -]*$", RegexOptions.CultureInvariant)]
    private static partial Regex RemoteNameRegex();
}
