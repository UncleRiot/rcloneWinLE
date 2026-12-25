using System.Text.Json.Serialization;

namespace RcloneWinLE.Core;

public enum VfsCacheMode { Off, Minimal, Writes, Full }

// ANCHOR THEME_PREFERENCE: portable setting, independent of WPF and the current OS theme.
public enum AppTheme { Auto, Light, Dark }

/// <summary>SSOT-MAPPING: Credentials and crypt parameters live only in rclone.conf.</summary>
public sealed class DriveMapping
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "OneDrive";
    public string DriveLetter { get; set; } = "O";
    public string RemoteName { get; set; } = "";
    public string RemotePath { get; set; } = "";
    public VfsCacheMode CacheMode { get; set; } = VfsCacheMode.Off;
    // ANCHOR CENTRAL_CACHE_ROOT: the old JSON field is only a recovery/migration marker.
    // Normal mappings inherit the central path at runtime; it is not saved twice.
    [JsonPropertyName("CacheDirectory"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string? LegacyCacheDirectory { get; set; }
    [JsonIgnore] public string CentralCacheDirectory { get; set; } = "";
    [JsonIgnore] public string CacheDirectory
    {
        get => string.IsNullOrWhiteSpace(LegacyCacheDirectory) ? CentralCacheDirectory : LegacyCacheDirectory;
        set => LegacyCacheDirectory = value;
    }
    public int CacheMaxSizeGiB { get; set; } = 10;
    public int CacheMaxAgeHours { get; set; } = 24;
    public bool AutoConnect { get; set; }
    // SSOT-MOUNT-PRESENTATION: fixed disk is the default; network mode is an explicit fallback.
    public bool NetworkMode { get; set; }
    public bool ReadOnly { get; set; }
    public bool AutoReconnect { get; set; } = true;

    [JsonIgnore] public string RemoteSource => RemoteName + ":" + NormalizeRemotePath(RemotePath);
    [JsonIgnore] public string MountPoint => DriveLetter.ToUpperInvariant() + ":";
    [JsonIgnore] public string EffectiveCacheDirectory => Path.Combine(CacheDirectory, Id.ToString("N"));
    public DriveMapping Copy() => (DriveMapping)MemberwiseClone();
    public static string NormalizeRemotePath(string path) => path.Replace('\\', '/').Trim('/');
}

public sealed record RemoteInfo(string Name, string Type, string? Target = null)
{
    public bool IsCrypt => string.Equals(Type, "crypt", StringComparison.OrdinalIgnoreCase);
    public bool SignInExpired { get; init; }
    public override string ToString() => IsCrypt ? L.Text("CryptRemoteDisplay", Name) : Name;
}

public sealed record FolderEntry(string Name, string Path);

public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 1;
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string Language { get; set; } = L.Automatic;
    public AppTheme Theme { get; set; } = AppTheme.Auto;
    // ANCHOR VISUAL_THEME_SETTINGS: only the selected preset ID and motion preference are persisted.
    public string VisualThemeId { get; set; } = PortableThemes.Core.ThemeCatalog.DefaultId;
    public bool VisualThemeReducedMotion { get; set; }
    // ANCHOR BACKUP_LOCATION: empty means the portable default.
    public string BackupDirectory { get; set; } = "";
    // ANCHOR BACKUP_SCHEDULE: remind on every n-th start without a backup; 0 disables.
    public int BackupReminderStarts { get; set; } = 20;
    public int StartsSinceBackup { get; set; }
    public string DefaultCacheDirectory { get; set; } = "";
    public bool AutoCheckForUpdates { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    public bool CloseToTray { get; set; } = true;
    // ANCHOR GLOBAL_CACHE: one cache policy for all drives. Uploads are always cached,
    // so that they resume; limits and download caching are configurable. 0 = not yet set.
    public int CacheMaxSizeGiB { get; set; } // -1 = unlimited
    public int CacheMaxAgeHours { get; set; }
    // ANCHOR DOWNLOAD_CACHE: "Full" keeps read files too; off leaves only the upload buffer.
    public bool DownloadCache { get; set; } = true;
    public bool MountNotifications { get; set; } = true;
    public string AutostartDeclinedPath { get; set; } = "";
    public List<DriveMapping> Mappings { get; set; } = [];

    public void BindCachePolicy()
    {
        if (Mappings is null) return;
        var drives = Mappings.Where(m => m is not null).ToArray();
        // Settings from before the global limits keep the most generous drive value.
        if (CacheMaxSizeGiB == 0) CacheMaxSizeGiB = drives.Select(m => m.CacheMaxSizeGiB).DefaultIfEmpty(10).Max();
        if (CacheMaxAgeHours == 0) CacheMaxAgeHours = drives.Select(m => m.CacheMaxAgeHours).DefaultIfEmpty(24).Max();
        foreach (var mapping in drives) ApplyCachePolicy(mapping);
    }

    public void ApplyCachePolicy(DriveMapping mapping)
    {
        mapping.CacheMode = DownloadCache ? VfsCacheMode.Full : VfsCacheMode.Writes;
        mapping.CacheMaxSizeGiB = CacheMaxSizeGiB == 0 ? 10 : CacheMaxSizeGiB;
        mapping.CacheMaxAgeHours = CacheMaxAgeHours == 0 ? 24 : CacheMaxAgeHours;
    }
}
