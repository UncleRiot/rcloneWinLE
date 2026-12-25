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
    public bool IsEncrypted => remotes.FirstOrDefault(x => x.Name == Mapping.RemoteName)?.IsCrypt == true;
    public string Encryption => IsEncrypted ? L.Text("Crypt") : L.Text("Dash");
    public string Cache => L.Text(Mapping.CacheMode.ToString());
    public string Access => Mapping.ReadOnly ? L.Text("Read") : L.Text("ReadWrite");
    public string Automatic => Mapping.AutoConnect ? L.Text("Yes") : L.Text("No");

    // ANCHOR DRIVE_ROW_STATE: all row actions and indicators derive from the same mount snapshot.
    private MountStatus _state = new(mapping.Id, MountState.Disconnected, L.Text("Disconnected"));
    public MountState State => _state.State;
    public string Detail => _state.DisplayMessage;
    public bool IsConnected => State == MountState.Connected;
    public bool NeedsDisconnect => RequiresDisconnect(_state);
    public bool CanToggleConnection => State != MountState.Disconnecting;
    public bool CanEdit => CanModify(_state);
    public string ConnectionAction => L.Text(NeedsDisconnect ? "Disconnect" : "Connect");
    internal static bool RequiresDisconnect(MountStatus state) => state.ProcessId is not null ||
        state.State is MountState.Connected or MountState.Connecting or MountState.Reconnecting or MountState.Disconnecting;
    internal static bool CanModify(MountStatus? state) => state is null || !RequiresDisconnect(state);
    public string Status => State switch
    {
        MountState.Connected => L.Text("Connected"), MountState.Connecting => L.Text("Connecting"),
        MountState.Disconnecting => L.Text("Disconnecting"), MountState.Reconnecting => L.Text("Reconnecting"),
        MountState.Error => L.Text("Error"), _ => L.Text("Disconnected")
    };
    public void Update(MountStatus state)
    {
        _state = state;
        // All dependent bindings must refresh after the single state assignment.
        Notify(string.Empty);
    }
}

public sealed class MainViewModel : ObservableObject
{
    public ObservableCollection<MappingRow> Mappings { get; } = [];
    public ObservableCollection<RemoteInfo> Remotes { get; } = [];
    public int ConnectedCount => Mappings.Count(x => x.IsConnected);
    public string ConnectedSummary => L.Text("UiConnectedSummary", ConnectedCount, Mappings.Count);
    public void RefreshDriveSummary() => Notify(nameof(ConnectedSummary));
    private bool _busy;
    public bool IsBusy { get => _busy; set { if (Set(ref _busy, value)) Notify(nameof(IsIdle)); } }
    public bool IsIdle => !IsBusy;
    private string _status = L.Text("Initializing");
    public string Status { get => _status; set => Set(ref _status, value); }
    private string _engineVersion = L.Text("NotConfigured");
    public string EngineVersion { get => _engineVersion; set => Set(ref _engineVersion, value); }
    private string _enginePath = "";
    public string EnginePath { get => _enginePath; set => Set(ref _enginePath, value); }
    private string _engineHash = "";
    public string EngineHash { get => _engineHash; set => Set(ref _engineHash, value); }
    private string _winFsp = L.Text("Checking");
    public string WinFsp { get => _winFsp; set => Set(ref _winFsp, value); }
    private string _configProtection = "";
    public string ConfigProtection { get => _configProtection; set => Set(ref _configProtection, value); }
    private bool _configUnprotected;
    public bool ConfigUnprotected { get => _configUnprotected; set => Set(ref _configUnprotected, value); }
    private string _updateStatus = L.Text("UpdatesAreCheckedOnlyOnRequest");
    public string UpdateStatus { get => _updateStatus; set => Set(ref _updateStatus, value); }
    public string AppVersion => AppIdentity.CurrentVersion.ToString(4);
    public string AppAuthor => AppIdentity.Author;
    public string AppCopyright => AppIdentity.Copyright;
    public string RuntimeVersion => System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
    public string Architecture => System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString();
}
