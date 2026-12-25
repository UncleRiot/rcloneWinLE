using System.IO;
using System.Windows;
using System.Windows.Controls;
using RcloneWinLE.Core;

namespace RcloneWinLE;

public partial class MainWindow
{
    private sealed record TransferLogRow(string Time, string Direction, string Location);

    private string TransferLogFile => Path.Combine(_paths.LogDirectory, TransferLog.FileName);

    // Callers run on the UI thread one after another; a failed write never stops polling.
    private Task RecordTransfersAsync(IReadOnlyList<TransferLogEntry> entries)
    {
        if (entries.Count == 0) return Task.CompletedTask;
        try { TransferLog.Add(TransferLogFile, entries); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _vm.Status = ex.Message; }
        if (Tabs.SelectedItem == ToolsTab && LogsTab.IsSelected) RefreshTransferLog();
        return Task.CompletedTask;
    }

    private void RefreshTransferLog()
    {
        // Column headers are set here so they follow the selected language.
        string[] headers = [L.Text("TransferLogTime"), L.Text("TransferLogDirection"), L.Text("TransferLogLocation")];
        for (int i = 0; i < headers.Length; i++) TransferLogGrid.Columns[i].Header = headers[i];
        try
        {
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            TransferLogGrid.ItemsSource = TransferLog.Read(TransferLogFile).AsEnumerable().Reverse()
                .Select(e => new TransferLogRow(e.Time.ToLocalTime().ToString("g", culture),
                    L.Text(e.Direction switch
                    {
                        TransferDirection.Upload => "TransferLogUpload", TransferDirection.Move => "TransferLogMoved", _ => "TransferLogDownload"
                    }),
                    e.Account + ":" + e.Path + (e.Target is null ? "" : " → " + e.Target))).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _vm.Status = ex.Message; }
    }

    private void ToolsSections_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initialized && ReferenceEquals(e.OriginalSource, ToolsSections) && LogsTab.IsSelected) RefreshTransferLog();
    }

    private void ClearTransferLog_Click(object sender, RoutedEventArgs e)
    {
        if (!Ask(L.Text("TransferLogClearConfirm"))) return;
        try { File.Delete(TransferLogFile); }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _vm.Status = ex.Message; }
        RefreshTransferLog();
    }
}