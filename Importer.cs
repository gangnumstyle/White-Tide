using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LiteBrowser;

public sealed record ImportSource(string Id, string Name, string Kind, string ProfileDir);

public sealed class ImportResult
{
    public List<LinkItem> Bookmarks { get; } = new();
    public List<HistoryItem> History { get; } = new();
    public List<string> Warnings { get; } = new();
}

/// <summary>
/// Reads bookmarks and history from other browsers installed for this Windows user.
/// Chromium browsers (Chrome, Edge, Brave, Opera, Vivaldi) and Firefox are supported.
/// Passwords and form entries are handled by <see cref="Keychain"/>; cookies are not imported.
/// </summary>
public static class Importer
{
    private const int MaxHistory = 2000;

    private static readonly (string Name, string Path)[] ChromiumRoots =
    {
        ("Google Chrome", @"%LOCALAPPDATA%\Google\Chrome\User Data"),
        ("Microsoft Edge", @"%LOCALAPPDATA%\Microsoft\Edge\User Data"),
        ("Brave", @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data"),
        ("Vivaldi", @"%LOCALAPPDATA%\Vivaldi\User Data"),
        ("Chromium", @"%LOCALAPPDATA%\Chromium\User Data"),
        ("Opera", @"%APPDATA%\Opera Software\Opera Stable"),
        ("Opera GX", @"%APPDATA%\Opera Software\Opera GX Stable"),
    };

    public static List<ImportSource> FindSources()
    {
        var list = new List<ImportSource>();
        foreach (var (name, raw) in ChromiumRoots)
        {
            var root = Environment.ExpandEnvironmentVariables(raw);
            if (!Directory.Exists(root)) continue;
            try
            {
                // Opera keeps its single profile directly in the root folder.
                if (File.Exists(Path.Combine(root, "Bookmarks")) || File.Exists(Path.Combine(root, "History")))
                {
                    list.Add(new ImportSource("c:" + root, name, "chromium", root));
                    continue;
                }
                var names = ReadChromiumProfileNames(root);
                var dirs = Directory.GetDirectories(root)
                    .Where(d => File.Exists(Path.Combine(d, "Bookmarks")) || File.Exists(Path.Combine(d, "History")))
                    .ToList();
                foreach (var dir in dirs)
                {
                    var folder = Path.GetFileName(dir);
                    var label = dirs.Count == 1 ? name
                        : $"{name} ({(names.TryGetValue(folder, out var n) && !string.IsNullOrWhiteSpace(n) ? n : folder)})";
                    list.Add(new ImportSource("c:" + dir, label, "chromium", dir));
                }
            }
            catch { }
        }

        var ff = Environment.ExpandEnvironmentVariables(@"%APPDATA%\Mozilla\Firefox\Profiles");
        if (Directory.Exists(ff))
        {
            try
            {
                var dirs = Directory.GetDirectories(ff).Where(d => File.Exists(Path.Combine(d, "places.sqlite"))).ToList();
                foreach (var dir in dirs)
                {
                    var folder = Path.GetFileName(dir);
                    var label = dirs.Count == 1 ? "Firefox" : $"Firefox ({folder[(folder.IndexOf('.') + 1)..]})";
                    list.Add(new ImportSource("f:" + dir, label, "firefox", dir));
                }
            }
            catch { }
        }
        return list;
    }

    private static Dictionary<string, string> ReadChromiumProfileNames(string root)
    {
        var map = new Dictionary<string, string>();
        try
        {
            var localState = Path.Combine(root, "Local State");
            if (!File.Exists(localState)) return map;
            using var doc = JsonDocument.Parse(ReadShared(localState));
            if (doc.RootElement.TryGetProperty("profile", out var p) && p.TryGetProperty("info_cache", out var cache))
                foreach (var prop in cache.EnumerateObject())
                    if (prop.Value.TryGetProperty("name", out var n)) map[prop.Name] = n.GetString() ?? "";
        }
        catch { }
        return map;
    }

    public static ImportResult Import(ImportSource source, bool bookmarks, bool history)
    {
        var result = new ImportResult();
        if (source.Kind == "chromium")
        {
            if (bookmarks) Try(result, "bookmarks", () => ChromiumBookmarks(source.ProfileDir, result));
            if (history) Try(result, "history", () => ChromiumHistory(source.ProfileDir, result));
        }
        else
        {
            if (bookmarks || history)
                Try(result, "Firefox data", () => Firefox(source.ProfileDir, bookmarks, history, result));
        }
        return result;
    }

    private static void Try(ImportResult r, string what, Action a)
    {
        try { a(); }
        catch (Exception ex) { r.Warnings.Add($"Couldn't read {what}: {ex.Message}"); }
    }

    // ---- Chromium ----

    private static void ChromiumBookmarks(string profile, ImportResult result)
    {
        var file = Path.Combine(profile, "Bookmarks");
        if (!File.Exists(file)) return;
        using var doc = JsonDocument.Parse(ReadShared(file));
        if (!doc.RootElement.TryGetProperty("roots", out var roots)) return;
        foreach (var root in roots.EnumerateObject())
            if (root.Value.ValueKind == JsonValueKind.Object) Walk(root.Value);

        void Walk(JsonElement node)
        {
            var type = node.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (type == "url")
            {
                var url = node.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                if (!IsWebUrl(url)) return;
                result.Bookmarks.Add(new LinkItem
                {
                    Url = url,
                    Title = node.TryGetProperty("name", out var n) ? n.GetString() ?? url : url,
                    Added = node.TryGetProperty("date_added", out var d) && long.TryParse(d.GetString(), out var micros)
                        ? FromWebKit(micros) : DateTime.Now
                });
            }
            else if (node.TryGetProperty("children", out var kids))
            {
                foreach (var kid in kids.EnumerateArray()) Walk(kid);
            }
        }
    }

    private static void ChromiumHistory(string profile, ImportResult result)
    {
        var file = Path.Combine(profile, "History");
        if (!File.Exists(file)) return;
        WithCopy(file, db =>
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT url, title, last_visit_time FROM urls WHERE hidden = 0 ORDER BY last_visit_time DESC LIMIT $n";
            cmd.Parameters.AddWithValue("$n", MaxHistory);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var url = r.IsDBNull(0) ? "" : r.GetString(0);
                if (!IsWebUrl(url)) continue;
                result.History.Add(new HistoryItem
                {
                    Url = url,
                    Title = r.IsDBNull(1) || r.GetString(1).Length == 0 ? url : r.GetString(1),
                    Visited = FromWebKit(r.IsDBNull(2) ? 0 : r.GetInt64(2))
                });
            }
        });
    }

    // ---- Firefox ----

    private static void Firefox(string profile, bool bookmarks, bool history, ImportResult result)
    {
        WithCopy(Path.Combine(profile, "places.sqlite"), db =>
        {
            if (bookmarks)
            {
                using var cmd = db.CreateCommand();
                cmd.CommandText = "SELECT b.title, p.url, b.dateAdded FROM moz_bookmarks b JOIN moz_places p ON b.fk = p.id WHERE b.type = 1 ORDER BY b.dateAdded";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var url = r.IsDBNull(1) ? "" : r.GetString(1);
                    if (!IsWebUrl(url)) continue;
                    result.Bookmarks.Add(new LinkItem
                    {
                        Url = url,
                        Title = r.IsDBNull(0) || r.GetString(0).Length == 0 ? url : r.GetString(0),
                        Added = r.IsDBNull(2) ? DateTime.Now : FromUnixMicros(r.GetInt64(2))
                    });
                }
            }
            if (history)
            {
                using var cmd = db.CreateCommand();
                cmd.CommandText = "SELECT url, title, last_visit_date FROM moz_places WHERE last_visit_date IS NOT NULL AND hidden = 0 ORDER BY last_visit_date DESC LIMIT $n";
                cmd.Parameters.AddWithValue("$n", MaxHistory);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var url = r.IsDBNull(0) ? "" : r.GetString(0);
                    if (!IsWebUrl(url)) continue;
                    result.History.Add(new HistoryItem
                    {
                        Url = url,
                        Title = r.IsDBNull(1) || r.GetString(1).Length == 0 ? url : r.GetString(1),
                        Visited = FromUnixMicros(r.GetInt64(2))
                    });
                }
            }
        });
    }

    // ---- helpers ----

    /// <summary>
    /// Browsers keep their databases open, so we copy them (with the WAL journal, if any)
    /// to a temp folder and read the copy.
    /// </summary>
    private static void WithCopy(string dbFile, Action<SqliteConnection> read)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "whitetide-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var copy = Path.Combine(tmp, "data.sqlite");
            CopyShared(dbFile, copy);
            if (File.Exists(dbFile + "-wal")) CopyShared(dbFile + "-wal", copy + "-wal");
            using (var db = new SqliteConnection($"Data Source={copy};Pooling=False"))
            {
                db.Open();
                read(db);
            }
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 5 || ex.SqliteErrorCode == 6)
        {
            throw new IOException("the browser has it locked. Close that browser and try again.");
        }
        finally
        {
            try { Directory.Delete(tmp, recursive: true); } catch { }
        }
    }

    private static void CopyShared(string src, string dest)
    {
        try
        {
            using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = File.Create(dest);
            input.CopyTo(output);
        }
        catch (IOException)
        {
            throw new IOException("the browser has it locked. Close that browser and try again.");
        }
    }

    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }

    private static bool IsWebUrl(string url) =>
        url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    // Chromium: microseconds since 1601-01-01 UTC
    private static DateTime FromWebKit(long micros)
    {
        if (micros <= 0) return DateTime.Now;
        try { return new DateTime(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks(micros * 10).ToLocalTime(); }
        catch { return DateTime.Now; }
    }

    // Firefox: microseconds since 1970-01-01 UTC
    private static DateTime FromUnixMicros(long micros)
    {
        try { return DateTimeOffset.FromUnixTimeMilliseconds(micros / 1000).LocalDateTime; }
        catch { return DateTime.Now; }
    }
}
