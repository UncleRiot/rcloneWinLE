using System.Text.Json;

namespace RcloneWinLE.Core;

// ANCHOR CENTRAL_CACHE_MIGRATION: offline, fail closed. Rclone v1.76.0 stores
// Dirty in each vfsMeta item. A missing/unreadable pair is not proof of cleanliness.
// Source data is retained; copying is only permitted for a proven clean cache.
public static class CentralCacheMigration
{
    public static bool SamePath(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    public static bool ContainsData(string directory)
    {
        ValidateLocation(directory);
        return Exists(directory) && EnumerateFiles(directory).Any();
    }

    public static bool IsClean(string directory)
    {
        ValidateLocation(directory);
        if (!Exists(directory)) return true;
        string data = Path.Combine(directory, "vfs");
        string meta = Path.Combine(directory, "vfsMeta");
        foreach (string file in EnumerateFiles(directory))
        {
            if (IsInside(file, data))
            {
                string counterpart = Path.Combine(meta, Path.GetRelativePath(data, file));
                if (!Exists(counterpart) || (File.GetAttributes(counterpart) & FileAttributes.Directory) != 0) return false;
            }
            else if (IsInside(file, meta))
            {
                string counterpart = Path.Combine(data, Path.GetRelativePath(meta, file));
                if (!Exists(counterpart) || (File.GetAttributes(counterpart) & FileAttributes.Directory) != 0) return false;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var doc = JsonDocument.Parse(stream);
                if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                    !doc.RootElement.TryGetProperty("Dirty", out var dirty) || dirty.ValueKind != JsonValueKind.False)
                    return false;
            }
            else return false; // Unknown cache layout; keep it intact.
        }
        return true;
    }

    public static void CopyCleanCache(string source, string destination, Action<string> createPrivateDirectory, CancellationToken ct)
    {
        if (SamePath(source, destination)) return;
        if (IsInside(source, destination) || IsInside(destination, source))
            throw new IOException(L.Text("CacheMigrationConflict", destination));
        if (!IsClean(source)) throw new IOException(L.Text("CacheMigrationPending", source));
        ValidateLocation(destination);
        // Do not merge two cache histories or overwrite a pre-existing directory.
        // The original clean cache remains available, even if a clean destination already exists.
        if (Exists(destination))
        {
            if (!IsClean(destination)) throw new IOException(L.Text("CacheMigrationConflict", destination));
            return;
        }
        if (!ContainsData(source)) return;
        string staging = destination + ".migration-" + Guid.NewGuid().ToString("N");
        try
        {
            createPrivateDirectory(staging);
            foreach (string file in EnumerateFiles(source))
            {
                ct.ThrowIfCancellationRequested();
                string target = Path.Combine(staging, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            // Never publish an incomplete/dirty copy. Original files are never deleted.
            if (!IsClean(staging) || !IsClean(source)) throw new IOException(L.Text("CacheMigrationPending", source));
            ct.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    public static bool IsInside(string path, string directory)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!Path.EndsInDirectorySeparator(root)) root += Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static void ValidateLocation(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new IOException(L.Text("TheFileCacheRequiresAnAbsoluteLocalFolder"));
        // A missing file on an unavailable volume is not an empty cache.
        if (!new DriveInfo(Path.GetPathRoot(path)!).IsReady) throw new IOException(L.Text("CacheMigrationPending", path));
        for (string? part = Path.GetFullPath(path); part is not null; part = Path.GetDirectoryName(part))
            if (Exists(part) && (File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(L.Text("StorageReparsePoint"));
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static IEnumerable<string> EnumerateFiles(string directory)
    {
        foreach (string item in Directory.EnumerateFileSystemEntries(directory))
        {
            var attributes = File.GetAttributes(item);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(L.Text("StorageReparsePoint"));
            if ((attributes & FileAttributes.Directory) == 0) yield return item;
            else foreach (string child in EnumerateFiles(item)) yield return child;
        }
    }
}
