using System.Runtime.InteropServices;

namespace LiteBrowser;

public enum SuggestionKind { Visited, Bookmark, Search }

/// <summary>One row of the address bar's dropdown. <see cref="Text"/> is what goes in the box and is opened.</summary>
public sealed record Suggestion(SuggestionKind Kind, string Text, string Title, string Detail);

/// <summary>
/// Address bar autocomplete from history, bookmarks and favorites, ranked by how often and how
/// recently a site was visited. Typing "git" completes to "github.com" once you've been there.
/// </summary>
public static class AddressSuggestions
{
    private sealed class Entry
    {
        public string Key = "", Url = "", Title = "";
        public double Score;
        public bool Bookmarked;
    }

    public static (string? Inline, List<Suggestion> Items) Build(string typed, IReadOnlyList<HistoryItem> history,
        IEnumerable<LinkItem> bookmarks, int max = 7)
    {
        var items = new List<Suggestion>();
        var t = typed.Trim();
        if (t.Length == 0) return (null, items);
        var q = t.ToLowerInvariant();
        var qKey = Key(q);
        bool urlish = !q.Contains(' ');

        // ---- gather pages and sites, scored by visits (recent visits count more) ----
        var pages = new Dictionary<string, Entry>();
        var sites = new Dictionary<string, double>();
        var now = DateTime.Now;
        void Add(string url, string title, double weight, bool bookmark)
        {
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
            var key = Key(url);
            var host = HostOf(key);
            if (host.Length == 0 || host == BrowserTab.HomeHost) return;
            if (!pages.TryGetValue(key, out var e)) pages[key] = e = new Entry { Key = key, Url = url, Title = title };
            if (string.IsNullOrWhiteSpace(e.Title) || e.Title == e.Url) e.Title = title;
            e.Score += weight;
            e.Bookmarked |= bookmark;
            sites[host] = sites.GetValueOrDefault(host) + weight;
        }
        for (int i = 0; i < history.Count; i++)
        {
            var h = history[i];
            double days = Math.Max(0, (now - h.Visited).TotalDays);
            Add(h.Url, h.Title, 1 + (days < 1 ? 3 : days < 7 ? 2 : days < 30 ? 1 : 0), false);
        }
        foreach (var b in bookmarks) Add(b.Url, b.Title, 5, true);

        // ---- inline completion: the best site (or page, once a path is typed) starting with what was typed ----
        string? inline = null;
        string? inlineKey = null;
        if (urlish && qKey.Length > 0)
        {
            if (!qKey.Contains('/'))
            {
                var best = sites.Where(s => s.Key.StartsWith(qKey, StringComparison.Ordinal))
                                .OrderByDescending(s => s.Value).ThenBy(s => s.Key.Length).FirstOrDefault();
                if (best.Key != null) inlineKey = best.Key;
            }
            else
            {
                var best = pages.Values.Where(p => p.Key.StartsWith(qKey, StringComparison.Ordinal))
                                .OrderByDescending(p => p.Score).ThenBy(p => p.Key.Length).FirstOrDefault();
                if (best != null) inlineKey = best.Key;
            }
            if (inlineKey != null) inline = t + inlineKey[qKey.Length..];
        }

        if (inline != null)
        {
            pages.TryGetValue(inlineKey!, out var page);
            var title = page != null && !string.IsNullOrWhiteSpace(page.Title) && page.Title != page.Url ? page.Title : inlineKey!;
            items.Add(new Suggestion(page?.Bookmarked == true ? SuggestionKind.Bookmark : SuggestionKind.Visited,
                inline, title, title == inlineKey ? "" : inlineKey!));
        }
        items.Add(new Suggestion(SuggestionKind.Search, t, t, "Search the web"));

        // ---- other matching pages ----
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int Tier(Entry e)
        {
            if (qKey.Length > 0 && e.Key.StartsWith(qKey, StringComparison.Ordinal)) return 0;
            if (urlish && (e.Key.Contains("." + qKey) || e.Key.Contains("/" + qKey))) return 1;
            return 2;
        }
        var matches = pages.Values
            .Where(e => e.Key != inlineKey)
            .Where(e => { var hay = e.Key + " " + e.Title.ToLowerInvariant(); return words.All(w => hay.Contains(w)); })
            .OrderBy(Tier).ThenByDescending(e => e.Score).ThenBy(e => e.Key.Length)
            .Take(max - items.Count);
        foreach (var e in matches)
        {
            var title = string.IsNullOrWhiteSpace(e.Title) || e.Title == e.Url ? e.Key : e.Title;
            items.Add(new Suggestion(e.Bookmarked ? SuggestionKind.Bookmark : SuggestionKind.Visited, e.Url, title, Display(e.Url)));
        }
        return (inline, items);
    }

