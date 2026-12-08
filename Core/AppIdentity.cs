using System.Reflection;

namespace RcloneWinLE.Core;

// ANCHOR APP_IDENTITY: assembly metadata (Directory.Build.props) owns version and author.
// All application-specific public links and the release API are derived here.
public static class AppIdentity
{
    private const string Owner = "UncleRiot";
    private const string Repository = "rcloneWinLE";
    public const string RepositoryUrl = "https://github.com/" + Owner + "/" + Repository;
    public const string ReleasesUrl = RepositoryUrl + "/releases";
    public const string IssuesUrl = RepositoryUrl + "/issues";
    public const string SupportUrl = "https://ko-fi.com/uncleriot";
    public const string ReleasesApiUrl = "https://api.github.com/repos/" + Owner + "/" + Repository + "/releases?per_page=100";
    public const string UserAgent = Repository;
    public static Version CurrentVersion => typeof(AppIdentity).Assembly.GetName().Version!;
    public static string WindowTitle => $"{Repository} – {CurrentVersion.ToString(4)}";
    public static string Author => typeof(AppIdentity).Assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company ?? string.Empty;
    public static string Copyright => typeof(AppIdentity).Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? string.Empty;
}
