// Native WPF adaptation of Rclone UI lib/rclone/interactive.ts (Apache-2.0).
// Changed to CLI JSON questions and process-scoped secret transport. See NOTICE.txt and licenses/Rclone-UI-Apache-2.0.txt.
using System.ComponentModel;
using System.Windows;
using RcloneWinLE.Services;

namespace RcloneWinLE.Views;

public partial class RemoteSetupWindow : Window
{
    private readonly RemoteConfigurationService _service;
    private readonly CancellationTokenSource _cancellation = new();
    private ConfigStep? _step;
    private string? _workingName;
    private bool _busy;
    private bool _closeRequested;
    private bool _allowClose;
    private readonly bool _reconnecting;
    private string? _originalDriveId;
    private bool _showingDriveSelection;
    public string? CreatedRemoteName { get; private set; }

    public RemoteSetupWindow(RemoteConfigurationService service, string? existingRemote = null)
    {
        InitializeComponent();
        _reconnecting = existingRemote is not null;
        if (_reconnecting)
        {
            _workingName = existingRemote;
            NameInput.Text = existingRemote!;
            NamePanel.Visibility = Visibility.Collapsed;
            NextButton.Content = "Bei Microsoft erneut anmelden";
            Title = "rcloneWinLE · OneDrive erneut anmelden";
        }
        _service = service;
        Closing += WindowClosing;
        Closed += (_, _) => { SecretInput.Clear(); _cancellation.Dispose(); };
    }

    private async void NextClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        StatusText.Text = "Einrichtung wird fortgesetzt…";
        try
        {
            if (_step is null)
            {
                if (_reconnecting)
                {
                    // Capture before Rclone config update may change the selected drive.
                    _originalDriveId = await _service.GetConfiguredDriveIdAsync(_workingName!, _cancellation.Token);
                    _step = await _service.StartReconnectAsync(_workingName!, _cancellation.Token);
                }
                else
                {
                    var name = NameInput.Text.Trim();
                    RemoteConfigurationService.ValidateNewName(name);
                    _workingName = name;
                    _step = await _service.StartOneDriveAsync(name, _cancellation.Token);
                }
            }
            else
            {
                var answer = ReadAnswer(_step.Option);
                if (_showingDriveSelection && !string.IsNullOrEmpty(_originalDriveId)
                    && !string.Equals(answer, _originalDriveId, StringComparison.Ordinal))
                {
                    var confirm = MessageBox.Show(this,
                        "Die gewählte Drive-ID unterscheidet sich von der bisher gespeicherten ID.\n\n" +
                        "Bisher: " + _originalDriveId + "\nNeu: " + answer +
                        "\n\nSoll das bestehende OneDrive-Profil wirklich auf dieses andere Laufwerk umgestellt werden?",
                        "OneDrive-Laufwerk wechseln", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (confirm != MessageBoxResult.Yes) { StatusText.Text = "Die bisherige Laufwerksauswahl bleibt unverändert."; return; }
                }
                _step = await _service.ContinueAsync(_workingName ?? throw new InvalidOperationException("Kein Profil ausgewählt."), _step, answer, _cancellation.Token);
                SecretInput.Clear();
            }
            await AdvanceAsync();
        }
        catch (OperationCanceledException) { StatusText.Text = "Einrichtung abgebrochen."; _closeRequested = true; }
        catch (Exception error)
        {
            StatusText.Text = error.Message;
            if (_step is null && _workingName is not null)
            {
                await CleanupAsync();
                if (!_reconnecting) _workingName = null;
            }
        }
        finally
        {
            SetBusy(false);
            if (_closeRequested && CreatedRemoteName is null) await CancelAndCloseAsync();
            else if (CreatedRemoteName is not null) { _allowClose = true; DialogResult = true; }
        }
    }

