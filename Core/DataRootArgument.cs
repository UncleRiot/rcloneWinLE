namespace RcloneWinLE.Services;

// ANCHOR DATA_ROOT_ARGUMENT: --data points a development build at an existing installation's data.
// ANCHOR DATA_ROOT_POINTER: data-root.txt beside the exe names the data folder; settings cannot name their own location.
public static class DataRootArgument
{
    public const string Name = "--data";
    public const string PointerFile = "data-root.txt";
    public static readonly string[] DataFolders = ["Settings", "config", "engines", "logs", "themes"];

    public sealed record Result(string? Root, bool Foreign = false, string? InvalidPath = null);

    public static bool HasData(string root) => File.Exists(Path.Combine(root, "Settings", "settings.json"));

    // A named folder without settings is refused, so that a typo or a missing disk never
    // silently starts a second, empty setup. A null root means the portable default.
    // The folder whose data-root.txt is read: the --data folder if given, else the exe folder.
    public static string Anchor(IReadOnlyList<string> args, string appDirectory)
    {
        for (int i = 0; i + 1 < args.Count; i++)
            if (args[i].Equals(Name, StringComparison.OrdinalIgnoreCase)) return args[i + 1].Trim().Trim('"');
        return appDirectory;
    }

    public static Result Resolve(IReadOnlyList<string> args, string appDirectory)
    {
        int index = 0;
        while (index < args.Count && !args[index].Equals(Name, StringComparison.OrdinalIgnoreCase)) index++;
        bool foreign = index < args.Count;
        string folder = appDirectory;
        if (foreign)
        {
            // A quoted folder ending in a backslash reaches the process with a stray quote.
            folder = index + 1 < args.Count ? args[index + 1].Trim().Trim('"') : "";
            if (!Path.IsPathFullyQualified(folder)) return new(null, InvalidPath: Name + " " + folder);
        }
        string pointer = Path.Combine(folder, PointerFile);
        if (File.Exists(pointer))
        {
            string target;
            try { target = File.ReadAllText(pointer).Trim(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(null, InvalidPath: pointer); }
            return Path.IsPathFullyQualified(target) && HasData(target)
                ? new(Path.GetFullPath(target), foreign)
                : new(null, InvalidPath: pointer + " → " + target);
        }
        if (!foreign) return new(null);
        return HasData(folder) ? new(Path.GetFullPath(folder), true) : new(null, InvalidPath: folder);
    }

    public static void WritePointer(string appDirectory, string target)
    {
        string pointer = Path.Combine(appDirectory, PointerFile);
        if (RcloneWinLE.Core.CentralCacheMigration.SamePath(appDirectory, target)) { File.Delete(pointer); return; }
        string temporary = pointer + ".tmp";
        File.WriteAllText(temporary, Path.GetFullPath(target));
        File.Move(temporary, pointer, overwrite: true);
    }

    // The second half of a move, only after a complete copy. A folder still holding the cache
    // or backups is left alone.
    public static void RemoveData(string root, IReadOnlyList<string> keep)
    {
        foreach (string folder in DataFolders.Select(name => Path.Combine(root, name)))
            if (Directory.Exists(folder) && !keep.Any(path => RcloneWinLE.Core.CentralCacheMigration.SamePath(path, folder) ||
                    RcloneWinLE.Core.CentralCacheMigration.IsInside(path, folder)))
                Directory.Delete(folder, recursive: true);
    }

    public static bool IsFree(string root) => DataFolders.Select(name => Path.Combine(root, name))
        .All(folder => !Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any());

    // Copies into a free target; the originals stay. Settings are published last, and a
    // failed copy removes what it created.
    public static void Copy(string source, string target, Action<string> createPrivateDirectory)
    {
        if (!IsFree(target)) throw new IOException(target);
        string settings = Path.Combine(source, "Settings", "settings.json");
        List<string> created = [];
        void CopyFile(string file)
        {
            string destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
            created.Add(destination);
        }
        void CopyFolder(string folder)
        {
            foreach (string file in Directory.EnumerateFiles(folder))
                if (!file.Equals(settings, StringComparison.OrdinalIgnoreCase)) CopyFile(file);
            foreach (string child in Directory.EnumerateDirectories(folder))
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0 &&
                    !Path.GetFileName(child).StartsWith(".wizard-", StringComparison.OrdinalIgnoreCase)) CopyFolder(child);
        }
        try
        {
            foreach (string name in DataFolders)
            {
                string folder = Path.Combine(source, name);
                if (!Directory.Exists(folder)) continue;
                createPrivateDirectory(Path.Combine(target, name));
                CopyFolder(folder);
            }
            CopyFile(settings);
        }
        catch
        {
            foreach (string file in created) File.Delete(file);
            throw;
        }
    }
}
