namespace RcloneWinLE.Core;

public static class DriveLetters
{
    // Suggestion for a new drive: first letter from D that neither Windows nor a mapping uses.
    public static string FirstFree(IEnumerable<DriveMapping> mappings) =>
        Enumerable.Range('D', 23).Select(x => ((char)x).ToString()).FirstOrDefault(x =>
            !mappings.Any(m => m.DriveLetter.Equals(x, StringComparison.OrdinalIgnoreCase)) &&
            !DriveInfo.GetDrives().Any(d => d.Name.StartsWith(x + ":", StringComparison.OrdinalIgnoreCase))) ?? "O";
}