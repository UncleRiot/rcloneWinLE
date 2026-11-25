using System.Globalization;

namespace RcloneWinLE.Core;

/// <summary>
/// Adapted for CLI/WPF from Rclone UI 3.7.7 lib/rclone/api.ts and lib/rclone/mount.ts (Apache-2.0).
/// Modified 2026-11-18: no RC API, explicit drive letters, isolated VFS directories.
/// </summary>
public static class MountArguments
{
    public static IReadOnlyList<string> Build(DriveMapping mapping, string configPath, string logPath)
    {
        IReadOnlyList<string> errors = MappingValidation.Validate(mapping, []);
        if (errors.Count != 0) throw new ArgumentException(string.Join(Environment.NewLine, errors), nameof(mapping));
        // SSOT-MOUNT-OPTIONS: Only this builder owns mount options. Never use a shell or arbitrary flags.
        List<string> args = ["mount", mapping.RemoteSource, mapping.MountPoint, "--config", configPath,
            "--ask-password=false", "--volname", VolumeName(mapping),
            "--vfs-cache-mode", mapping.CacheMode.ToString().ToLowerInvariant(),
            "--log-file", logPath, "--log-level", "INFO", "--use-json-log",
            "--log-file-max-size", "2M", "--log-file-max-backups", "2",
            "--log-file-max-age", "7d", "--dir-cache-time", "5m", "--poll-interval", "1m"];
        if (mapping.NetworkMode) args.Add("--network-mode");
        // No --rc/--rc-web-gui and no --no-console: hidden console is required for graceful Ctrl+C.
        if (mapping.ReadOnly) args.Add("--read-only");
        if (mapping.CacheMode != VfsCacheMode.Off)
        {
            args.AddRange(["--cache-dir", mapping.EffectiveCacheDirectory,
                "--vfs-cache-max-size", mapping.CacheMaxSizeGiB.ToString(CultureInfo.InvariantCulture) + "G",
                "--vfs-cache-max-age", mapping.CacheMaxAgeHours.ToString(CultureInfo.InvariantCulture) + "h",
                "--vfs-write-back", "5s"]);
        }
        return args;
    }

    // SSOT-MOUNT-PRESENTATION: local disk uses the user's existing display name.
    // Network mounts need a unique UNC identity. No duplicate display-name state.
    public static string VolumeName(DriveMapping mapping) => mapping.NetworkMode
        ? NetworkShareName(mapping)
        : VolumeLabel(mapping);

    public static string VolumeLabel(DriveMapping mapping) =>
        new(mapping.Name.Take(32).Select(c => c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' ? '_' : c).ToArray());

    public static string NetworkShareName(DriveMapping mapping)
    {
        string label = new(mapping.Name.Take(30).Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        return @"\\rcloneWinLE\" + label + "-" + mapping.Id.ToString("N");
    }
}
