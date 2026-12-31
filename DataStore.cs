using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiteBrowser;

public sealed class AppSettings
{
    public bool BlockAds { get; set; } = true;
    public bool BlockYouTubeAds { get; set; } = true;
    public bool BlockImages { get; set; }
    public bool BlockMedia { get; set; }
    public bool AutoSuspend { get; set; } = true;
    /// <summary>Offer to save passwords and fill them (and other form entries) in. The engine's own password manager.</summary>
    public bool SavePasswords { get; set; } = true;
    public int AutoSuspendMinutes { get; set; } = 5;
    public string SearchEngine { get; set; } = "https://duckduckgo.com/?q=";
    /// <summary>Empty = White Tide start page.</summary>
    public string HomeUrl { get; set; } = "";
    /// <summary>Folder path or http(s) URL of update.json. Empty = built-in default.</summary>
    public string UpdateFeed { get; set; } = "";
    public bool CheckUpdatesOnStart { get; set; } = true;
    /// <summary>The one-time "Make White Tide your default browser?" question has been shown.</summary>
    public bool AskedDefaultBrowser { get; set; }
    /// <summary>Offer to translate pages written in another language.</summary>
    public bool TranslateOffer { get; set; } = true;
    /// <summary>Language pages are translated into (Google's code). Empty = your Windows display language.</summary>
    public string TranslateTo { get; set; } = "";
    /// <summary>Languages translated without asking.</summary>
    public List<string> TranslateAlways { get; set; } = new();
    /// <summary>Languages never offered for translation.</summary>
    public List<string> TranslateNever { get; set; } = new();
}

public sealed class LinkItem
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime Added { get; set; } = DateTime.Now;
}

public sealed class HistoryItem
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime Visited { get; set; } = DateTime.Now;
}

public sealed class DownloadItem
{
    public int Id { get; set; }
    public string Url { get; set; } = "";
    public string Path { get; set; } = "";
    public long Received { get; set; }
    public long Total { get; set; }
    /// <summary>inprogress | completed | interrupted</summary>
    public string State { get; set; } = "inprogress";
    /// <summary>Why an interrupted download stopped, in words (empty otherwise).</summary>
    public string Reason { get; set; } = "";
    /// <summary>It can carry on from where it stopped (only while White Tide stays open).</summary>
    public bool CanResume { get; set; }
    public DateTime Started { get; set; } = DateTime.Now;
}

