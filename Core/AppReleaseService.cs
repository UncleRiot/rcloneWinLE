using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RcloneWinLE.Core;

public sealed record AppRelease(string Version, string Url, string Notes, bool IsNewer);

// ANCHOR APP_RELEASE_CHECK: one read-only release lookup for startup and About.
// Inspired by c2flux GitHubUpdateService; adapted to three/four-component versions.
// No installation, engine replacement, credentials or telemetry.
public static class AppReleaseService
{
    private static readonly Regex TagPattern = new(
        @"^[vV]?(?<number>\d+\.\d+\.\d+(?:\.\d+)?)(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$",
        RegexOptions.CultureInvariant);

    public static async Task<AppRelease?> CheckAsync(CancellationToken ct = default)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppIdentity.UserAgent);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.GetAsync(AppIdentity.ReleasesApiUrl, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return SelectLatest(document.RootElement, AppIdentity.CurrentVersion);
    }

    public static AppRelease? SelectLatest(JsonElement root, Version current)
    {
        if (root.ValueKind != JsonValueKind.Array) throw new InvalidDataException(L.Text("AppUpdateFailed"));
        (Version Number, string Pre)? best = null;
        string tag = "", url = AppIdentity.ReleasesUrl, notes = "";
        bool published = false;
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                item.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
            published = true;
            string candidate = ReadString(item, "tag_name");
            if (!TryParse(candidate, out var parsed) || best is { } prior && Compare(parsed, prior) <= 0) continue;
            best = parsed;
            tag = candidate.TrimStart('v', 'V');
            string link = ReadString(item, "html_url");
            url = IsReleaseUrl(link) ? link : AppIdentity.ReleasesUrl;
            notes = ReadString(item, "body");
        }
        if (best is not { } latest)
        {
            if (published) throw new InvalidDataException(L.Text("AppUpdateFailed"));
            return null;
        }
        var installed = (Normalize(current), "");
        return new AppRelease(tag, url, notes, Compare(latest, installed) > 0);
    }

    private static string ReadString(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static bool IsReleaseUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
        uri.UserInfo.Length == 0 && uri.AbsolutePath.StartsWith(new Uri(AppIdentity.ReleasesUrl).AbsolutePath + "/tag/", StringComparison.OrdinalIgnoreCase);

    private static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

    private static bool TryParse(string value, out (Version Number, string Pre) parsed)
    {
        var match = TagPattern.Match(value);
        if (match.Success && Version.TryParse(match.Groups["number"].Value, out var number))
        {
            parsed = (Normalize(number), match.Groups["pre"].Value);
            return true;
        }
        parsed = default;
        return false;
    }

    private static int Compare((Version Number, string Pre) a, (Version Number, string Pre) b)
    {
        int number = a.Number.CompareTo(b.Number);
        if (number != 0) return number;
        if (a.Pre == b.Pre) return 0;
        if (a.Pre.Length == 0) return 1;
        if (b.Pre.Length == 0) return -1;
        string[] left = a.Pre.Split('.'), right = b.Pre.Split('.');
        for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            bool ln = left[i].All(char.IsAsciiDigit), rn = right[i].All(char.IsAsciiDigit);
            int result;
            if (ln && rn)
            {
                string l = left[i].TrimStart('0'), r = right[i].TrimStart('0');
                result = l.Length.CompareTo(r.Length);
                if (result == 0) result = string.CompareOrdinal(l, r);
            }
            else result = ln != rn ? (ln ? -1 : 1) : string.CompareOrdinal(left[i], right[i]);
            if (result != 0) return result;
        }
        return left.Length.CompareTo(right.Length);
    }
}
