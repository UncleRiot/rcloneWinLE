using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using RcloneWinLE.Core;
using RcloneWinLE.Services;

namespace RcloneWinLE.ViewModels;

public class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Notify(name); return true;
    }
}

public sealed class MappingRow(DriveMapping mapping, IReadOnlyList<RemoteInfo> remotes) : ObservableObject
{
    public DriveMapping Mapping { get; } = mapping;
    public string Letter => Mapping.MountPoint;
    public string Name => Mapping.Name;
    public string Source => Mapping.RemoteSource;
    public string Encryption => remotes.FirstOrDefault(x => x.Name == Mapping.RemoteName)?.IsCrypt == true ? "Crypt" : "—";
    public string Cache => Mapping.CacheMode == VfsCacheMode.Off ? "Aus" : Mapping.CacheMode.ToString();
    public string Access => Mapping.ReadOnly ? "Lesen" : "Lesen / Schreiben";
    public string Automatic => Mapping.AutoConnect ? "Ja" : "Nein";
    private string _status = "Getrennt";
    private string _detail = "";
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Detail { get => _detail; private set => Set(ref _detail, value); }
    public void Update(MountStatus state)
    {
        Status = state.State switch
        {
            MountState.Connected => "Verbunden", MountState.Connecting => "Verbindet …",
            MountState.Disconnecting => "Trennt …", MountState.Reconnecting => "Wiederverbinden …",
            MountState.Error => "Fehler", _ => "Getrennt"
        };
        Detail = state.Message;
    }
}

public sealed class MainViewModel : ObservableObject
{
    public ObservableCollection<MappingRow> Mappings { get; } = [];
    public ObservableCollection<RemoteInfo> Remotes { get; } = [];
    private bool _busy;
    public bool IsBusy { get => _busy; set { if (Set(ref _busy, value)) Notify(nameof(IsIdle)); } }
    public bool IsIdle => !IsBusy;
    private string _status = "Initialisierung …";
    public string Status { get => _status; set => Set(ref _status, value); }
    private string _engineVersion = "Nicht eingerichtet";
    public string EngineVersion { get => _engineVersion; set => Set(ref _engineVersion, value); }
    private string _enginePath = "";
    public string EnginePath { get => _enginePath; set => Set(ref _enginePath, value); }
    private string _engineHash = "";
    public string EngineHash { get => _engineHash; set => Set(ref _engineHash, value); }
    private string _winFsp = "Wird geprüft …";
    public string WinFsp { get => _winFsp; set => Set(ref _winFsp, value); }
    private string _configProtection = "";
    public string ConfigProtection { get => _configProtection; set => Set(ref _configProtection, value); }
    private string _updateStatus = "Updates werden nur auf Anforderung geprüft.";
    public string UpdateStatus { get => _updateStatus; set => Set(ref _updateStatus, value); }
    public string AppVersion => typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "Unbekannt";
    public string RuntimeVersion => System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
    public string Architecture => System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString();
}
