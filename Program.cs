using System.Diagnostics;

namespace LiteBrowser;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // After an in-app update the old process starts us, then exits. Wait for it so the
        // browser profile isn't shared between two versions.
        int idx = Array.IndexOf(args, "--wait-pid");
        if (idx >= 0 && idx + 1 < args.Length && int.TryParse(args[idx + 1], out var pid))
        {
            try { using var old = Process.GetProcessById(pid); old.WaitForExit(15000); } catch { }
        }
        Updater.CleanupOldFiles();
        // Imported passwords / form entries are written into the engine's own store while the
        // engine isn't running, i.e. right here, before the window (and engine) start.
        Keychain.ApplyPendingAtStartup();
        // List White Tide in Settings > Default apps (also for people who only update in-app).
        try { DefaultBrowser.RegisterIfInstalled(); } catch { }

        ApplicationConfiguration.Initialize();
        // A link passed on the command line (e.g. WhiteTide.exe https://example.com) opens in the first tab.
        var url = args.FirstOrDefault(a => a.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                           a.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
        Application.Run(new MainForm(justUpdated: args.Contains("--updated"), startUrl: url));
    }
}
