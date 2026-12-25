using System.Globalization;

namespace RcloneWinLE.Core;

// ANCHOR BACKUP_SCHEDULE: naming, retention and reminder rules of manual backups.
// There are no automatic backups.
public static class BackupSchedule
{
    public const int Keep = 3;
    public const int MaxReminderStarts = 999;
    private const string Prefix = "rcloneWinLE-backup-";
    private const string Extension = ".zip";
    private const string Stamp = "yyyyMMdd-HHmmss";

    public static string FileName(DateTime time) => Prefix + time.ToString(Stamp, CultureInfo.InvariantCulture) + Extension;

    // Only exactly this naming pattern counts. Renamed or foreign files are never listed or deleted.
    public static IReadOnlyList<(string Path, DateTime Time)> List(string directory)
    {
        if (!Directory.Exists(directory)) return [];
        List<(string Path, DateTime Time)> result = [];
        foreach (string file in Directory.EnumerateFiles(directory, Prefix + "*" + Extension, SearchOption.TopDirectoryOnly))
        {
            string name = System.IO.Path.GetFileName(file);
            if (name.Length == Prefix.Length + Stamp.Length + Extension.Length &&
                name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) &&
                DateTime.TryParseExact(name.AsSpan(Prefix.Length, Stamp.Length), Stamp, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTime time))
                result.Add((file, time));
        }
        return result.OrderByDescending(x => x.Time).ToArray();
    }

    public static void Prune(string directory, int keep = Keep)
    {
        foreach (var backup in List(directory).Skip(Math.Max(1, keep))) File.Delete(backup.Path);
    }

    public static bool IsReminderDue(int startsSinceBackup, int interval) =>
        interval > 0 && startsSinceBackup > 0 && startsSinceBackup % interval == 0;
}
