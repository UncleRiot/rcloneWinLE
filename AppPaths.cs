using RcloneWinLE.Core;
using System.Security.AccessControl;
using System.Security.Principal;

namespace RcloneWinLE.Services;

public sealed class AppPaths
{
    // ANCHOR PORTABLE_PATHS: only cache and backup targets are user-configurable.
    public AppPaths(string? root = null) => Root = Path.GetFullPath(root ?? DataOverride ?? AppContext.BaseDirectory);
    // Set once at startup from --data, before any view or service exists.
    public static string? DataOverride { get; set; }
    public static bool ForeignData { get; set; } // --data only, not the pointer file
    public static string PointerDirectory { get; set; } = AppContext.BaseDirectory;
    public string Root { get; }
    public string SettingsDirectory => Path.Combine(Root, "Settings");
    public string SettingsFile => Path.Combine(SettingsDirectory, "settings.json");
    public string ConfigDirectory => Path.Combine(Root, "config");
    public string ConfigFile => Path.Combine(ConfigDirectory, "rclone.conf");
    public string SecretFile => Path.Combine(ConfigDirectory, "password.dpapi");
    public string EngineDirectory => Path.Combine(Root, "engines");
    public string LogDirectory => Path.Combine(Root, "logs");
    public string ThemeDirectory => Path.Combine(Root, "themes");
    public string DefaultCacheDirectory => Path.Combine(Root, "cache");
    public string DefaultBackupDirectory => Path.Combine(Root, "backups");
    public string ResolveCacheDirectory(string? value) => string.IsNullOrWhiteSpace(value) ? DefaultCacheDirectory : Path.GetFullPath(value);
    private string? _cacheDirectory;
    private string? _backupDirectory;
    public string CacheDirectory => _cacheDirectory ?? DefaultCacheDirectory;
    public string BackupDirectory => _backupDirectory ?? DefaultBackupDirectory;
    public static string NormalizeSelection(string value, string defaultPath)
    {
        value = value.Trim();
        return value.Length == 0 || value.Equals(defaultPath, StringComparison.OrdinalIgnoreCase) ? "" : value;
    }

