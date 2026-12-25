using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using RcloneWinLE.Core;

namespace RcloneWinLE;

// ANCHOR CACHE_DIALOG: one size for the whole cache, uploads always cached, downloads optional.
internal static class CacheSettingsWindow
{
    public static bool Edit(Window owner, AppSettings settings)
    {
        var window = AppDialogs.CreateWindow(owner, L.Text("CacheSettings"));
        window.SizeToContent = SizeToContent.WidthAndHeight;
        var panel = new StackPanel { Margin = new Thickness(16), MinWidth = 320 };

        TextBox Box(string text, string name)
        {
            var box = new TextBox { Text = text, Width = 90, Margin = new Thickness(8, 0, 8, 0) };
            System.Windows.Automation.AutomationProperties.SetName(box, name);
            return box;
        }
        StackPanel Row(string label, TextBox box, string unit, string tip)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, ToolTip = L.Text(tip) };
            row.Children.Add(new TextBlock { Text = label, Width = 110, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(box);
            row.Children.Add(new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center });
            return row;
        }

        var size = Box(settings.CacheMaxSizeGiB < 0 ? "" : settings.CacheMaxSizeGiB.ToString(CultureInfo.CurrentCulture), L.Text("CacheSizeLabel"));
        panel.Children.Add(Row(L.Text("CacheSizeLabel"), size, "GB", "CacheSizeTip"));
        var upload = new DockPanel { Margin = new Thickness(0, 14, 0, 10), ToolTip = L.Text("CacheUploadTip"), LastChildFill = false };
        var always = new TextBlock { Text = L.Text("CacheAlwaysOn") };
        DockPanel.SetDock(always, Dock.Right);
        upload.Children.Add(always);
        upload.Children.Add(new TextBlock { Text = L.Text("CacheUpload"), FontWeight = FontWeights.SemiBold });
        panel.Children.Add(upload);
        var download = new CheckBox { Content = L.Text("CacheDownload"), IsChecked = settings.DownloadCache, ToolTip = L.Text("CacheDownloadTip") };
        panel.Children.Add(download);
        int shownDays = Math.Max(1, (int)Math.Ceiling(settings.CacheMaxAgeHours / 24.0));
        var days = Box(shownDays.ToString(CultureInfo.CurrentCulture), L.Text("CacheKeepFor"));
        var daysRow = Row(L.Text("CacheKeepFor"), days, L.Text("Days"), "CacheDownloadTip");
        daysRow.Margin = new Thickness(0, 6, 0, 0);
        panel.Children.Add(daysRow);
        void Toggle() => daysRow.IsEnabled = download.IsChecked == true;
        download.Click += (_, _) => Toggle();
        Toggle();

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var ok = new Button { Content = L.Text("Apply"), IsDefault = true, MinWidth = 84 };
        ok.Click += (_, _) =>
        {
            int gib = -1, keep = shownDays;
            if (size.Text.Trim().Length > 0 && (!int.TryParse(size.Text.Trim(), out gib) || gib is < 1 or > 1_048_576))
            { AppDialogs.Show(window, L.Text("CacheSize1To1048576Gib"), L.Text("CacheSettings")); return; }
            if (download.IsChecked == true && (!int.TryParse(days.Text.Trim(), out keep) || keep is < 1 or > 3650))
            { AppDialogs.Show(window, L.Text("CacheDaysInvalid"), L.Text("CacheSettings")); return; }
            settings.CacheMaxSizeGiB = gib;
            // An untouched value keeps its exact hours from older settings.
            if (download.IsChecked == true && keep != shownDays) settings.CacheMaxAgeHours = keep * 24;
            settings.DownloadCache = download.IsChecked == true;
            window.DialogResult = true;
        };
        actions.Children.Add(ok);
        actions.Children.Add(new Button { Content = L.Text("Cancel"), IsCancel = true, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0) });
        panel.Children.Add(actions);
        window.Content = panel;
        return window.ShowDialog() == true;
    }
}
