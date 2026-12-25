using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RcloneWinLE.Core;

namespace RcloneWinLE;

// ANCHOR TRANSFER_STATUS_VIEW: the one rendering of current transfers, used by the
// tray flyout and the Live tab. It consumes the existing tray view only.
internal sealed class TransferStatusView : StackPanel
{
    private readonly Func<TrayTransfer, bool, Task> _changeExpiry;
    private readonly Func<TrayDriveControl, string, Task> _changeLimit;
    private readonly Func<TrayDriveControl, bool, Task> _recoverMount;
    private readonly TextBlock _actionStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private TrayTransfer[]? _lastItems;
    private string? _lastSummary, _lastTotal, _lastLanguage;
    private bool _lastAvailable, _lastDebug, _working;
    private string[]? _lastDirections, _lastDetails;
    private TrayDriveControl[]? _lastControls;
    private readonly int _initialLimit;
    private int _visibleLimit;

    public TransferStatusView(Func<TrayTransfer, bool, Task> changeExpiry, Func<TrayDriveControl, string, Task> changeLimit,
        Func<TrayDriveControl, bool, Task> recoverMount, int initialLimit)
    {
        _changeExpiry = changeExpiry;
        _changeLimit = changeLimit;
        _recoverMount = recoverMount;
        _initialLimit = _visibleLimit = initialLimit;
    }

    public void Reset()
    {
        if (_working) return;
        _visibleLimit = _initialLimit;
        _actionStatus.Text = string.Empty;
        _lastItems = null;
    }

    public void Update(IReadOnlyList<TrayTransfer> items, bool available, bool debug, string summary, string total,
        Func<TrayTransfer, string> direction, string[] details, TrayDriveControl[] controls)
    {
        string language = L.Text("TrayTransferStatus");
        var directions = items.Take(_visibleLimit).Select(direction).ToArray();
        if (_working || (_lastItems is not null && _lastItems.SequenceEqual(items) && _lastAvailable == available && _lastDebug == debug &&
            _lastSummary == summary && _lastTotal == total && _lastLanguage == language && _lastDirections!.SequenceEqual(directions) &&
            _lastDetails!.SequenceEqual(details) && _lastControls!.SequenceEqual(controls))) return;
        _lastItems = items.ToArray(); _lastAvailable = available; _lastDebug = debug;
        _lastSummary = summary; _lastTotal = total; _lastLanguage = language; _lastDirections = directions;
        _lastDetails = details; _lastControls = controls;
        Children.Clear();
        Children.Add(new TextBlock { Text = (debug ? L.Text("TrayDebug") + " · " : "") + summary, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        if (total.Length > 0) Children.Add(new TextBlock { Text = total, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        for (int i = 0; i < Math.Min(items.Count, _visibleLimit); i++)
        {
            var item = items[i];
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            string arrow = item.Direction switch { TransferDirection.Upload => "↑  ", TransferDirection.Download => "↓  ", _ => "↔  " };
            row.Children.Add(new TextBlock { Text = arrow + item.File, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = string.IsNullOrEmpty(item.FullPath) ? item.File : item.FullPath, FontWeight = FontWeights.SemiBold });
            row.Children.Add(new TextBlock { Text = (item.Drive.Length == 0 ? "" : item.Drive + " · ") + directions[i] + (item.Percent is int percent ? $" · {percent}%" : ""), Margin = new Thickness(0, 2, 0, 4), TextWrapping = TextWrapping.Wrap });
            if (item.Percent is int p && item.Phase == TransferPhase.Active)
            {
                var progress = new ProgressBar { Height = 5, Minimum = 0, Maximum = 100, Value = p };
                if (!SystemParameters.HighContrast) progress.Foreground = new SolidColorBrush(Color.FromRgb(32, 165, 83));
                row.Children.Add(progress);
            }
            if (!debug && item.Phase == TransferPhase.Waiting && item.QueueId is not null)
            {
                if (item.EligibilitySeconds is int seconds) row.Children.Add(new TextBlock { Text = L.Text("TrayEligibleIn", seconds), TextWrapping = TextWrapping.Wrap });
                var actions = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
                actions.Children.Add(ActionButton(L.Text("TrayDefer"), () => _changeExpiry(item, true)));
                actions.Children.Add(ActionButton(L.Text("TrayResume"), () => _changeExpiry(item, false)));
                row.Children.Add(actions);
            }
            Children.Add(row);
        }
        if (items.Count > _visibleLimit)
        {
            var more = new Button { Content = L.Text("TrayMoreFiles", items.Count - _visibleLimit), HorizontalAlignment = HorizontalAlignment.Left };
            more.Click += (_, _) => { _visibleLimit += 10; _lastItems = null; Update(items, available, debug, summary, total, direction, details, controls); };
            Children.Add(more);
        }
        foreach (string detail in details) Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) });
        if (!available && items.Count > 0) Children.Add(new TextBlock { Text = L.Text("TrayUnavailable"), TextWrapping = TextWrapping.Wrap });
        if (!debug && controls.Length > 0)
        {
            Children.Add(new TextBlock { Text = L.Text("TrayNoActiveVfsCancel"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 4) });
            foreach (var drive in controls)
            {
                var panel = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
                panel.Children.Add(new TextBlock { Text = drive.Drive, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
                if (drive.RcAvailable)
                {
                    panel.Children.Add(ActionButton(L.Text("TrayLimitDrive"), () => _changeLimit(drive, "1M")));
                    panel.Children.Add(ActionButton(L.Text("TrayLimitOff"), () => _changeLimit(drive, "off")));
                }
                panel.Children.Add(ActionButton(L.Text("TrayStopMount"), () => _recoverMount(drive, false)));
                panel.Children.Add(ActionButton(L.Text("TrayRetryMount"), () => _recoverMount(drive, true)));
                Children.Add(panel);
            }
        }
        Children.Add(_actionStatus);
    }

    private Button ActionButton(string caption, Func<Task> action)
    {
        var button = new Button { Content = caption, Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(0, 0, 4, 2) };
        button.Click += async (_, _) =>
        {
            if (_working) return;
            _working = true; button.IsEnabled = false;
            try { await action(); _actionStatus.Text = L.Text("TrayOperationDone"); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or TimeoutException or System.ComponentModel.Win32Exception or ArgumentException)
            { _actionStatus.Text = L.Text("TrayOperationFailed", ex.Message); }
            finally { _working = false; button.IsEnabled = true; _lastItems = null; }
        };
        return button;
    }

}