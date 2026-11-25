using System.Security.AccessControl;
using System.Security.Principal;

namespace RcloneWinLE.Services;

public sealed class AppPaths
{
    public string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "rcloneWinLE");
    public string SettingsFile => Path.Combine(Root, "settings.json");
    public string ConfigDirectory => Path.Combine(Root, "config");
    public string ConfigFile => Path.Combine(ConfigDirectory, "rclone.conf");
    public string SecretFile => Path.Combine(ConfigDirectory, "password.dpapi");
    public string EngineDirectory => Path.Combine(Root, "engines");
    public string LogDirectory => Path.Combine(Root, "logs");

    public void Initialize()
    {
        // SECURITY-PRIVATE-DATA: configure ACL before creating configuration or credential files.
        var directory = Directory.CreateDirectory(Root);
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier owner = identity.User ?? throw new InvalidOperationException("Windows-Benutzerkennung fehlt.");
        DirectorySecurity acl = new();
        acl.SetOwner(owner);
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(acl);
        Directory.CreateDirectory(ConfigDirectory);
        Directory.CreateDirectory(EngineDirectory);
        Directory.CreateDirectory(LogDirectory);
        if (!File.Exists(ConfigFile)) File.WriteAllText(ConfigFile, "# Managed by rcloneWinLE\n");
    }
}
