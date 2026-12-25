namespace RcloneWinLE.Core;

// ANCHOR AUTOSTART_TARGET: the Windows autostart entry belongs to the installed copy only.
public static class AutostartEntry
{
    public static string Command(string executable) => "\"" + executable + "\" --autostart";

    // A copy below the project file is a build or publish output, never the installed app.
    public static bool IsSourceBuild(string directory)
    {
        for (DirectoryInfo? folder = new(directory); folder is not null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "rcloneWinLE.csproj"))) return true;
        return false;
    }
}