    /// <summary>A URL without its scheme, "www." and trailing slash, lower case: "github.com/gangnumstyle".</summary>
    public static string Key(string url)
    {
        var s = url.Trim();
        int i = s.IndexOf("://", StringComparison.Ordinal);
        if (i >= 0) s = s[(i + 3)..];
        if (s.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        return s.TrimEnd('/').ToLowerInvariant();
    }

    /// <summary>A URL as shown in the dropdown: no scheme, "www." or trailing slash, original capitals.</summary>
    private static string Display(string url)
    {
        var s = url.Trim();
        int i = s.IndexOf("://", StringComparison.Ordinal);
        if (i >= 0) s = s[(i + 3)..];
        if (s.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        return s.TrimEnd('/');
    }

    private static string HostOf(string key)
    {
        int end = key.IndexOfAny(new[] { '/', '?', '#' });
        return end < 0 ? key : key[..end];
    }
}

/// <summary>The dropdown under the address bar. Never takes focus, so typing continues in the box.</summary>
internal sealed class SuggestionPopup : Form
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private readonly Font _titleFont = new("Segoe UI", 10.5f);
    private readonly Font _detailFont = new("Segoe UI", 9.5f);
    private List<Suggestion> _items = new();
    private int _hover = -1;

    public int Selected { get; private set; } = -1;
    public float UiScale { get; set; } = 1f;
    public IReadOnlyList<Suggestion> Items => _items;
    public event Action<int>? Picked;

    public SuggestionPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Field;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */ | 0x80 /* WS_EX_TOOLWINDOW */;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
        if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int round = 3; // DWMWCP_ROUNDSMALL
            DwmSetWindowAttribute(Handle, 33, ref round, 4);
            int border = Theme.FieldBorder.R | (Theme.FieldBorder.G << 8) | (Theme.FieldBorder.B << 16);
            DwmSetWindowAttribute(Handle, 34, ref border, 4);
        }
        catch { }
    }

    private int RowHeight => (int)(36 * UiScale);
    private int Pad => (int)(6 * UiScale);

    public int HeightFor(int count) => count * RowHeight + 2 * Pad;

    public void SetItems(List<Suggestion> items, int selected)
    {
        _items = items;
        Selected = selected;
        _hover = -1;
        Invalidate();
    }

    public void Select(int index) { Selected = index; Invalidate(); }

    private int RowAt(Point p)
    {
        int i = (p.Y - Pad) / RowHeight;
        return p.Y >= Pad && i >= 0 && i < _items.Count ? i : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int i = RowAt(e.Location);
        if (i != _hover) { _hover = i; Invalidate(); }
        Cursor = i >= 0 ? Cursors.Hand : Cursors.Default;
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        int i = RowAt(e.Location);
        if (e.Button == MouseButtons.Left && i >= 0) Picked?.Invoke(i);
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Field);
        float k = UiScale;
        int rh = RowHeight;
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var row = new Rectangle((int)(4 * k), Pad + i * rh, Width - (int)(8 * k), rh);
            if (i == Selected || i == _hover)
            {
                using var bg = new SolidBrush(i == Selected ? Theme.Pressed : Theme.Hover);
                using var path = Theme.RoundRect(row, 7 * k);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.FillPath(bg, path);
            }
            float s = 16 * k;
            var icon = it.Kind switch { SuggestionKind.Search => IconKind.Search, SuggestionKind.Bookmark => IconKind.StarFilled, _ => IconKind.History };
            Icons.Draw(g, icon, new RectangleF(row.X + 12 * k, row.Y + (rh - s) / 2f, s, s),
                it.Kind == SuggestionKind.Bookmark ? Theme.Gold : Theme.TextMuted);

            int x = row.X + (int)(40 * k);
            int right = row.Right - (int)(12 * k);
            const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                                          TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.Left;
            var titleSize = TextRenderer.MeasureText(g, it.Title, _titleFont, new Size(int.MaxValue, rh), flags);
            int titleW = string.IsNullOrEmpty(it.Detail) ? right - x : Math.Min(titleSize.Width, (int)((right - x) * 0.62));
            TextRenderer.DrawText(g, it.Title, _titleFont, new Rectangle(x, row.Y, titleW, rh), Theme.Text, flags);
            if (!string.IsNullOrEmpty(it.Detail))
            {
                int dx = x + titleW + (int)(4 * k);
                TextRenderer.DrawText(g, "— " + it.Detail, _detailFont, new Rectangle(dx, row.Y, Math.Max(0, right - dx), rh),
                    it.Kind == SuggestionKind.Search ? Theme.TextMuted : Theme.Accent, flags);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _titleFont.Dispose(); _detailFont.Dispose(); }
        base.Dispose(disposing);
    }
}
