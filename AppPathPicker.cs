using Microsoft.Win32;
using System.Windows;

namespace RcloneWinLE;

// ANCHOR NATIVE_PATH_PICKER: SSOT for all local file/folder selection.
// Windows owns navigation, accessibility, validation, overwrite prompts and appearance.
// The application only supplies localized titles/filters and receives accepted paths.
internal static class AppPathPicker
{
    public static string? OpenFile(Window owner, string title, string filter)
    {
        OpenFileDialog dialog = new()
        {
            Title = title, Filter = filter, Multiselect = false,
            CheckFileExists = true, CheckPathExists = true, ValidateNames = true
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public static string? SaveFile(Window owner, string title, string filter, string directory,
        string filename, string defaultExtension)
    {
        SaveFileDialog dialog = new()
        {
            Title = title, Filter = filter, InitialDirectory = directory,
            FileName = filename, DefaultExt = defaultExtension, AddExtension = true,
            OverwritePrompt = true, CheckPathExists = true, ValidateNames = true
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public static string? PickFolder(Window owner, string title, string? initialDirectory = null)
    {
        OpenFolderDialog dialog = new() { Title = title, Multiselect = false };
        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            dialog.InitialDirectory = initialDirectory;
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }
}
