using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LiteBrowser;

/// <summary>
/// Registers White Tide with Windows as a web browser (so it is listed in Settings > Default apps)
/// and checks whether it is the default. Windows does not let an app make itself the default;
/// the user picks it in Settings, which <see cref="OpenSettings"/> opens on White Tide's page.
/// The installer writes the same keys; doing it here too covers people who only ever update
/// in-app (the update swaps files and never runs the installer).
/// </summary>
internal static class DefaultBrowser
{
    public const string ProgId = "WhiteTideHTML";
    private const string ClientKey = @"Software\Clients\StartMenuInternet\WhiteTide";
    private const string AppName = "White Tide";

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

    /// <summary>
    /// True when this copy was installed by the installer (not a dev or test build), so links
    /// should be sent to it.
    /// </summary>
    public static bool IsInstalledCopy
    {
        get
        {
            var exe = Environment.ProcessPath;
            var dir = exe == null ? null : Path.GetDirectoryName(exe);
            return dir != null && File.Exists(Path.Combine(dir, "unins000.exe"));
        }
    }

    /// <summary>Writes the browser registration for the current user. Cheap when nothing changed.</summary>
    public static void RegisterIfInstalled()
    {
        if (!IsInstalledCopy) return;
        var exe = Environment.ProcessPath!;
        var icon = $"\"{exe}\",0";
        bool changed = false;

        void Set(string key, string name, string value)
        {
            using var k = Registry.CurrentUser.CreateSubKey(key, writable: true);
            if (k.GetValue(name) as string == value) return;
            k.SetValue(name, value, RegistryValueKind.String);
            changed = true;
        }

        string cls = @"Software\Classes\" + ProgId;
        Set(cls, "", "White Tide HTML Document");
        Set(cls + @"\Application", "ApplicationName", AppName);
        Set(cls + @"\Application", "ApplicationIcon", icon);
        Set(cls + @"\Application", "ApplicationCompany", AppName);
        Set(cls + @"\DefaultIcon", "", icon);
        Set(cls + @"\shell\open\command", "", $"\"{exe}\" \"%1\"");

        Set(ClientKey, "", AppName);
        Set(ClientKey + @"\DefaultIcon", "", icon);
        Set(ClientKey + @"\shell\open\command", "", $"\"{exe}\"");
        Set(ClientKey + @"\Capabilities", "ApplicationName", AppName);
        Set(ClientKey + @"\Capabilities", "ApplicationDescription", "White Tide web browser");
        Set(ClientKey + @"\Capabilities", "ApplicationIcon", icon);
        Set(ClientKey + @"\Capabilities\StartMenu", "StartMenuInternet", "WhiteTide");
        foreach (var scheme in new[] { "http", "https" })
            Set(ClientKey + @"\Capabilities\URLAssociations", scheme, ProgId);
        foreach (var ext in new[] { ".htm", ".html", ".shtml", ".xhtml" })
            Set(ClientKey + @"\Capabilities\FileAssociations", ext, ProgId);

        Set(@"Software\RegisteredApplications", AppName, ClientKey + @"\Capabilities");

        if (changed) SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>True when Windows opens https links with White Tide.</summary>
    public static bool IsDefault()
    {
        const string root = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\";
        // Newer Windows 11 builds keep the choice in UserChoiceLatest\ProgId (the old UserChoice key
        // can still hold a stale value there); older ones in UserChoice.
        foreach (var name in new[] { @"UserChoiceLatest\ProgId", "UserChoiceLatest", "UserChoice" })
        {
            using var k = Registry.CurrentUser.OpenSubKey(root + name);
            if (k?.GetValue("ProgId") is string id) return id == ProgId;
        }
        return false;
    }

    /// <summary>Opens Settings > Default apps on White Tide's page, where the user clicks "Set default".</summary>
    public static void OpenSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=White%20Tide") { UseShellExecute = true });
        }
        catch
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
        }
    }
}