/// <summary>
/// Small JSON-file store in %LOCALAPPDATA%\White Tide\data. Writes are batched so
/// browsing doesn't hit the disk on every page load.
/// </summary>
public sealed class DataStore
{
    private const int MaxHistory = 2000;
    private const int MaxDownloads = 200;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private readonly string _dir;
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 1500 };
    private readonly HashSet<string> _dirty = new();

    public AppSettings Settings { get; private set; } = new();
    public List<LinkItem> Bookmarks { get; private set; } = new();
    public List<LinkItem> Favorites { get; private set; } = new();
    public List<HistoryItem> History { get; private set; } = new();
    public List<DownloadItem> Downloads { get; private set; } = new();

    public DataStore()
    {
        _dir = Path.Combine(DataRoot, "data");
        Directory.CreateDirectory(_dir);
        Settings = Load("settings", new AppSettings());
        Bookmarks = Load("bookmarks", new List<LinkItem>());
        Favorites = Load("favorites", DefaultFavorites());
        History = Load("history", new List<HistoryItem>());
        Downloads = Load("downloads", new List<DownloadItem>());
        // Anything still "in progress" from a previous run was cut off.
        foreach (var d in Downloads.Where(d => d.State == "inprogress"))
        {
            d.State = "interrupted";
            d.Reason = "White Tide closed before it finished";
        }
        // The engine can only resume a download in the session that started it.
        foreach (var d in Downloads) d.CanResume = false;
        _saveTimer.Tick += (_, _) => Flush();
    }

    /// <summary>
    /// Where White Tide keeps its data. WHITETIDE_DATA_DIR overrides it, so a test build can run
    /// next to the installed browser without sharing a profile.
    /// </summary>
    public static string DataRoot
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("WHITETIDE_DATA_DIR");
            return !string.IsNullOrWhiteSpace(custom)
                ? custom
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "White Tide");
        }
    }

    public static List<LinkItem> DefaultFavorites() => new()
    {
        new() { Title = "YouTube", Url = "https://www.youtube.com/" },
        new() { Title = "Google", Url = "https://www.google.com/" },
        new() { Title = "Discord", Url = "https://discord.com/app" },
        new() { Title = "Steam", Url = "https://store.steampowered.com/" },
        new() { Title = "Reddit", Url = "https://www.reddit.com/" },
    };

    private T Load<T>(string name, T fallback)
    {
        try
        {
            var p = Path.Combine(_dir, name + ".json");
            if (File.Exists(p))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(p), Json) ?? fallback;
        }
        catch { /* corrupt file: start fresh */ }
        return fallback;
    }

    public void MarkDirty(string name)
    {
        _dirty.Add(name);
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void Flush()
    {
        _saveTimer.Stop();
        foreach (var name in _dirty.ToArray())
        {
            object data = name switch
            {
                "settings" => Settings,
                "bookmarks" => Bookmarks,
                "favorites" => Favorites,
                "history" => History,
                "downloads" => Downloads,
                _ => null!
            };
            if (data == null) continue;
            try
            {
                var p = Path.Combine(_dir, name + ".json");
                var tmp = p + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(data, data.GetType(), Json));
                File.Move(tmp, p, overwrite: true);
            }
            catch { }
        }
        _dirty.Clear();
    }

    // ---- bookmarks ----
    public bool IsBookmarked(string url) => Bookmarks.Any(b => SameUrl(b.Url, url));

    public bool ToggleBookmark(string url, string title)
    {
        var existing = Bookmarks.FirstOrDefault(b => SameUrl(b.Url, url));
        if (existing != null) Bookmarks.Remove(existing);
        else Bookmarks.Insert(0, new LinkItem { Url = url, Title = string.IsNullOrWhiteSpace(title) ? url : title });
        MarkDirty("bookmarks");
        return existing == null;
    }

    // ---- history ----
    public void AddHistory(string url, string title)
    {
        if (History.Count > 0 && SameUrl(History[0].Url, url))
        {
            History[0].Visited = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(title)) History[0].Title = title;
        }
        else
        {
            History.Insert(0, new HistoryItem { Url = url, Title = string.IsNullOrWhiteSpace(title) ? url : title });
            if (History.Count > MaxHistory) History.RemoveRange(MaxHistory, History.Count - MaxHistory);
        }
        MarkDirty("history");
    }

    public void UpdateHistoryTitle(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        var item = History.FirstOrDefault(h => SameUrl(h.Url, url));
        if (item != null && item.Title != title) { item.Title = title; MarkDirty("history"); }
    }

    // ---- downloads ----
    public DownloadItem AddDownload(string url, string path, long total)
    {
        var item = new DownloadItem
        {
            Id = Downloads.Count == 0 ? 1 : Downloads.Max(d => d.Id) + 1,
            Url = url, Path = path, Total = total
        };
        Downloads.Insert(0, item);
        if (Downloads.Count > MaxDownloads) Downloads.RemoveRange(MaxDownloads, Downloads.Count - MaxDownloads);
        MarkDirty("downloads");
        return item;
    }

    // ---- import ----
    /// <summary>Adds bookmarks we don't have yet. Returns how many were added.</summary>
    public int ImportBookmarks(IEnumerable<LinkItem> items)
    {
        var known = new HashSet<string>(Bookmarks.Select(b => b.Url.TrimEnd('/')), StringComparer.OrdinalIgnoreCase);
        int added = 0;
        foreach (var b in items)
        {
            if (!known.Add(b.Url.TrimEnd('/'))) continue;
            Bookmarks.Add(b);
            added++;
        }
        if (added > 0) MarkDirty("bookmarks");
        return added;
    }

    /// <summary>Merges history, keeping the latest visit per address. Returns how many were new.</summary>
    public int ImportHistory(IEnumerable<HistoryItem> items)
    {
        var byUrl = new Dictionary<string, HistoryItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in History) byUrl.TryAdd(h.Url.TrimEnd('/'), h);
        int added = 0;
        foreach (var h in items)
        {
            var key = h.Url.TrimEnd('/');
            if (byUrl.TryGetValue(key, out var existing))
            {
                if (h.Visited > existing.Visited) existing.Visited = h.Visited;
                continue;
            }
            byUrl[key] = h;
            History.Add(h);
            added++;
        }
        History = History.OrderByDescending(h => h.Visited).Take(MaxHistory).ToList();
        if (added > 0) MarkDirty("history");
        return added;
    }

    public static bool SameUrl(string a, string b) =>
        string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}
