using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RcloneWinLE.Core;

// ANCHOR MOUNT_RC_SECURITY: one loopback-only authenticated endpoint per owned
// mount. Credentials live in child environment and memory, never argv/settings/logs.
// A local TCP owner check prevents requests to a different process after port reuse.
public sealed class MountRcSession
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        UseProxy = false, AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
    private readonly int _port;
    private readonly string _user = "rcloneWinLE-" + RandomNumberGenerator.GetHexString(16);
    private readonly string _password = RandomNumberGenerator.GetHexString(64);
    private bool _cacheTracingEnabled;
    private DateTimeOffset _nextCacheTracingAttempt;
    internal TransferProgress Progress { get; } = new();
    internal NativeLogDiagnostic? NativeLog { get; set; }
    internal DateTimeOffset NextNativeLogScan { get; set; }
    internal long HistoryErrors { get; set; } = -1;
    internal long CompletedCount { get; set; } = -1;
    internal DateTimeOffset? LastCompleted { get; set; }
    internal DateTimeOffset? LastMoved { get; set; }
    internal DateTimeOffset NextCompletedAttempt { get; set; }
    internal JsonElement? History { get; set; }
    internal DateTimeOffset NextHistoryAttempt { get; set; }
    public string Address => "127.0.0.1:" + _port.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private MountRcSession(int port) => _port = port;

    public static MountRcSession Create()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try { listener.Start(); return new MountRcSession(((IPEndPoint)listener.LocalEndpoint).Port); }
        finally { listener.Stop(); }
    }

    public IReadOnlyDictionary<string, string> EnvironmentForMount(IReadOnlyDictionary<string, string> environment)
    {
        var result = new Dictionary<string, string>(environment, StringComparer.OrdinalIgnoreCase)
        {
            ["RCLONE_RC_USER"] = _user,
            ["RCLONE_RC_PASS"] = _password
        };
        return result;
    }

    // Start at INFO: rclone may print environment-based RC credentials when
    // DEBUG is enabled during flag initialization. Enable traces only after
    // this owned mount has initialized and the authenticated endpoint is live.
    public async Task<bool> EnableCacheTracingAsync(int processId, CancellationToken ct)
    {
        if (_cacheTracingEnabled) return true;
        if (DateTimeOffset.UtcNow < _nextCacheTracingAttempt) return false;
        _nextCacheTracingAttempt = DateTimeOffset.UtcNow.AddSeconds(30);
        await CallAsync(processId, "options/set", new { main = new { LogLevel = "DEBUG" } }, ct).ConfigureAwait(false);
        var options = await CallAsync(processId, "options/local", ct: ct).ConfigureAwait(false);
        _cacheTracingEnabled = options.TryGetProperty("config", out var config) && config.ValueKind == JsonValueKind.Object &&
            config.TryGetProperty("LogLevel", out var level) &&
            (level.ValueKind == JsonValueKind.Number && level.TryGetInt32(out int n) && n == 8 ||
             level.ValueKind == JsonValueKind.String && string.Equals(level.GetString(), "DEBUG", StringComparison.OrdinalIgnoreCase));
        return _cacheTracingEnabled;
    }

    public async Task<JsonElement> CallAsync(int processId, string method, object? parameters = null, CancellationToken ct = default)
    {
        if (!OwnsListener(processId)) throw new IOException(L.Text("TrayUnavailable"));
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://" + Address + "/" + method);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes(_user + ":" + _password)));
        request.Content = new StringContent(JsonSerializer.Serialize(parameters ?? new { }), Encoding.UTF8, "application/json");
        using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
        // Do not surface arbitrary RC response bodies; they can contain sensitive backend data.
        if (!response.IsSuccessStatusCode) throw new IOException(L.Text("TrayRcRequestFailed", (int)response.StatusCode));
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new IOException(L.Text("TrayUnavailable"));
        return doc.RootElement.Clone();
    }

    private bool OwnsListener(int pid)
    {
        if (!OperatingSystem.IsWindows()) return false;
        int size = 0;
        if (GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 3, 0) != 122 || size <= 4 || size > 16 * 1024 * 1024) return false;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, 2, 3, 0) != 0) return false;
            int count = Marshal.ReadInt32(buffer);
            if (count < 0 || count > (size - 4) / 24) return false;
            // MIB_TCPROW_OWNER_PID: state, local address/port, remote address/port, PID.
            for (int i = 0; i < count; i++)
            {
                int row = 4 + i * 24;
                if (Marshal.ReadInt32(buffer, row + 4) == 0x0100007f &&
                    unchecked((ushort)IPAddress.NetworkToHostOrder(unchecked((short)Marshal.ReadInt32(buffer, row + 8)))) == _port &&
                    Marshal.ReadInt32(buffer, row + 20) == pid) return true;
            }
            return false;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, uint family, int tableClass, uint reserved);
}