    private async Task AdvanceAsync()
    {
        var name = _workingName ?? throw new InvalidOperationException("Kein Profil ausgewählt.");
        for (var automaticSteps = 0; automaticSteps < 12; automaticSteps++)
        {
            var step = _step ?? throw new InvalidOperationException("Die Engine lieferte keinen Einrichtungsschritt.");
            if (string.IsNullOrEmpty(step.State))
            {
                if (!string.IsNullOrEmpty(step.Error)) throw new InvalidOperationException("Die Anmeldung wurde nicht bestätigt. Bitte erneut einrichten.");
                CreatedRemoteName = _workingName;
                StatusText.Text = _reconnecting ? "OneDrive wurde erneut autorisiert." : "OneDrive ist eingerichtet.";
                return;
            }
            if (step.Option?.Name == "config_is_local")
            {
                StatusText.Text = "Bitte die Anmeldung im Browser abschließen. Dieses Fenster bleibt währenddessen geöffnet.";
                _step = await _service.ContinueAsync(name, step, "true", _cancellation.Token);
                continue;
            }
            if (step.Option is null)
            {
                // Rclone can return a recoverable error and a state before the next question.
                if (string.IsNullOrEmpty(step.Error)) throw new InvalidOperationException("Die Engine lieferte einen unbekannten Einrichtungsschritt.");
                StatusText.Text = "Die letzte Eingabe wurde nicht bestätigt. Ein neuer Einrichtungsschritt wird geladen…";
                _step = await _service.ContinueAsync(name, step, step.Result ?? "", _cancellation.Token);
                continue;
            }
            ShowQuestion(step.Option);
            StatusText.Text = string.IsNullOrEmpty(step.Error) ? "" : "Die vorherige Eingabe wurde nicht akzeptiert. Bitte die Auswahl prüfen.";
            return;
        }
        throw new InvalidOperationException("Die Einrichtung hat zu viele Zwischenschritte geliefert. Bitte abbrechen und erneut starten.");
    }

    private void ShowQuestion(ConfigQuestion question)
    {
        NamePanel.Visibility = Visibility.Collapsed;
        QuestionPanel.Visibility = Visibility.Visible;
        QuestionTitle.Text = question.Name switch
        {
            "config_type" => "OneDrive oder SharePoint auswählen",
            "config_driveid" => "Das gewünschte Laufwerk auswählen",
            "config_driveok" => "Ausgewähltes Laufwerk bestätigen",
            "config_siteid" => "SharePoint-Website auswählen",
            "config_site_url" => "Adresse der SharePoint-Website eingeben",
            "config_search" => "SharePoint-Website suchen",
            "config_token" => "Microsoft-Anmeldung bestätigen",
            _ => "Angabe für die Kontoeinrichtung"
        };
        // Engine-supplied descriptions include actual account/drive names and remain authoritative.
        QuestionHelp.Text = question.Help;
        // ANCHOR CONFIG_PROMPT_TYPES: an option containing "token" is not necessarily a secret.
        // Rclone asks "Token already configured - replace it?" as an ordinary yes/no question.
        // Decide the control from the question type before applying secret-field masking.
        var isBoolean = IsBooleanPrompt(question);
        _showingDriveSelection = question.Name == "config_driveid";
        var examples = question.Examples ?? [];
        foreach (var example in examples) example.ShowDriveId = _showingDriveSelection;
        if (isBoolean && examples.Count == 0)
            examples = [new ConfigExample { Value = "true", Help = "Ja" }, new ConfigExample { Value = "false", Help = "Nein" }];
        ChoiceInput.ItemsSource = examples;
        // On reconnect always prefer the ID from the imported Linux configuration.
        // Never infer identity from display names such as "OneDrive (personal)".
        string? selectedId = _showingDriveSelection && !string.IsNullOrEmpty(_originalDriveId)
            ? _originalDriveId : question.DefaultValue;
        ChoiceInput.SelectedValue = examples.Any(item => item.Value == selectedId) ? selectedId : null;
        var secret = !isBoolean && (question.IsPassword || question.Sensitive
            || question.Name.Contains("token", StringComparison.OrdinalIgnoreCase));
        ChoiceInput.Visibility = examples.Count > 0 && !secret ? Visibility.Visible : Visibility.Collapsed;
        AnswerInput.Text = examples.Count == 0 ? question.DefaultValue : "";
        AnswerInput.Visibility = !secret && !isBoolean && (!question.Exclusive || examples.Count == 0) ? Visibility.Visible : Visibility.Collapsed;
        SecretInput.Clear();
        SecretInput.Visibility = secret ? Visibility.Visible : Visibility.Collapsed;
        FreeTextHint.Visibility = examples.Count > 0 && !question.Exclusive && !secret && !isBoolean ? Visibility.Visible : Visibility.Collapsed;
        UpdateDriveIdentity();
        NextButton.Content = "Weiter";
        if (secret) SecretInput.Focus();
        else if (ChoiceInput.Visibility == Visibility.Visible) ChoiceInput.Focus();
        else AnswerInput.Focus();
    }

