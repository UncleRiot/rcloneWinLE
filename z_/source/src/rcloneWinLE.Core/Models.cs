using System.Text.Json.Serialization;

namespace RcloneWinLE.Core;

public enum VfsCacheMode { Off, Minimal, Writes, Full }

/// <summary>SSOT-MAPPING: Credentials and crypt parameters live only in rclone.conf.</summary>
public sealed class DriveMapping
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "OneDrive";
    public string DriveLetter { get; set; } = "O";
    public string RemoteName { get; set; } = "";
    public string RemotePath { get; set; } = "";
    public VfsCacheMode CacheMode { get; set; } = VfsCacheMode.Off;
    public string CacheDirectory { get; set; } = "";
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
    public override string ToString() => IsCrypt ? $"{Name} (Crypt)" : Name;
}

public sealed record FolderEntry(string Name, string Path);

public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 1;
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    public bool CloseToTray { get; set; } = true;
    public List<DriveMapping> Mappings { get; set; } = [];
}
