namespace LiteBrowser;

/// <summary>
/// A small text log of crashes, engine failures and failed downloads, in
/// %LOCALAPPDATA%\White Tide\logs\white-tide.log. It never holds full web addresses (only site
/// names), so people can send it with a support message. Kept under ~512 KB.
/// </summary>
public static class CrashLog
{
    private const long MaxBytes = 512 * 1024;
    private const int TailLines = 60;
    private static readonly object Gate = new();
    private static readonly LinkedList<string> Recent = new();
    private static bool _loaded;

    public static string Folder => Path.Combine(DataStore.DataRoot, "logs");
    public static string FilePath => Path.Combine(Folder, "white-tide.log");

    public static void Write(string message, Exception? ex = null)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
        if (ex != null) line += $" | {ex.GetType().Name}: {ex.Message}";
        lock (Gate)
        {
            LoadTail();
            Remember(line);
            try
            {
                Directory.CreateDirectory(Folder);
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length > MaxBytes)
                    File.Move(FilePath, Path.Combine(Folder, "white-tide.old.log"), overwrite: true);
                var text = line + System.Environment.NewLine;
                // The full stack trace goes to the file only; the tail shown in support messages stays short.
                if (ex != null) text += ex.ToString().Replace("\r\n", "\n").Replace("\n", System.Environment.NewLine + "    ") + System.Environment.NewLine;
                File.AppendAllText(FilePath, text);
            }
            catch { }
        }
    }

    /// <summary>The last lines (no stack traces), newest last, for the support form.</summary>
    public static string Tail()
    {
        lock (Gate)
        {
            LoadTail();
            return string.Join("\n", Recent);
        }
    }

    /// <summary>Just the site name of an address, so the log never holds full links.</summary>
    public static string Site(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Length > 0 ? u.Host : "(no site)";

    private static void Remember(string line)
    {
        Recent.AddLast(line);
        while (Recent.Count > TailLines) Recent.RemoveFirst();
    }

    private static void LoadTail()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(FilePath)) return;
            foreach (var l in File.ReadLines(FilePath).Where(l => l.Length > 0 && !char.IsWhiteSpace(l[0])).TakeLast(TailLines))
                Remember(l);
        }
        catch { }
    }
}