    private void DriveChoiceChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (IsLoaded) UpdateDriveIdentity();
    }

    private void UpdateDriveIdentity()
    {
        DriveIdentityText.Visibility = _showingDriveSelection ? Visibility.Visible : Visibility.Collapsed;
        if (!_showingDriveSelection) { DriveIdentityText.Text = ""; return; }
        var typed = AnswerInput.Visibility == Visibility.Visible ? AnswerInput.Text.Trim() : "";
        var current = typed.Length > 0 ? typed : (ChoiceInput.SelectedItem as ConfigExample)?.Value;
        var previous = string.IsNullOrWhiteSpace(_originalDriveId) ?
            "Keine bisherige Drive-ID verfügbar." : "Bisher konfigurierte Drive-ID: " + _originalDriveId;
        var selected = string.IsNullOrWhiteSpace(current) ?
            "Bitte das Laufwerk anhand seiner Drive-ID auswählen." : "Ausgewählte Drive-ID: " + current;
        var differs = !string.IsNullOrEmpty(_originalDriveId) && !string.IsNullOrEmpty(current) &&
            !string.Equals(_originalDriveId, current, StringComparison.Ordinal);
        DriveIdentityText.Text = previous + "\n" + selected +
            (differs ? "\nACHTUNG: Andere Drive-ID als im bisherigen Profil. Ein Wechsel erfordert Bestätigung." :
            "\nRclone zeigt im folgenden Schritt die Laufwerks-URL zur endgültigen Prüfung.");
    }

    private void DriveAnswerChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (IsLoaded && _showingDriveSelection) UpdateDriveIdentity();
    }

    private string ReadAnswer(ConfigQuestion? question)
    {
        if (question is null) return _step?.Result ?? "";
        string answer;
        if (SecretInput.Visibility == Visibility.Visible) answer = SecretInput.Password;
        else if (AnswerInput.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(AnswerInput.Text)) answer = AnswerInput.Text;
        else if (ChoiceInput.SelectedItem is ConfigExample selected) answer = selected.Value;
        else answer = _showingDriveSelection ? "" : question.DefaultValue;
        // No silent fallback to a drive not present in the current selection list.
        if (_showingDriveSelection && string.IsNullOrWhiteSpace(answer))
            throw new InvalidOperationException("Bitte eine Drive-ID aus der Liste wählen oder ausdrücklich eingeben.");
        if (question.Required && string.IsNullOrEmpty(answer)) throw new InvalidOperationException("Bitte die erforderliche Angabe ausfüllen.");
        // Synthetic yes/no choices do not appear in question.Examples; validate them separately.
        if (IsBooleanPrompt(question) && question.Examples.Count == 0
            && answer is not ("true" or "false"))
            throw new InvalidOperationException("Bitte Ja oder Nein auswählen.");
        if (question.Exclusive && question.Examples.Count > 0 && !question.Examples.Any(item => item.Value == answer))
            throw new InvalidOperationException("Bitte einen Wert aus der Liste auswählen.");
        return answer;
    }

    private static bool IsBooleanPrompt(ConfigQuestion question) =>
        question.Type.Equals("bool", StringComparison.OrdinalIgnoreCase)
        || (question.Help.Contains("Token already configured", StringComparison.OrdinalIgnoreCase)
            && question.Help.Contains("replace", StringComparison.OrdinalIgnoreCase));

    private void SetBusy(bool busy)
    {
        _busy = busy;
        NameInput.IsEnabled = NextButton.IsEnabled = QuestionPanel.IsEnabled = !busy;
    }

    private async Task CleanupAsync()
    {
        if (_workingName is null || CreatedRemoteName is not null) return;
        if (_reconnecting) { await _service.FinishReconnectAsync(_workingName); return; }
        try { await _service.CancelNewRemoteAsync(_workingName); }
        catch (Exception error)
        {
            System.Windows.MessageBox.Show(this, error.Message + "\nDas unvollständige Profil bleibt in der Konfiguration erhalten.", "Einrichtung", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task CancelAndCloseAsync()
    {
        if (_allowClose) return;
        SetBusy(true);
        CancelButton.IsEnabled = false;
        await CleanupAsync();
        _allowClose = true;
        _busy = false;
        Close();
    }

    private async void CancelClick(object sender, RoutedEventArgs e)
    {
        _closeRequested = true;
        if (_busy) { _cancellation.Cancel(); StatusText.Text = "Abbruch wird abgeschlossen…"; }
        else await CancelAndCloseAsync();
    }

    private async void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        _closeRequested = true;
        if (_busy) _cancellation.Cancel();
        else await CancelAndCloseAsync();
    }
}
