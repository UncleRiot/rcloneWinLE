using RcloneWinLE.Services;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using RcloneWinLE.Core;

namespace RcloneWinLE;

public partial class MainWindow
{
    private enum StartupChoice { Cancel, Create, Restore, DownloadEngine, ImportEngine, BundledEngine, InstallWinFsp, OpenWinFspPage }

    // ANCHOR FIRST_START_RECOVERY: only the automatic first start offers ZIP restore.
    // Cancellation or failed recovery does not create settings or enter the regular wizard.
    private async Task<bool> RunFirstStartAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var choice = ChooseStartupAction("WizardTitle", "FirstRunPrompt",
                (StartupChoice.Create, "FirstRunCreate"), (StartupChoice.Restore, "FirstRunRestore"));
            if (choice == StartupChoice.Cancel) return false;
            if (choice == StartupChoice.Create)
            {
                await RunWizardAsync(ct, initial: true);
                return false;
            }
            try
            {
                if (await ImportSettingsAsync(ct, firstRun: true)) return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (AggregateException) { throw; } // A failed rollback requires manual recovery, not an automatic retry.
            catch (Exception ex)
            {
                _vm.Status = ex.Message;
                AppDialogs.Show(this, ex.Message, L.Text("ArchiveImport"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    // A ZIP never includes rclone.exe. Credential validation needs a working engine.
    // Install a component independently of the archive transaction; never bypass validation.
    private async Task<bool> EnsureRestoreEngineAsync(CancellationToken ct)
    {
        if (_engine is null) return false;
        if (_engine.HasEngine)
        {
            try { await _engine.GetActiveInfoAsync(ct); return true; }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                AppDialogs.Show(this, ex.Message, L.Text("WizardRcloneComponent"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        string bundled = Path.Combine(AppContext.BaseDirectory, "Engine", "rclone.exe");
        // Never install silently: every source is offered, the bundled one as recommended.
        List<(StartupChoice, string)> sources = [(StartupChoice.DownloadEngine, "WizardDownloadRclone"), (StartupChoice.ImportEngine, "ImportEngineFile")];
        if (File.Exists(bundled)) sources.Insert(0, (StartupChoice.BundledEngine, "RestoreUseBundledEngine"));
        var choice = ChooseStartupAction("WizardRcloneComponent", "FirstRunEngineRequired", sources.ToArray());
        if (choice == StartupChoice.BundledEngine)
        {
            try
            {
                await _engine.ImportAsync(bundled, progress: EngineProgress(), cancellationToken: ct);
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                AppDialogs.Show(this, ex.Message, L.Text("WizardRcloneComponent"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        else if (choice == StartupChoice.DownloadEngine)
            await _engine.DownloadOfficialAsync(progress: EngineProgress(), cancellationToken: ct);
        else if (choice == StartupChoice.ImportEngine)
        {
            string? file = AppPathPicker.OpenFile(this, L.Text("SelectTrustedRcloneExe"), L.Text("RcloneEngineRcloneExeRcloneExe"));
            if (file is null) return false;
            await _engine.ImportAsync(file, progress: EngineProgress(), cancellationToken: ct);
        }
        else return false;
        return true;
    }

    // ANCHOR WINFSP_RESTORE_PROMPT: the restored drives need WinFsp. Ask, recommend, never install silently.
    private async Task OfferWinFspAfterRestoreAsync(CancellationToken ct)
    {
        if (WindowsIntegration.FindWinFspVersion() is not null) return;
        var choice = ChooseStartupAction("Winfsp", "RestoreWinFspMissing",
            (StartupChoice.InstallWinFsp, "RestoreInstallWinFsp"), (StartupChoice.OpenWinFspPage, "WizardOpenWinFspDownload"));
        if (choice == StartupChoice.Cancel) return;
        string? installer = null;
        try
        {
            if (choice == StartupChoice.OpenWinFspPage) { WindowsIntegration.OpenUrl(WindowsIntegration.WinFspReleasePage); return; }
            installer = await WindowsIntegration.DownloadWinFspInstallerAsync(_paths.ConfigDirectory, ct);
            await WindowsIntegration.RunWinFspInstallerAsync(installer, ct);
            AppDialogs.Show(this, L.Text(WindowsIntegration.FindWinFspVersion() is null ? "WinFspInstallFailed" : "WinFspInstalled"),
                L.Text("Winfsp"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        // A declined UAC prompt or a failed download never undoes the restore.
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or
            InvalidDataException or InvalidOperationException or System.Net.Http.HttpRequestException or System.Text.Json.JsonException)
        {
            AppDialogs.Show(this, ex.Message, L.Text("Winfsp"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (installer is not null) try { File.Delete(installer); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private StartupChoice ChooseStartupAction(string titleKey, string promptKey,
        params (StartupChoice Choice, string TextKey)[] choices)
    {
        var window = AppDialogs.CreateWindow(this, L.Text(titleKey));
        window.Width = 420;
        window.SizeToContent = SizeToContent.Height;
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = L.Text(promptKey), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12) });
        StartupChoice result = StartupChoice.Cancel;
        foreach (var choice in choices)
        {
            var button = new Button { Content = L.Text(choice.TextKey), MinHeight = 34, Margin = new Thickness(0, 0, 0, 6) };
            button.Click += (_, _) => { result = choice.Choice; window.DialogResult = true; };
            panel.Children.Add(button);
        }
        panel.Children.Add(new Button { Content = L.Text("Cancel"), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right,
            MinWidth = 90, Margin = new Thickness(0, 4, 0, 0) });
        window.Content = panel;
        window.ShowDialog();
        return result;
    }
}