    // ANCHOR STORAGE_VALIDATION: shared by the wizard and ordinary settings.
    public void ValidateStorage(AppSettings settings)
    {
        SettingsStore.Validate(settings);
        string cache = ResolveCacheDirectory(settings.DefaultCacheDirectory);
        if (!string.IsNullOrEmpty(settings.DefaultCacheDirectory))
        {
            string? root = Path.GetPathRoot(cache);
            if (root is null || new DriveInfo(root).DriveType != DriveType.Fixed)
                throw new InvalidDataException(L.Text("TheCacheRequiresALocalFixedDisk"));
        }
        string backup = ResolveBackupDirectory(settings.BackupDirectory);
        // A backup must be independent of the mounts, including the default relative locations.
        if (settings.Mappings.Any(mapping => cache.StartsWith(mapping.MountPoint, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(L.Text("TheCacheMustNotResideOnAManaged"));
        if (settings.Mappings.Any(mapping => backup.StartsWith(mapping.MountPoint, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(L.Text("BackupPathManagedDrive"));
    }

    public void SetStorageDirectories(AppSettings settings)
    {
        string cache = ResolveCacheDirectory(settings.DefaultCacheDirectory);
        string backup = ResolveBackupDirectory(settings.BackupDirectory);
        BindCacheRoot(settings);
        _cacheDirectory = cache; _backupDirectory = backup;
    }
    public void BindCacheRoot(AppSettings settings)
    {
        string cache = ResolveCacheDirectory(settings.DefaultCacheDirectory);
        foreach (var mapping in settings.Mappings) mapping.CentralCacheDirectory = cache;
        settings.BindCachePolicy();
    }
    // ANCHOR RCLONE_DEFAULT_LOCATIONS: override the engine's OS-default config and cache.
    public IReadOnlyDictionary<string, string> RcloneLocations() => new Dictionary<string, string>
    {
        ["RCLONE_CONFIG"] = ConfigFile,
        ["RCLONE_CACHE_DIR"] = CacheDirectory
    };
    // Engine probes must not try to decrypt the live configuration without a key.
    public IReadOnlyDictionary<string, string> EngineLocations() => new Dictionary<string, string>
    {
        ["RCLONE_CONFIG"] = Path.Combine(EngineDirectory, "probe.conf"),
        ["RCLONE_CACHE_DIR"] = CacheDirectory
    };
    public string LatestSettingsBackupDirectory()
    {
        string path = Path.Combine(BackupDirectory, "rcloneWinLE-settings-latest");
        ProtectDirectory(path);
        return path;
    }
    public string ResolveBackupDirectory(string? value) => string.IsNullOrWhiteSpace(value) ? DefaultBackupDirectory : Path.GetFullPath(value);
    public string NewBackupDirectory(string category)
    {
        string path = Path.Combine(BackupDirectory,
            "rcloneWinLE-" + category + "-" + Guid.NewGuid().ToString("N"));
        ProtectDirectory(path);
        return path;
    }
    public static string LegacyRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "rcloneWinLE");
    public string StartupSettingsFile => File.Exists(SettingsFile) || File.Exists(ConfigFile) ? SettingsFile : Path.Combine(LegacyRoot, "settings.json");

    public void Initialize(bool migrate = true)
    {
        // SECURITY-PRIVATE-DATA: restrict data subdirectories, not the installation directory itself.
        ProtectDirectory(SettingsDirectory);
        ProtectDirectory(ConfigDirectory);
        ProtectDirectory(EngineDirectory);
        ProtectDirectory(LogDirectory);
        if (migrate) MigrateLegacy();
        if (!File.Exists(ConfigFile)) File.WriteAllText(ConfigFile, L.Text("ConfigManagedComment"));
    }

    private void MigrateLegacy()
    {
        // ANCHOR LEGACY_MIGRATION: preserve original data; never overwrite an existing portable installation.
        if (!Directory.Exists(LegacyRoot)) return;
        bool sameRoot = Path.GetFullPath(LegacyRoot).TrimEnd(Path.DirectorySeparatorChar)
            .Equals(Root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
        if (sameRoot && !File.Exists(Path.Combine(LegacyRoot, "settings.json"))) return;
        string marker = Path.Combine(SettingsDirectory, "migration-complete");
        string pending = Path.Combine(SettingsDirectory, "migration-pending");
        if (File.Exists(marker) || (!File.Exists(pending) && (File.Exists(SettingsFile) || (!sameRoot && File.Exists(ConfigFile))))) return;
        // Retry incomplete copies without replacing existing destination files. Settings are published last.
        void CopyFile(string source, string target)
        {
            if (!File.Exists(source) || File.Exists(target)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string temporary = target + ".migration-" + Guid.NewGuid().ToString("N");
            try { File.Copy(source, temporary); File.Move(temporary, target); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        void CopyDirectory(string source, string target)
        {
            if (!Directory.Exists(source) || Path.GetFullPath(source).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return;
            Directory.CreateDirectory(target);
            foreach (string file in Directory.EnumerateFiles(source)) CopyFile(file, Path.Combine(target, Path.GetFileName(file)));
            foreach (string child in Directory.EnumerateDirectories(source))
            {
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
                CopyDirectory(child, Path.Combine(target, Path.GetFileName(child)));
            }
        }
        // Copy into private destinations; a marker distinguishes a partially migrated installation.
        File.WriteAllText(pending, string.Empty);
        CopyDirectory(Path.Combine(LegacyRoot, "engines"), EngineDirectory);
        CopyDirectory(Path.Combine(LegacyRoot, "logs"), LogDirectory);
        if (Directory.Exists(Path.Combine(LegacyRoot, "config", "backups")) ||
            Directory.Exists(Path.Combine(LegacyRoot, "settings-backups")) || Directory.Exists(Path.Combine(LegacyRoot, "mapping-history")))
        {
            ProtectDirectory(DefaultBackupDirectory);
            CopyDirectory(Path.Combine(LegacyRoot, "config", "backups"), Path.Combine(DefaultBackupDirectory, "legacy-config"));
            CopyDirectory(Path.Combine(LegacyRoot, "settings-backups"), Path.Combine(DefaultBackupDirectory, "legacy-settings"));
            CopyDirectory(Path.Combine(LegacyRoot, "mapping-history"), Path.Combine(DefaultBackupDirectory, "legacy-mappings"));
        }
        if (File.Exists(Path.Combine(LegacyRoot, "settings.json.bak")) ||
            File.Exists(Path.Combine(LegacyRoot, "config", "rclone.conf.before-import")) ||
            File.Exists(Path.Combine(LegacyRoot, "config", "password.dpapi.bak")))
        {
            string old = Path.Combine(DefaultBackupDirectory, "legacy-history");
            ProtectDirectory(old);
            CopyFile(Path.Combine(LegacyRoot, "settings.json.bak"), Path.Combine(old, "settings.json.bak"));
            CopyFile(Path.Combine(LegacyRoot, "config", "rclone.conf.before-import"), Path.Combine(old, "rclone.conf.before-import"));
            CopyFile(Path.Combine(LegacyRoot, "config", "password.dpapi.bak"), Path.Combine(old, "password.dpapi.bak"));
        }
        foreach (string name in new[] { "rclone.conf", "password.dpapi" })
            CopyFile(Path.Combine(LegacyRoot, "config", name), Path.Combine(ConfigDirectory, name));
        CopyFile(Path.Combine(LegacyRoot, "settings.json"), SettingsFile);
        File.Move(pending, marker, overwrite: true);
    }

    // ANCHOR FOREIGN_DATA_BACKUP: a --data build may change the format; keep the last five states.
    public void BackupBeforeForeignAccess(int keep = 5)
    {
        string target = NewBackupDirectory("data");
        foreach (string file in new[] { SettingsFile, ConfigFile, SecretFile })
            if (File.Exists(file)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        foreach (var old in new DirectoryInfo(BackupDirectory).GetDirectories("rcloneWinLE-data-*")
                     .OrderByDescending(x => x.CreationTimeUtc).Skip(keep))
            old.Delete(recursive: true);
    }

    public static void ProtectDirectory(string path)
    {
        // SECURITY-PRIVATE-DATA: set only the DACL; changing ownership is unnecessary
        // and can require additional Windows rights. Never continue without the private ACL.
        try
        {
            var directory = Directory.CreateDirectory(path);
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(L.Text("StorageReparsePoint"));
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            SecurityIdentifier user = identity.User ?? throw new InvalidOperationException(L.Text("WindowsUserIdentityIsMissing"));
            DirectorySecurity acl = new();
            acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            directory.SetAccessControl(acl);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new IOException(L.Text("StorageAccessProtectionFailed", path, ex.Message), ex);
        }
    }
}
