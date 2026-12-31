using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace LiteBrowser;

public sealed partial class MainForm : Form, ITabHost
{
    // ---- UI ----
    private readonly TabStrip _strip;
    private readonly Panel _toolbar;
    private readonly IconButton _btnBack, _btnForward, _btnReload, _btnHome;
    private readonly IconButton _btnTranslate, _btnStar, _btnDownloads, _btnUpdate, _btnSuspend, _btnMenu;
    private readonly AddressBar _address;
    private readonly Panel _content;
    private readonly Panel _statusBar;
    private readonly Label _statusLabel, _memLabel;
    private readonly System.Windows.Forms.Timer _memTimer, _suspendTimer, _broadcastTimer, _statusClearTimer;

    // ---- state ----
    private readonly DataStore _store = new();
    private Toast? _toast;
    private readonly List<BrowserTab> _tabs = new();
    private readonly Dictionary<BrowserTab, DateTime> _lastActive = new();
    private int _selected = -1;
    private CoreWebView2Environment? _env;
    private readonly bool _justUpdated;

    private UpdateInfo? _pendingUpdate;
    private string _updateStatus = "idle"; // idle | checking | available | uptodate | error | installing
    private string _updateMessage = "";
    private bool _updateBusy;
    /// <summary>When updates were last checked (System.Environment.TickCount64). Starts at launch: the start check covers that.</summary>
    private long _lastUpdateCheckAt = System.Environment.TickCount64;
    /// <summary>
    /// Opening a new tab checks again once this much time has passed, so people who leave White Tide
    /// open still hear about updates, without any timer running in the background.
    /// WHITETIDE_UPDATE_RECHECK_MINUTES overrides it for testing.
    /// </summary>
    private static readonly long UpdateRecheckMs =
        (long)TimeSpan.FromMinutes(double.TryParse(System.Environment.GetEnvironmentVariable("WHITETIDE_UPDATE_RECHECK_MINUTES"), out var m) && m > 0 ? m : 6 * 60).TotalMilliseconds;

    private bool _fullscreen;
    private FormWindowState _preFullscreenState;

    private BrowserTab? Current => _selected >= 0 && _selected < _tabs.Count ? _tabs[_selected] : null;
    private float K => DeviceDpi / 96f;
    private AppSettings S => _store.Settings;

    public CoreWebView2Environment Environment => _env ?? throw new InvalidOperationException("WebView2 is not ready.");

    private readonly string? _startUrl;

    public MainForm(bool justUpdated = false, string? startUrl = null)
    {
        _justUpdated = justUpdated;
        _startUrl = startUrl;
        Text = "White Tide";
        Icon = LoadAppIcon();
        BackColor = Theme.TitleBar;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size((int)(1280 * K), (int)(820 * K));
        MinimumSize = new Size((int)(520 * K), (int)(360 * K));
        WindowState = FormWindowState.Maximized; // open filling the screen; Restore goes back to the size above
        DoubleBuffered = true;

        _strip = new TabStrip { Dock = DockStyle.Top, Height = (int)(42 * K) };
        _strip.TabClicked += i => SelectTab(i);
        _strip.TabCloseClicked += i => { if (i < _tabs.Count) CloseTab(_tabs[i]); };
        _strip.TabMuteClicked += i => { if (i < _tabs.Count) _tabs[i].ToggleMute(); };
        _strip.NewTabClicked += () => _ = NewTabAsync();

        _toolbar = new Panel { Dock = DockStyle.Top, Height = (int)(48 * K), BackColor = Theme.Toolbar };
        _btnBack = new IconButton(IconKind.Back, "Back (Alt+Left)");
        _btnForward = new IconButton(IconKind.Forward, "Forward (Alt+Right)");
        _btnReload = new IconButton(IconKind.Reload, "Reload (F5)");
        _btnHome = new IconButton(IconKind.Home, "Home (Alt+Home)");
        _address = new AddressBar();
        _btnTranslate = new IconButton(IconKind.Translate, "Translate this page");
        _btnStar = new IconButton(IconKind.Star, "Bookmark this page (Ctrl+D)");
        _btnDownloads = new IconButton(IconKind.Download, "Downloads (Ctrl+J)");
        _btnUpdate = new IconButton(IconKind.Update, "Check for updates");
        _btnSuspend = new IconButton(IconKind.Moon, "Put background tabs to sleep (frees memory)");
        _btnMenu = new IconButton(IconKind.Menu, "Menu");
        _toolbar.Controls.AddRange(new Control[]
        {
            _btnBack, _btnForward, _btnReload, _btnHome, _address,
            _btnTranslate, _btnStar, _btnDownloads, _btnUpdate, _btnSuspend, _btnMenu
        });
        _toolbar.Resize += (_, _) => LayoutToolbar();
        _toolbar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Separator);
            e.Graphics.DrawLine(pen, 0, _toolbar.Height - 1, _toolbar.Width, _toolbar.Height - 1);
        };

        _content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Field };

        _statusBar = new Panel { Dock = DockStyle.Bottom, Height = (int)(22 * K), BackColor = Theme.TitleBar };
        _statusLabel = new Label
        {
            Dock = DockStyle.Fill, ForeColor = Theme.TextMuted, TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding((int)(10 * K), 0, 0, 0), AutoEllipsis = true, Font = new Font("Segoe UI", 8.5f)
        };
        _memLabel = new Label
        {
            Dock = DockStyle.Right, Width = (int)(220 * K), ForeColor = Theme.TextMuted, TextAlign = ContentAlignment.MiddleRight,
            Padding = new Padding(0, 0, (int)(10 * K), 0), Font = new Font("Segoe UI", 8.5f)
        };
        _statusBar.Controls.Add(_statusLabel);
        _statusBar.Controls.Add(_memLabel);

        // Dock order: fill first, then edges (WinForms docks in reverse order of addition).
        Controls.Add(_content);
        Controls.Add(_statusBar);
        Controls.Add(_toolbar);
        Controls.Add(_strip);

        _btnBack.Click += (_, _) => Current?.GoBack();
        _btnForward.Click += (_, _) => Current?.GoForward();
        _btnReload.Click += (_, _) => { if (Current?.IsLoading == true) Current.Stop(); else Current?.Reload(); };
        _btnHome.Click += (_, _) => GoHome();
        _btnTranslate.Click += (_, _) => TranslateCurrentPage();
        _btnStar.Click += (_, _) => ToggleBookmark();
        _btnDownloads.Click += (_, _) => OpenInternal("downloads");
        _btnUpdate.Click += async (_, _) => await UpdateButtonAsync();
        _btnSuspend.Click += (_, _) => SuspendOtherTabs();
        _btnMenu.Click += (_, _) => ShowMenu();
        _address.Submitted += async (text, search) =>
        {
            if (Current == null) await NewTabAsync(null);
            var engine = string.IsNullOrWhiteSpace(S.SearchEngine) ? "https://duckduckgo.com/?q=" : S.SearchEngine;
            Current?.Navigate(search ? engine + Uri.EscapeDataString(text.Trim()) : text, S.SearchEngine);
            Current?.WebView?.Focus();
        };
        _address.SuggestionProvider = text => AddressSuggestions.Build(text, _store.History, _store.Bookmarks.Concat(_store.Favorites));
        Move += (_, _) => _address.HideSuggestions();
        Resize += (_, _) => _address.HideSuggestions();
        Deactivate += (_, _) => _address.HideSuggestions();
        Move += (_, _) => _toast?.HideNow();
        Resize += (_, _) => _toast?.HideNow();

        _memTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        _memTimer.Tick += (_, _) => UpdateMemoryLabel();
        _memTimer.Start();

        _suspendTimer = new System.Windows.Forms.Timer { Interval = 30_000 };
        _suspendTimer.Tick += (_, _) => AutoSuspendIdleTabs();
        _suspendTimer.Start();

        _broadcastTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _broadcastTimer.Tick += (_, _) => { _broadcastTimer.Stop(); BroadcastState(); };

        _statusClearTimer = new System.Windows.Forms.Timer { Interval = 6000 };
        _statusClearTimer.Tick += (_, _) => { _statusClearTimer.Stop(); _statusLabel.Text = ""; };

        Load += async (_, _) => await OnLoadedAsync();
        FormClosing += (_, e) => ConfirmClose(e);
        Resize += (_, _) => _strip.Invalidate();
    }

    // =====================================================================
    // Window chrome: tab strip acts as the title bar
    // =====================================================================

    private const int WM_NCCALCSIZE = 0x83, WM_NCHITTEST = 0x84;
    private const int HTCLIENT = 1, HTCAPTION = 2, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct NCCALCSIZE_PARAMS { public RECT R0, R1, R2; public IntPtr Pos; }

    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int dark = 1;
            DwmSetWindowAttribute(Handle, 20, ref dark, 4); // DWMWA_USE_IMMERSIVE_DARK_MODE
            int border = Theme.FieldBorder.R | (Theme.FieldBorder.G << 8) | (Theme.FieldBorder.B << 16);
            DwmSetWindowAttribute(Handle, 34, ref border, 4); // DWMWA_BORDER_COLOR (Win11)
        }
        catch { }
        // Recalculate the frame so WM_NCCALCSIZE below takes effect.
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0020 | 0x0002 | 0x0001 | 0x0004);
    }

    private int ResizeBorderY()
    {
        uint dpi = (uint)DeviceDpi;
        return GetSystemMetricsForDpi(33, dpi) + GetSystemMetricsForDpi(92, dpi); // SM_CYSIZEFRAME + SM_CXPADDEDBORDER
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
        {
            // Keep the standard resize borders on the sides/bottom but drop the caption.
            var p = Marshal.PtrToStructure<NCCALCSIZE_PARAMS>(m.LParam);
            int top = p.R0.Top;
            base.WndProc(ref m);
            p = Marshal.PtrToStructure<NCCALCSIZE_PARAMS>(m.LParam);
            p.R0.Top = top + (IsZoomed(Handle) ? ResizeBorderY() : 0);
            Marshal.StructureToPtr(p, m.LParam, false);
            m.Result = IntPtr.Zero;
            return;
        }

        if (m.Msg == WM_NCHITTEST)
        {
            base.WndProc(ref m);
            if ((int)m.Result != HTCLIENT) return;
            var screen = new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16)));
            var pt = PointToClient(screen);
            if (!IsZoomed(Handle) && pt.Y < (int)(5 * K))
            {
                m.Result = pt.X < (int)(14 * K) ? HTTOPLEFT : pt.X > ClientSize.Width - (int)(14 * K) ? HTTOPRIGHT : HTTOP;
                return;
            }
            if (_strip.Visible && pt.Y < _strip.Bottom && !_strip.IsInteractive(pt))
                m.Result = HTCAPTION;
            return;
        }

        base.WndProc(ref m);
    }

    // =====================================================================
    // Layout
    // =====================================================================

    private void LayoutToolbar()
    {
        float k = K;
        int bw = (int)(36 * k), bh = (int)(34 * k), gap = (int)(2 * k);
        int y = (_toolbar.Height - bh) / 2;
        int x = (int)(8 * k);
        foreach (var b in new[] { _btnBack, _btnForward, _btnReload, _btnHome })
        {
            b.SetBounds(x, y, bw, bh);
            x += bw + gap;
        }
        x += (int)(8 * k);

        var right = new[] { _btnTranslate, _btnStar, _btnDownloads, _btnUpdate, _btnSuspend, _btnMenu };
        int rx = _toolbar.Width - (int)(8 * k) - right.Length * (bw + gap);
        for (int i = 0; i < right.Length; i++)
            right[i].SetBounds(rx + (int)(8 * k) + i * (bw + gap), y, bw, bh);

        int ah = (int)(36 * k);
        _address.SetBounds(x, (_toolbar.Height - ah) / 2, Math.Max(120, rx - x), ah);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        _strip.Height = (int)(42 * K);
        _toolbar.Height = (int)(48 * K);
        _statusBar.Height = (int)(22 * K);
        LayoutToolbar();
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            var ico = Path.Combine(AppContext.BaseDirectory, "whitetide.ico");
            if (File.Exists(ico)) return new Icon(ico);
        }
        catch { }
        return SystemIcons.Application;
    }

    // =====================================================================
    // Startup
    // =====================================================================

    private async Task OnLoadedAsync()
    {
        LayoutToolbar();
        UpdateUpdateButton();
        try
        {
            BrowserTab.SavePasswords = S.SavePasswords;
            _env = await CreateEnvironmentAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                "Microsoft Edge WebView2 could not start.\n\n" + ex.Message +
                "\n\nInstall the Microsoft Edge WebView2 Runtime and try again.",
                "White Tide", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        // After an import restart, show the result on the Passwords settings.
        var importNote = Keychain.StartupMessage;
        var first = _startUrl ?? (!string.IsNullOrEmpty(importNote) ? BrowserTab.HomeUrl + "#settings/passwords"
                                  : string.IsNullOrWhiteSpace(S.HomeUrl) ? BrowserTab.HomeUrl : S.HomeUrl);
        await NewTabAsync(first);
        UpdateMemoryLabel();
        if (!string.IsNullOrEmpty(importNote)) SetStatus(importNote, sticky: true);

        if (_justUpdated) SetStatus($"White Tide was updated to v{Updater.CurrentVersion}.", sticky: true);

        AskDefaultBrowserOnce();
        _ = Task.Run(ExtensionStore.CleanUpLeftovers); // half-finished store installs

        if (S.CheckUpdatesOnStart)
        {
            await Task.Delay(4000);
            await CheckForUpdatesAsync(manual: false);
        }
    }

    /// <summary>
    /// Asks once, ever, whether to make White Tide the default browser. Skipped for dev/test builds
    /// and when it already is the default. Windows only lets the user set it, so Yes opens Settings.
    /// </summary>
    private void AskDefaultBrowserOnce()
    {
        if (S.AskedDefaultBrowser || !DefaultBrowser.IsInstalledCopy) return;
        try { if (DefaultBrowser.IsDefault()) return; } catch { return; }
        S.AskedDefaultBrowser = true;
        _store.MarkDirty("settings");

        var answer = MessageBox.Show(this,
            "Make White Tide your default browser?\n\n" +
            "Links you open from other apps will open in White Tide.\n\n" +
            "Windows will open Settings: click \"Set default\" at the top of the page.",
            "White Tide", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
        if (answer == DialogResult.Yes) DefaultBrowser.OpenSettings();
    }

    private async Task<CoreWebView2Environment> CreateEnvironmentAsync()
    {
        var userData = Path.Combine(DataStore.DataRoot, "WebView2Profile");
        Directory.CreateDirectory(userData);

        var options = new CoreWebView2EnvironmentOptions
        {
            AreBrowserExtensionsEnabled = true,
            // Memory-friendly flags, kept conservative so sites keep working. We deliberately do NOT
            // turn off site isolation or background networking: those make White Tide behave unlike a
            // standard Edge/Chrome, which both weakens security and can make site security checks
            // (e.g. Cloudflare) treat the browser as untrustworthy and fail.
            AdditionalBrowserArguments =
                "--renderer-process-limit=4 " +
                "--disable-breakpad " +
                "--disable-features=TranslateUI,MediaRouter,InterestFeedContentSuggestions,HeavyAdIntervention,HeavyAdPrivacyMitigations"
        };
        return await CoreWebView2Environment.CreateAsync(null, userData, options);
    }

    // =====================================================================
    // Tabs
    // =====================================================================

    private Task<BrowserTab> NewTabAsync(string? url = BrowserTab.HomeUrl)
    {
        CheckForUpdatesIfDue();
        return CreateTabAsync(url, _tabs.Count, activate: true);
    }

    /// <summary>Quietly checks for an update if automatic checks are on and the last check was long enough ago.</summary>
    private void CheckForUpdatesIfDue()
    {
        if (!S.CheckUpdatesOnStart || _updateBusy || _pendingUpdate != null) return;
        if (System.Environment.TickCount64 - _lastUpdateCheckAt < UpdateRecheckMs) return;
        _ = CheckForUpdatesAsync(manual: false);
    }

    private async Task<BrowserTab> CreateTabAsync(string? url, int index, bool activate)
    {
        var tab = new BrowserTab(this);
        index = Math.Clamp(index, 0, _tabs.Count);
        _tabs.Insert(index, tab);
        if (_selected >= index && _selected >= 0) _selected++;
        _content.Controls.Add(tab.View);
        _lastActive[tab] = DateTime.UtcNow;
        _strip.Tabs = _tabs;
        if (activate) SelectTab(index);
        else _strip.RefreshTabs();

        try
        {
            await tab.InitializeAsync();
            tab.ConfigureResourceBlocking(S.BlockAds, S.BlockImages, S.BlockMedia, S.BlockYouTubeAds);
            tab.SetForeground(tab == Current);
            if (url != null) tab.Navigate(url, S.SearchEngine);
            if (activate && tab == Current && (url == null || BrowserTab.IsHomeUrl(url))) tab.WebView?.Focus();
        }
        catch (Exception ex)
        {
            SetStatus("Couldn't open tab: " + ex.Message);
        }
        SyncUi();
        return tab;
    }

    private void SelectTab(int index)
    {
        if (index < 0 || index >= _tabs.Count) return;
        var previous = Current;
        _selected = index;
        var tab = _tabs[index];
        tab.View.Visible = true;
        tab.View.BringToFront();
        // background the old tab before hiding its panel, so WebView2 sees the change
        if (previous != null && previous != tab) { previous.SetForeground(false); previous.View.Visible = false; }
        tab.SetForeground(true);
        _strip.SelectedIndex = index;
        _lastActive[tab] = DateTime.UtcNow;
        if (tab.IsSuspended) _ = tab.ResumeAsync();
        SyncUi();
        _strip.RefreshTabs();
    }

    private void CloseTab(BrowserTab tab)
    {
        int idx = _tabs.IndexOf(tab);
        if (idx < 0) return;
        bool wasCurrent = tab == Current;
        _tabs.RemoveAt(idx);
        _lastActive.Remove(tab);
        if (tab.KeepsDownloadsAlive)
        {
            // Closing the engine would lose track of the download: hide the tab until the download ends.
            tab.Park();
            _parked.Add(tab);
            SetStatus("Tab closed. Its download carries on (see Downloads, Ctrl+J).");
        }
        else
        {
            _content.Controls.Remove(tab.View);
            tab.Dispose();
        }

        if (_tabs.Count == 0)
        {
            _selected = -1;
            _ = NewTabAsync();
            return;
        }
        if (wasCurrent) { _selected = -1; SelectTab(Math.Min(idx, _tabs.Count - 1)); }
        else { if (idx < _selected) _selected--; _strip.SelectedIndex = _selected; }
        _strip.RefreshTabs();
    }

    private void SuspendOtherTabs()
    {
        int count = 0;
        foreach (var tab in _tabs)
        {
            if (tab == Current || tab.IsSuspended || tab.WebView == null || tab.KeepsDownloadsAlive) continue;
            try { if (tab.WebView.CoreWebView2?.IsDocumentPlayingAudio == true) continue; } catch { }
            tab.Suspend();
            count++;
        }
        SetStatus(count > 0 ? $"Put {count} background tab(s) to sleep to free memory." : "No background tabs to put to sleep.");
        UpdateMemoryLabel();
    }

    private void AutoSuspendIdleTabs()
    {
        if (!S.AutoSuspend) return;
        var cutoff = DateTime.UtcNow.AddMinutes(-Math.Max(1, S.AutoSuspendMinutes));
        foreach (var tab in _tabs)
        {
            if (tab == Current || tab.IsSuspended || tab.WebView == null) continue;
            if (tab.ShouldStayAwake) continue;
            if (_lastActive.TryGetValue(tab, out var last) && last < cutoff) tab.Suspend();
        }
    }

    private void SyncUi()
    {
        var tab = Current;
        if (tab == null)
        {
            _address.SetUrl("");
            Text = "White Tide";
            return;
        }
        _address.SetUrl(tab.IsHome ? "" : tab.Url);
        Text = tab.IsHome ? "White Tide" : $"{tab.Title} - White Tide";
        _btnBack.Enabled = tab.CanGoBack;
        _btnForward.Enabled = tab.CanGoForward;
        _btnReload.Icon = tab.IsLoading ? IconKind.Stop : IconKind.Reload;
        _btnReload.SetTooltip(tab.IsLoading ? "Stop (Esc)" : "Reload (F5)");

        bool web = tab.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !tab.IsHome;
        bool marked = web && _store.IsBookmarked(tab.Url);
        _btnStar.Enabled = web;
        _btnStar.Icon = marked ? IconKind.StarFilled : IconKind.Star;
        _btnStar.IconColor = marked ? Theme.Gold : null;
        _btnStar.SetTooltip(marked ? "Remove bookmark (Ctrl+D)" : "Bookmark this page (Ctrl+D)");
        UpdateTranslateButton(tab, web);
        _btnDownloads.Badge = _store.Downloads.Any(d => d.State == "inprogress");

        SetFullscreen(tab.WebView?.CoreWebView2?.ContainsFullScreenElement == true);
    }

    private void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        _fullscreen = on;
        if (on)
        {
            _preFullscreenState = WindowState;
            _strip.Visible = _toolbar.Visible = _statusBar.Visible = false;
            WindowState = FormWindowState.Maximized;
        }
        else
        {
            _strip.Visible = _toolbar.Visible = _statusBar.Visible = true;
            WindowState = _preFullscreenState;
        }
    }

    private void GoHome()
    {
        var target = string.IsNullOrWhiteSpace(S.HomeUrl) ? BrowserTab.HomeUrl : S.HomeUrl;
        if (Current == null) _ = NewTabAsync(target);
        else Current.Navigate(target, S.SearchEngine);
    }

    /// <summary>Open a start-page section (bookmarks, history, downloads, extensions, settings).</summary>
    private void OpenInternal(string section)
    {
        var url = BrowserTab.HomeUrl + "#" + section;
        if (Current != null && Current.IsHome && !Current.IsSuspended) Current.Navigate(url, S.SearchEngine);
        else _ = NewTabAsync(url);
    }

    private void ToggleBookmark()
    {
        var tab = Current;
        if (tab == null || tab.IsHome || !tab.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
        bool added = _store.ToggleBookmark(tab.Url, tab.Title);
        SetStatus(added ? "Bookmarked: " + tab.Title : "Bookmark removed.");
        SyncUi();
        BroadcastSoon();
        ShowBookmarkToast(added, tab);
    }

    /// <summary>A short "Bookmarked" bubble under the star, so Ctrl+D visibly did something.</summary>
    private void ShowBookmarkToast(bool added, BrowserTab tab)
    {
        string site;
        try { site = new Uri(tab.Url).Host; if (site.StartsWith("www.")) site = site[4..]; }
        catch { site = tab.Url; }
        string title = string.IsNullOrWhiteSpace(tab.Title) ? site : tab.Title;
        _toast ??= new Toast();
        if (added)
            _toast.ShowUnder(_btnStar, IconKind.StarFilled, Theme.Gold, "Bookmarked " + site, title);
        else
            _toast.ShowUnder(_btnStar, IconKind.Star, Theme.TextMuted, "Bookmark removed", site);
    }

    // =====================================================================
    // ITabHost
    // =====================================================================

    public void TabChanged(BrowserTab tab)
    {
        if (tab == Current) SyncUi();
        _strip.RefreshTabs();
    }

    public void TabCloseRequested(BrowserTab tab)
    {
        if (IsDisposed) return;
        BeginInvoke(() => { if (_tabs.Contains(tab)) CloseTab(tab); });
    }

    public void TabStatus(BrowserTab tab, string message)
    {
        if (tab == Current) SetStatus(message, sticky: true);
    }

    public void TabNavigated(BrowserTab tab)
    {
        if (!tab.IsHome && tab.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            _store.AddHistory(tab.Url, tab.Title);
            BroadcastSoon();
        }
        if (tab == Current) SyncUi();
    }

    public async Task<BrowserTab> TabPopupAsync(BrowserTab opener)
    {
        int idx = _tabs.IndexOf(opener);
        return await CreateTabAsync(null, idx < 0 ? _tabs.Count : idx + 1, activate: true);
    }

    public void TabDownload(BrowserTab tab, CoreWebView2DownloadOperation op)
    {
        long total = (long)(op.TotalBytesToReceive ?? 0);
        var item = _store.AddDownload(op.Uri, op.ResultFilePath, total);
        _downloadOps[item.Id] = (op, tab);
        CrashLog.Write($"Download started: {Path.GetFileName(op.ResultFilePath)} from {CrashLog.Site(op.Uri)} ({TotalSize(total)})");
        SetStatus("Downloading " + Path.GetFileName(op.ResultFilePath) + "...");
        // A tab opened just to retry a download: once the file is coming, close it and go back.
        if (tab.ReturnAfterDownload is { } back)
        {
            tab.ReturnAfterDownload = null;
            BeginInvoke(() =>
            {
                if (!_tabs.Contains(tab)) return;
                CloseTab(tab);
                int i = _tabs.IndexOf(back);
                if (i >= 0) SelectTab(i);
            });
        }
        DateTime lastPush = DateTime.MinValue;
        op.BytesReceivedChanged += (_, _) =>
        {
            item.Received = op.BytesReceived;
            item.Total = (long)(op.TotalBytesToReceive ?? 0);
            if ((DateTime.UtcNow - lastPush).TotalMilliseconds > 500)
            {
                lastPush = DateTime.UtcNow;
                BroadcastSoon();
            }
        };
        op.StateChanged += (_, _) =>
        {
            item.State = op.State switch
            {
                CoreWebView2DownloadState.Completed => "completed",
                CoreWebView2DownloadState.Interrupted => "interrupted",
                _ => "inprogress"
            };
            item.Path = op.ResultFilePath;
            item.Received = op.BytesReceived;
            string name = Path.GetFileName(item.Path);
            if (item.State == "interrupted")
            {
                var why = op.InterruptReason;
                item.Reason = DescribeInterrupt(why);
                try { item.CanResume = op.CanResume; } catch { item.CanResume = false; }
                CrashLog.Write($"Download stopped: {name} from {CrashLog.Site(item.Url)} at {FormatSize(item.Received)} of {TotalSize(item.Total)}: {why}" +
                               (item.CanResume ? " (can resume)" : ""));
                SetStatus(why == CoreWebView2DownloadInterruptReason.UserPaused ? "Paused " + name
                        : why == CoreWebView2DownloadInterruptReason.UserCanceled ? "Cancelled " + name
                        : $"Download failed: {name} ({item.Reason})");
            }
            else
            {
                item.Reason = "";
                item.CanResume = false;
                if (item.State == "completed")
                {
                    CrashLog.Write($"Download finished: {name} ({FormatSize(item.Received)})");
                    SetStatus("Downloaded " + name);
                }
            }
            _store.MarkDirty("downloads");
            ReleaseParkedTabs();
            SyncUi();
            BroadcastSoon();
        };
        SyncUi();
        BroadcastSoon();
    }

    // ---- downloads: resume, retry, cancel; tabs kept alive for them ----

    /// <summary>The engine's handle on each download started this session, and the tab it belongs to.</summary>
    private readonly Dictionary<int, (CoreWebView2DownloadOperation Op, BrowserTab Tab)> _downloadOps = new();
    /// <summary>Tabs closed while downloading: out of sight, engine kept until the download ends.</summary>
    private readonly List<BrowserTab> _parked = new();
    private bool _closeConfirmed, _engineStopped;

    private void ReleaseParkedTabs()
    {
        foreach (var tab in _parked.ToArray())
        {
            if (tab.KeepsDownloadsAlive) continue;
            _parked.Remove(tab);
            BeginInvoke(() => { _content.Controls.Remove(tab.View); tab.Dispose(); });
        }
    }

    private int RunningDownloads => _store.Downloads.Count(d => d.State == "inprogress");

    /// <summary>Before White Tide closes or restarts: true if nothing is downloading, or the person says go ahead.</summary>
    private bool ConfirmStopDownloads(string action)
    {
        int n = RunningDownloads;
        if (n == 0 || _engineStopped) return true;
        var first = _store.Downloads.First(d => d.State == "inprogress");
        string what = n == 1
            ? $"\"{Path.GetFileName(first.Path)}\" is still downloading ({FormatSize(first.Received)}{(first.Total > 0 ? " of " + FormatSize(first.Total) : "")})."
            : $"{n} files are still downloading.";
        return MessageBox.Show(this, $"{what}\n\n{action} will stop {(n == 1 ? "it" : "them")}, and {(n == 1 ? "it" : "they")} will have to start over.\n\n{action} anyway?",
            "White Tide", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    private void ConfirmClose(FormClosingEventArgs e)
    {
        // Ask for any close (the X, Alt+F4, the taskbar, another program's close message), but never hold up Windows shutting down.
        bool canAsk = e.CloseReason is not (CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing);
        if (!_closeConfirmed && canAsk && !ConfirmStopDownloads("Closing White Tide"))
        {
            e.Cancel = true;
            return;
        }
        Cleanup();
    }

    private void DownloadAction(string type, int id)
    {
        var d = _store.Downloads.FirstOrDefault(x => x.Id == id);
        if (d == null) return;
        _downloadOps.TryGetValue(id, out var entry);
        var op = entry.Op;
        try
        {
            switch (type)
            {
                case "cancelDownload":
                    if (op != null && d.State != "completed") op.Cancel();
                    break;
                case "pauseDownload":
                    if (op != null && d.State == "inprogress") op.Pause();
                    break;
                case "resumeDownload":
                    if (op != null && op.CanResume)
                    {
                        op.Resume();
                        CrashLog.Write($"Download resumed: {Path.GetFileName(d.Path)}");
                        break;
                    }
                    goto case "retryDownload";
                case "retryDownload":
                    if (!d.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) { SetStatus("That download can't be retried. Download it again from the site."); break; }
                    CrashLog.Write($"Download retried from the start: {Path.GetFileName(d.Path)} from {CrashLog.Site(d.Url)}");
                    if (op != null) { entry.Tab.ForgetDownload(op); _downloadOps.Remove(id); }
                    _store.Downloads.Remove(d);
                    _store.MarkDirty("downloads");
                    _ = RetryDownloadAsync(d.Url);
                    ReleaseParkedTabs();
                    break;
            }
        }
        catch (Exception ex) { SetStatus("Couldn't change that download: " + ex.Message); }
        BroadcastSoon();
    }

    /// <summary>Starts a download again: opens its link in a tab that closes itself once the file is coming.</summary>
    private async Task RetryDownloadAsync(string url)
    {
        SetStatus("Starting the download again...");
        var back = Current;
        var tab = await CreateTabAsync(null, _tabs.Count, activate: true);
        tab.ReturnAfterDownload = back;
        tab.Navigate(url, S.SearchEngine);
    }

    public void TabEngineStopped(BrowserTab tab)
    {
        if (_engineStopped || IsDisposed) return;
        _engineStopped = true;
        // The engine took its downloads with it, and won't report that itself.
        foreach (var d in _store.Downloads.Where(d => d.State == "inprogress"))
        {
            d.State = "interrupted";
            d.Reason = "The browser engine crashed";
            d.CanResume = false;
            CrashLog.Write($"Download stopped: {Path.GetFileName(d.Path)} from {CrashLog.Site(d.Url)} at {FormatSize(d.Received)} of {TotalSize(d.Total)}: engine crashed");
        }
        _store.MarkDirty("downloads");
        SyncUi();
        BroadcastSoon();
        BeginInvoke(() =>
        {
            var answer = MessageBox.Show(this,
                "White Tide's browser engine stopped unexpectedly, so pages can't load until White Tide restarts.\n\n" +
                "The details were saved to White Tide's log (Support page).\n\nRestart White Tide now?",
                "White Tide", MessageBoxButtons.YesNo, MessageBoxIcon.Error);
            if (answer == DialogResult.Yes) RestartWhiteTide();
        });
    }

    private static string DescribeInterrupt(CoreWebView2DownloadInterruptReason r) => r switch
    {
        CoreWebView2DownloadInterruptReason.UserPaused => "Paused",
        CoreWebView2DownloadInterruptReason.UserCanceled => "Cancelled",
        CoreWebView2DownloadInterruptReason.UserShutdown => "Stopped because its tab or White Tide closed",
        CoreWebView2DownloadInterruptReason.NetworkFailed or CoreWebView2DownloadInterruptReason.NetworkDisconnected
            => "The internet connection dropped",
        CoreWebView2DownloadInterruptReason.NetworkTimeout => "The site stopped responding",
        CoreWebView2DownloadInterruptReason.NetworkServerDown => "The site is down",
        CoreWebView2DownloadInterruptReason.ServerUnauthorized or CoreWebView2DownloadInterruptReason.ServerForbidden
            => "The site refused it (the link may have expired)",
        CoreWebView2DownloadInterruptReason.ServerNoRange => "The site can't continue a download, only restart it",
        CoreWebView2DownloadInterruptReason.ServerCertificateProblem => "The site's security certificate has a problem",
        CoreWebView2DownloadInterruptReason.ServerFailed or CoreWebView2DownloadInterruptReason.ServerBadContent or
        CoreWebView2DownloadInterruptReason.ServerUnexpectedResponse or CoreWebView2DownloadInterruptReason.ServerContentLengthMismatch or
        CoreWebView2DownloadInterruptReason.ServerCrossOriginRedirect or CoreWebView2DownloadInterruptReason.NetworkInvalidRequest
            => "The site stopped sending it",
        CoreWebView2DownloadInterruptReason.FileNoSpace => "Not enough disk space",
        CoreWebView2DownloadInterruptReason.FileTooLarge => "Too big for that drive (it may be formatted FAT32, which stops at 4 GB)",
        CoreWebView2DownloadInterruptReason.FileAccessDenied => "Windows wouldn't let it save to that folder",
        CoreWebView2DownloadInterruptReason.FileNameTooLong => "The file name is too long",
        CoreWebView2DownloadInterruptReason.FileMalicious or CoreWebView2DownloadInterruptReason.FileBlockedByPolicy or
        CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed => "Blocked as unsafe",
        CoreWebView2DownloadInterruptReason.DownloadProcessCrashed => "The browser engine crashed",
        _ => "Couldn't save the file"
    };

    private static string TotalSize(long bytes) => bytes > 0 ? FormatSize(bytes) : "unknown size";

    private static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return $"{v:0.#} {u[i]}";
    }

    // =====================================================================
    // Start page <-> browser messages
    // =====================================================================

    private static readonly JsonSerializerOptions CamelJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private void BroadcastSoon()
    {
        _broadcastTimer.Stop();
        _broadcastTimer.Start();
    }

    private string BuildStateJson() => JsonSerializer.Serialize(new
    {
        type = "state",
        version = Updater.CurrentVersion,
        settings = S,
        defaultUpdateFeed = Updater.DefaultFeed,
        translate = new { languages = TranslateLanguageList(), target = TranslateTarget, windows = Translator.DefaultTarget() },
        support = new { key = SupportKey, windows = WindowsVersionText, log = CrashLog.Tail() },
        favorites = _store.Favorites,
        bookmarks = _store.Bookmarks,
        history = _store.History.Take(400),
        downloads = _store.Downloads,
        update = new
        {
            status = _updateStatus,
            message = _updateMessage,
            version = _pendingUpdate?.Version,
            notes = _pendingUpdate?.Notes
        }
    }, CamelJson);

    /// <summary>Web3Forms key baked in at build time (SupportKey in the .csproj); empty if Support isn't set up.</summary>
    private static string SupportKey =>
        typeof(MainForm).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "SupportKey")?.Value ?? "";

    private static string WindowsVersionText
    {
        get
        {
            var v = System.Environment.OSVersion.Version;
            var name = v.Major == 10 ? (v.Build >= 22000 ? "11" : "10") : v.ToString();
            return $"Windows {name} (build {v.Build}), {(System.Environment.Is64BitOperatingSystem ? "64" : "32")}-bit";
        }
    }

    private void BroadcastState()
    {
        var json = BuildStateJson();
        foreach (var t in _tabs)
            if (t.IsHome && !t.IsSuspended) t.PostJson(json);
    }

    public async void TabWebMessage(BrowserTab tab, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var msg = doc.RootElement;
        if (msg.ValueKind != JsonValueKind.Object) return;
        string Str(string name) => msg.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        switch (Str("type"))
        {
            case "ready":
                tab.PostJson(BuildStateJson());
                return;

            case "setSetting":
                ApplySetting(Str("key"), msg.TryGetProperty("value", out var val) ? val : default);
                break;

            case "addFavorite":
            {
                var url = Str("url").Trim();
                if (url.Length == 0) return;
                if (!url.Contains("://")) url = "https://" + url;
                if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return;
                var title = Str("title").Trim();
                _store.Favorites.Add(new LinkItem { Url = u.AbsoluteUri, Title = title.Length > 0 ? title : u.Host.Replace("www.", "") });
                _store.MarkDirty("favorites");
                break;
            }
            case "removeFavorite":
                _store.Favorites.RemoveAll(f => DataStore.SameUrl(f.Url, Str("url")));
                _store.MarkDirty("favorites");
                break;
            case "resetFavorites":
                _store.Favorites.Clear();
                _store.Favorites.AddRange(DataStore.DefaultFavorites());
                _store.MarkDirty("favorites");
                break;

            case "removeBookmark":
                _store.Bookmarks.RemoveAll(b => DataStore.SameUrl(b.Url, Str("url")));
                _store.MarkDirty("bookmarks");
                SyncUi();
                break;

            case "removeHistory":
                _store.History.RemoveAll(h => DataStore.SameUrl(h.Url, Str("url")));
                _store.MarkDirty("history");
                break;
            case "clearHistory":
                _store.History.Clear();
                _store.MarkDirty("history");
                break;

            case "openDownload":
            case "showDownload":
            {
                if (!msg.TryGetProperty("id", out var idEl) || !idEl.TryGetInt32(out var id)) return;
                var d = _store.Downloads.FirstOrDefault(x => x.Id == id);
                if (d == null || !File.Exists(d.Path)) { SetStatus("That file is no longer there."); return; }
                try
                {
                    if (Str("type") == "openDownload")
                        Process.Start(new ProcessStartInfo { FileName = d.Path, UseShellExecute = true });
                    else
                        Process.Start("explorer.exe", $"/select,\"{d.Path}\"");
                }
                catch (Exception ex) { SetStatus("Couldn't open file: " + ex.Message); }
                return;
            }
            case "clearDownloads":
                foreach (var d in _store.Downloads.Where(d => d.State != "inprogress"))
                    if (_downloadOps.Remove(d.Id, out var gone)) gone.Tab.ForgetDownload(gone.Op);
                _store.Downloads.RemoveAll(d => d.State != "inprogress");
                _store.MarkDirty("downloads");
                ReleaseParkedTabs();
                break;

            case "cancelDownload":
            case "pauseDownload":
            case "resumeDownload":
            case "retryDownload":
                if (msg.TryGetProperty("id", out var dlEl) && dlEl.TryGetInt32(out var dlId)) DownloadAction(Str("type"), dlId);
                return;

            case "openLogFolder":
                try
                {
                    Directory.CreateDirectory(CrashLog.Folder);
                    if (File.Exists(CrashLog.FilePath)) Process.Start("explorer.exe", $"/select,\"{CrashLog.FilePath}\"");
                    else Process.Start("explorer.exe", $"\"{CrashLog.Folder}\"");
                }
                catch (Exception ex) { SetStatus("Couldn't open the log folder: " + ex.Message); }
                return;

            case "checkUpdate":
                await CheckForUpdatesAsync(manual: true);
                return;
            case "installUpdate":
                await InstallUpdateAsync();
                return;

            case "getExtensions":
                await SendExtensionsAsync(tab);
                return;
            case "addExtension":
                await AddExtensionAsync(tab);
                return;
            case "toggleExtension":
            case "removeExtension":
                await ChangeExtensionAsync(tab, Str("id"), Str("type") == "removeExtension",
                    msg.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True);
                return;

            case "clearData":
                await ClearBrowsingDataAsync();
                return;

            case "getImportSources":
            {
                var sources = await Task.Run(Importer.FindSources);
                _importSources = sources;
                tab.PostJson(JsonSerializer.Serialize(new { type = "importSources", items = sources.Select(x => new { id = x.Id, name = x.Name }) }, CamelJson));
                return;
            }
            case "import":
            {
                bool Flag(string n) => msg.TryGetProperty(n, out var f) && f.ValueKind == JsonValueKind.True;
                await ImportAsync(tab, Str("id"), Flag("bookmarks"), Flag("history"), Flag("passwords"), Flag("autofill"));
                return;
            }
            case "importPasswordsFile":
                await ImportPasswordFileAsync(tab);
                return;
            case "restartToFinishImport":
                RestartWhiteTide();
                return;
            case "getPasswords":
                await SendPasswordsAsync(tab);
                return;
            case "copyPassword":
                if (msg.TryGetProperty("id", out var pid) && pid.TryGetInt64(out var loginId)) await CopyPasswordAsync(loginId);
                return;

            case "suspendTabs":
                SuspendOtherTabs();
                return;
            default:
                return;
        }
        BroadcastSoon();
    }

    private void ApplySetting(string key, JsonElement value)
    {
        bool B() => value.ValueKind == JsonValueKind.True;
        string Str() => value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
        switch (key)
        {
            case "blockAds": S.BlockAds = B(); ApplyBlockingToAll(); break;
            case "blockYouTubeAds": S.BlockYouTubeAds = B(); ApplyBlockingToAll(); break;
            case "blockImages": S.BlockImages = B(); ApplyBlockingToAll(); break;
            case "blockMedia": S.BlockMedia = B(); ApplyBlockingToAll(); break;
            case "autoSuspend": S.AutoSuspend = B(); break;
            case "savePasswords":
                S.SavePasswords = BrowserTab.SavePasswords = B();
                foreach (var t in _tabs) t.ApplyPasswordSaving();
                break;
            case "autoSuspendMinutes":
                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var m)) S.AutoSuspendMinutes = Math.Clamp(m, 1, 240);
                break;
            case "searchEngine":
                var se = Str();
                if (se.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) S.SearchEngine = se;
                break;
            case "homeUrl":
                var h = Str().Trim();
                S.HomeUrl = h.Length == 0 ? "" : BrowserTab.NormalizeInput(h, S.SearchEngine);
                break;
            case "updateFeed": S.UpdateFeed = Str().Trim(); _pendingUpdate = null; _updateStatus = "idle"; UpdateUpdateButton(); break;
            case "checkUpdatesOnStart": S.CheckUpdatesOnStart = B(); break;
            default:
                if (!ApplyTranslateSetting(key, value)) return;
                break;
        }
        _store.MarkDirty("settings");
    }

    private void ApplyBlockingToAll()
    {
        foreach (var tab in _tabs) tab.UpdateBlocking(S.BlockAds, S.BlockImages, S.BlockMedia, S.BlockYouTubeAds);
    }

    // =====================================================================
    // Import from another browser
    // =====================================================================

    private List<ImportSource> _importSources = new();

    private async Task ImportAsync(BrowserTab tab, string id, bool bookmarks, bool history, bool passwords, bool autofill)
    {
        void Reply(bool ok, string message, bool restart = false) =>
            tab.PostJson(JsonSerializer.Serialize(new { type = "importResult", ok, message, restart }, CamelJson));

        var source = _importSources.FirstOrDefault(x => x.Id == id);
        if (source == null) { Reply(false, "Pick a browser to import from."); return; }
        if (!bookmarks && !history && !passwords && !autofill) { Reply(false, "Choose at least one thing to import."); return; }

        SetStatus($"Importing from {source.Name}...", sticky: true);
        var warnings = new List<string>();
        var staged = new StagedImport();
        int locked = 0;
        var result = await Task.Run(() =>
        {
            var r = Importer.Import(source, bookmarks, history);
            void Try(string what, Action a)
            {
                try { a(); } catch (Exception ex) { warnings.Add($"Couldn't read {what}: {ex.Message}"); }
            }
            if (passwords)
            {
                if (source.Kind == "chromium")
                    Try("passwords", () => { var l = Keychain.ReadChromiumLogins(source.ProfileDir); staged.Logins.AddRange(l.Logins); locked = l.Locked; });
                else
                    warnings.Add("Firefox keeps passwords in its own format: in Firefox open Passwords, choose \u22ef then Export passwords, and use \u201cImport a password file\u201d below.");
            }
            if (autofill)
                Try("form entries", () => staged.Autofill.AddRange(source.Kind == "chromium"
                    ? Keychain.ReadChromiumAutofill(source.ProfileDir) : Keychain.ReadFirefoxAutofill(source.ProfileDir)));
            return r;
        });
        warnings.InsertRange(0, result.Warnings);

        int b = _store.ImportBookmarks(result.Bookmarks);
        int h = _store.ImportHistory(result.History);
        _store.Flush();
        SyncUi();
        BroadcastState();

        bool restart = false;
        if (staged.Logins.Count + staged.Autofill.Count > 0)
        {
            try { Keychain.Stage(staged); restart = true; }
            catch (Exception ex) { warnings.Add("Couldn't prepare the passwords for import: " + ex.Message); }
        }

        var parts = new List<string>();
        if (bookmarks) parts.Add($"{b} bookmark{(b == 1 ? "" : "s")}");
        if (history) parts.Add($"{h} history entr{(h == 1 ? "y" : "ies")}");
        if (passwords && source.Kind == "chromium") parts.Add($"{staged.Logins.Count} password{(staged.Logins.Count == 1 ? "" : "s")}");
        if (autofill) parts.Add($"{staged.Autofill.Count} form entr{(staged.Autofill.Count == 1 ? "y" : "ies")}");
        var message = $"From {source.Name}: {string.Join(", ", parts)}.";
        if (restart) message += " Passwords and form entries are added to your keychain when White Tide restarts.";
        if (locked > 0)
            message += $" {locked} password{(locked == 1 ? " is" : "s are")} locked so that only {source.Name} can open {(locked == 1 ? "it" : "them")}: " +
                       $"export your passwords from {source.Name} to a file and use \u201cImport a password file\u201d below.";
        if (warnings.Count > 0) message += " " + string.Join(" ", warnings);
        SetStatus(restart ? "Import ready: restart White Tide to add the passwords." : message);
        Reply(warnings.Count == 0 || b + h + staged.Logins.Count + staged.Autofill.Count > 0, message, restart);
    }

    private async Task ImportPasswordFileAsync(BrowserTab tab)
    {
        void Reply(bool ok, string message, bool restart = false) =>
            tab.PostJson(JsonSerializer.Serialize(new { type = "importResult", ok, message, restart }, CamelJson));

        using var dlg = new OpenFileDialog
        {
            Title = "Choose a password export file",
            Filter = "Password export (*.csv)|*.csv|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) { Reply(true, "\u00a0"); return; }
        var path = dlg.FileName;
        try
        {
            var logins = await Task.Run(() => Keychain.ReadPasswordCsv(path));
            if (logins.Count == 0) { Reply(false, "No website passwords were found in that file."); return; }
            Keychain.Stage(new StagedImport { Logins = logins });
            SetStatus("Import ready: restart White Tide to add the passwords.");
            Reply(true, $"Found {logins.Count} password{(logins.Count == 1 ? "" : "s")} in {Path.GetFileName(path)}. " +
                        "They're added to your keychain when White Tide restarts. That file has your passwords in plain text, so delete it once you're done.", restart: true);
        }
        catch (Exception ex)
        {
            Reply(false, "Couldn't read that file: " + ex.Message);
        }
    }

    /// <summary>Restarts White Tide (used to finish a password import while the engine is closed).</summary>
    private void RestartWhiteTide()
    {
        if (!ConfirmStopDownloads("Restarting White Tide")) return;
        _closeConfirmed = true;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = System.Environment.ProcessPath ?? Application.ExecutablePath,
                Arguments = $"--wait-pid {System.Environment.ProcessId}",
                UseShellExecute = false,
            });
            Close();
        }
        catch (Exception ex) { _closeConfirmed = false; SetStatus("Couldn't restart: " + ex.Message); }
    }

    // =====================================================================
    // Saved passwords (the keychain)
    // =====================================================================

    private async Task SendPasswordsAsync(BrowserTab tab)
    {
        object payload;
        try
        {
            var list = await Task.Run(Keychain.ListSaved);
            payload = new { type = "passwords", items = list.Select(x => new { id = x.Id, site = x.Site, username = x.Username }), pending = Keychain.HasPending };
        }
        catch (Exception ex)
        {
            payload = new { type = "passwords", items = Array.Empty<object>(), pending = Keychain.HasPending, error = ex.Message };
        }
        tab.PostJson(JsonSerializer.Serialize(payload, CamelJson));
    }

    private System.Windows.Forms.Timer? _clipboardTimer;

    /// <summary>Copies a saved password straight to the clipboard (the start page never sees it) and clears it after 30 s.</summary>
    private async Task CopyPasswordAsync(long id)
    {
        string? password;
        try { password = await Task.Run(() => Keychain.GetSavedPassword(id)); }
        catch (Exception ex) { SetStatus("Couldn't read that password: " + ex.Message); return; }
        if (string.IsNullOrEmpty(password)) { SetStatus("Couldn't read that password."); return; }
        try { Clipboard.SetText(password); }
        catch { SetStatus("Couldn't use the clipboard right now. Try again."); return; }
        SetStatus("Password copied. It will be cleared from the clipboard in 30 seconds.");
        _clipboardTimer?.Dispose();
        _clipboardTimer = new System.Windows.Forms.Timer { Interval = 30_000 };
        _clipboardTimer.Tick += (_, _) =>
        {
            _clipboardTimer?.Stop();
            try { if (Clipboard.ContainsText() && Clipboard.GetText() == password) Clipboard.Clear(); } catch { }
        };
        _clipboardTimer.Start();
    }

    // =====================================================================
    // Extensions
    // =====================================================================

    private CoreWebView2Profile? AnyProfile() =>
        _tabs.Select(t => t.WebView?.CoreWebView2).FirstOrDefault(c => c != null)?.Profile;

    private async Task SendExtensionsAsync(BrowserTab tab, string? error = null)
    {
        object payload;
        try
        {
            var profile = AnyProfile() ?? throw new InvalidOperationException("No open tab.");
            var list = await profile.GetBrowserExtensionsAsync();
            payload = new { type = "extensions", items = list.Select(x => new { id = x.Id, name = x.Name, enabled = x.IsEnabled }), error };
        }
        catch (Exception ex)
        {
            payload = new { type = "extensions", items = Array.Empty<object>(), error = error ?? ex.Message };
        }
        tab.PostJson(JsonSerializer.Serialize(payload, CamelJson));
    }

    private async Task AddExtensionAsync(BrowserTab tab)
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Choose an unpacked extension folder (the one that contains manifest.json)",
            UseDescriptionForTitle = true
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string? error = null;
        try
        {
            if (!File.Exists(Path.Combine(dlg.SelectedPath, "manifest.json")))
                throw new InvalidOperationException("That folder has no manifest.json.");
            var profile = AnyProfile() ?? throw new InvalidOperationException("No open tab.");
            var ext = await profile.AddBrowserExtensionAsync(dlg.SelectedPath);
            SetStatus($"Added extension: {ext.Name}. Reload pages to use it.");
        }
        catch (Exception ex) { error = "Couldn't add extension: " + ex.Message; }
        await SendExtensionsAsync(tab, error);
    }

    private async Task ChangeExtensionAsync(BrowserTab tab, string id, bool remove, bool enable)
    {
        string? error = null;
        try
        {
            var profile = AnyProfile() ?? throw new InvalidOperationException("No open tab.");
            var ext = (await profile.GetBrowserExtensionsAsync()).FirstOrDefault(x => x.Id == id)
                      ?? throw new InvalidOperationException("Extension not found.");
            if (remove)
            {
                await ext.RemoveAsync();
                ExtensionStore.DeleteInstalled(id); // its files, if it came from a store
            }
            else await ext.EnableAsync(enable);
        }
        catch (Exception ex) { error = ex.Message; }
        await SendExtensionsAsync(tab, error);
    }

    // =====================================================================
    // Updates
    // =====================================================================

    private string UpdateFeed => string.IsNullOrWhiteSpace(S.UpdateFeed) ? Updater.DefaultFeed : S.UpdateFeed;

    private void UpdateUpdateButton()
    {
        _btnUpdate.Badge = _pendingUpdate != null;
        _btnUpdate.IconColor = _pendingUpdate != null ? Theme.Accent : null;
        _btnUpdate.SetTooltip(_pendingUpdate != null
            ? $"Update to v{_pendingUpdate.Version} (click to install)"
            : $"Check for updates (v{Updater.CurrentVersion})");
    }

    private async Task UpdateButtonAsync()
    {
        if (_updateBusy) return;
        if (_pendingUpdate == null) await CheckForUpdatesAsync(manual: true);
        if (_pendingUpdate != null) await InstallUpdateAsync();
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        _lastUpdateCheckAt = System.Environment.TickCount64;
        _updateStatus = "checking";
        _updateMessage = "Checking for updates...";
        if (manual) SetStatus(_updateMessage, sticky: true);
        BroadcastSoon();
        try
        {
            _pendingUpdate = await Updater.CheckAsync(UpdateFeed);
            if (_pendingUpdate != null)
            {
                _updateStatus = "available";
                _updateMessage = $"Version {_pendingUpdate.Version} is ready to install.";
                SetStatus($"Update v{_pendingUpdate.Version} is ready. Click the update button (cloud icon) to install.", sticky: true);
            }
            else
            {
                _updateStatus = "uptodate";
                _updateMessage = $"You're on the latest version (v{Updater.CurrentVersion}).";
                if (manual) SetStatus(_updateMessage);
            }
        }
        catch (Exception ex)
        {
            _updateStatus = "error";
            _updateMessage = "Couldn't check for updates: " + ex.Message;
            if (manual) SetStatus(_updateMessage, sticky: true);
        }
        finally
        {
            _updateBusy = false;
            UpdateUpdateButton();
            BroadcastSoon();
        }
    }

    private async Task InstallUpdateAsync()
    {
        var info = _pendingUpdate;
        if (info == null || _updateBusy) return;

        var prompt = $"Update White Tide from v{Updater.CurrentVersion} to v{info.Version}?" +
                     (string.IsNullOrWhiteSpace(info.Notes) ? "" : "\n\nWhat's new:\n" + info.Notes) +
                     "\n\nWhite Tide will restart. Your tabs will reopen on the start page.";
        if (MessageBox.Show(this, prompt, "White Tide update", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes)
            return;
        if (!ConfirmStopDownloads("Updating White Tide")) return;
        _closeConfirmed = true;

        _updateBusy = true;
        _updateStatus = "installing";
        _updateMessage = "Installing update...";
        BroadcastSoon();
        var progress = new Progress<int>(p => SetStatus($"Downloading update v{info.Version}... {p}%", sticky: true));
        try
        {
            if (Updater.CanSelfUpdate() && info.PackageLocation.Length > 0)
            {
                var staged = await Updater.StageAsync(info, progress);
                SetStatus("Installing update...", sticky: true);
                _store.Flush();
                Updater.ApplyAndRestart(staged);
            }
            else
            {
                await Updater.RunInstallerAsync(info, progress);
            }
            Close();
        }
        catch (Exception ex)
        {
            _closeConfirmed = false;
            _updateBusy = false;
            _updateStatus = "error";
            _updateMessage = "Update failed: " + ex.Message;
            SetStatus(_updateMessage, sticky: true);
            BroadcastSoon();
            MessageBox.Show(this, _updateMessage, "White Tide update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // =====================================================================
    // Menu, shortcuts, misc
    // =====================================================================

    private void ShowMenu()
    {
        var menu = new ContextMenuStrip { Renderer = new Theme.MenuRenderer(), ShowImageMargin = true, Font = new Font("Segoe UI", 9.5f) };
        ToolStripMenuItem Item(string text, Action onClick, string keys = "")
        {
            var mi = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = keys, ForeColor = Theme.Text, Padding = new Padding(0, 2, 0, 2) };
            mi.Click += (_, _) => onClick();
            return mi;
        }
        ToolStripMenuItem Check(string text, bool on, Action<bool> set)
        {
            var mi = new ToolStripMenuItem(text) { Checked = on, CheckOnClick = true, ForeColor = Theme.Text, Padding = new Padding(0, 2, 0, 2) };
            mi.CheckedChanged += (_, _) => { set(mi.Checked); _store.MarkDirty("settings"); ApplyBlockingToAll(); BroadcastSoon(); };
            return mi;
        }

        menu.Items.Add(Item("New tab", () => _ = NewTabAsync(), "Ctrl+T"));
        menu.Items.Add(Item("Put background tabs to sleep", SuspendOtherTabs));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Bookmarks", () => OpenInternal("bookmarks"), "Ctrl+Shift+O"));
        menu.Items.Add(Item("History", () => OpenInternal("history"), "Ctrl+H"));
        menu.Items.Add(Item("Downloads", () => OpenInternal("downloads"), "Ctrl+J"));
        menu.Items.Add(Item("Extensions", () => OpenInternal("extensions")));
        if (Current is { IsHome: false } t && t.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            menu.Items.Add(Item(t.IsTranslated ? "Show original (untranslated)" : "Translate page", TranslateCurrentPage));
        menu.Items.Add(Item("Settings", () => OpenInternal("settings")));
        menu.Items.Add(Item("Import from another browser...", () => OpenInternal("settings/import")));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Check("Block ads and trackers", S.BlockAds, v => S.BlockAds = v));
        menu.Items.Add(Check("Block YouTube ads", S.BlockYouTubeAds, v => S.BlockYouTubeAds = v));
        menu.Items.Add(Check("Block images (ultra-lite)", S.BlockImages, v => S.BlockImages = v));
        menu.Items.Add(Check("Block video and audio", S.BlockMedia, v => S.BlockMedia = v));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Developer tools", () => Current?.OpenDevTools(), "F12"));
        menu.Items.Add(Item(_pendingUpdate != null ? $"Install update v{_pendingUpdate.Version}" : "Check for updates",
            () => _ = UpdateButtonAsync()));
        menu.Items.Add(Item($"About White Tide (v{Updater.CurrentVersion})", () => OpenInternal("settings")));

        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        var at = _btnMenu.PointToScreen(new Point(_btnMenu.Width, _btnMenu.Height + (int)(4 * K)));
        menu.Show(at, ToolStripDropDownDirection.BelowLeft);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        HandleShortcut(keyData) || base.ProcessCmdKey(ref msg, keyData);

    /// <summary>Shortcut keys pressed while a web page has focus (the page's engine passes them here).</summary>
    public bool TabShortcut(BrowserTab tab, Keys keyData) => keyData != Keys.Escape && HandleShortcut(keyData);

    // ---- installing extensions from the Edge Add-ons / Chrome Web Store pages ----
    private bool _installingExtension;

    public void TabInstallExtension(BrowserTab tab, ExtensionStore.Store store, string id) =>
        _ = InstallFromStoreAsync(tab, store, id);

    private async Task InstallFromStoreAsync(BrowserTab tab, ExtensionStore.Store store, string id)
    {
        if (_installingExtension) { tab.PostStoreStatus("Already adding an extension, one moment..."); return; }
        _installingExtension = true;
        ExtensionStore.Downloaded? d = null;
        string storeName = ExtensionStore.StoreName(store);
        try
        {
            var profile = tab.WebView?.CoreWebView2?.Profile ?? AnyProfile()
                          ?? throw new InvalidOperationException("No open tab.");
            SetStatus($"Downloading extension from {storeName}...");
            d = await ExtensionStore.DownloadAsync(store, id, Environment.BrowserVersionString);
            var existing = (await profile.GetBrowserExtensionsAsync()).FirstOrDefault(x => x.Id == id);

            string access = d.AllSites ? "read and change your data on all websites"
                : d.Sites.Count > 0 ? "read and change your data on " + DescribeSites(d.Sites)
                : "";
            string text = $"Add \"{d.Name}\" to White Tide?\n\nFrom: {storeName}" +
                          (d.Version.Length > 0 ? $"\nVersion: {d.Version}" : "") +
                          (access.Length > 0 ? $"\n\nIt can {access}." : "") +
                          (existing != null ? "\n\nIt's already added. This replaces it with the store's current version." : "") +
                          "\n\nOnly add extensions you trust. Some extensions need Edge or Chrome features " +
                          "White Tide doesn't have (toolbar pop-ups, the sidebar) and may only partly work.";
            SetStatus("");
            if (MessageBox.Show(this, text, "Add extension", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button1) != DialogResult.Yes)
            {
                tab.PostStoreStatus("Not added.");
                return;
            }

            if (existing != null) await existing.RemoveAsync();
            string folder = ExtensionStore.Commit(d);
            d = null; // now the live copy: don't discard it below
            var ext = await profile.AddBrowserExtensionAsync(folder);
            SetStatus($"Added extension: {ext.Name}. Reload pages to use it.");
            tab.PostStoreStatus("Added. Reload open pages to use it. Manage it in Menu > Extensions.", done: true);
        }
        catch (Exception ex)
        {
            string msg = ex is HttpRequestException ? "couldn't download it (" + ex.Message + ")" : ex.Message;
            SetStatus("Couldn't add extension: " + msg);
            tab.PostStoreStatus("Couldn't add it: " + msg);
        }
        finally
        {
            if (d != null) ExtensionStore.Discard(d);
            _installingExtension = false;
        }
    }

    /// <summary>"amazon.com, walmart.com and 12 more sites" from match patterns like "*://*.amazon.com/*".</summary>
    private static string DescribeSites(List<string> patterns)
    {
        var hosts = patterns
            .Select(p => { int s = p.IndexOf("://", StringComparison.Ordinal); var h = s < 0 ? p : p[(s + 3)..]; int e = h.IndexOf('/'); return (e < 0 ? h : h[..e]).TrimStart('*', '.'); })
            .Where(h => h.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (hosts.Count == 0) return "some websites";
        if (hosts.Count <= 4) return string.Join(", ", hosts);
        return string.Join(", ", hosts.Take(3)) + $" and {hosts.Count - 3} more sites";
    }

    public bool TabConfirmRiskyDownload(BrowserTab tab, string fileName, string site)
    {
        string from = string.IsNullOrEmpty(site) ? "" : " from " + site;
        return MessageBox.Show(this,
            $"{fileName} is a program{from}.\n\n" +
            "Programs can make changes to your PC. Only keep it if you trust where it came from.\n\n" +
            "Keep this file?",
            "Download a program?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    private Keys _lastShortcut;
    private long _lastShortcutAt;

    private bool HandleShortcut(Keys keyData)
    {
        // The same key press can arrive from the page and from the window; act on it once.
        long now = System.Environment.TickCount64;
        if (keyData == _lastShortcut && now - _lastShortcutAt < 10) return true;
        bool handled = RunShortcut(keyData);
        if (handled) { _lastShortcut = keyData; _lastShortcutAt = now; }
        return handled;
    }

    private bool RunShortcut(Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.T: _ = NewTabAsync(); return true;
            case Keys.Control | Keys.W: case Keys.Control | Keys.F4: if (Current != null) CloseTab(Current); return true;
            case Keys.Control | Keys.L: case Keys.Alt | Keys.D: case Keys.F6: _address.FocusAndSelectAll(); return true;
            case Keys.Control | Keys.Tab: case Keys.Control | Keys.PageDown:
                if (_tabs.Count > 0) SelectTab((_selected + 1) % _tabs.Count); return true;
            case Keys.Control | Keys.Shift | Keys.Tab: case Keys.Control | Keys.PageUp:
                if (_tabs.Count > 0) SelectTab((_selected - 1 + _tabs.Count) % _tabs.Count); return true;
            case Keys.Control | Keys.D: ToggleBookmark(); return true;
            case Keys.Control | Keys.H: OpenInternal("history"); return true;
            case Keys.Control | Keys.J: OpenInternal("downloads"); return true;
            case Keys.Control | Keys.Shift | Keys.O: OpenInternal("bookmarks"); return true;
            case Keys.Alt | Keys.Home: GoHome(); return true;
            case Keys.F5: case Keys.Control | Keys.R: Current?.Reload(); return true;
            case Keys.Alt | Keys.Left: Current?.GoBack(); return true;
            case Keys.Alt | Keys.Right: Current?.GoForward(); return true;
            case Keys.F11:
                WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                return true;
        }
        if ((keyData & Keys.Modifiers) == Keys.Control)
        {
            var key = keyData & Keys.KeyCode;
            if (key >= Keys.D1 && key <= Keys.D8) { SelectTab(Math.Min(key - Keys.D1, _tabs.Count - 1)); return true; }
            if (key == Keys.D9) { SelectTab(_tabs.Count - 1); return true; }
        }
        if (keyData == Keys.Escape && !_address.IsEditing && Current?.IsLoading == true) { Current.Stop(); return true; }
        return false;
    }

    private void SetStatus(string text, bool sticky = false)
    {
        _statusLabel.Text = text;
        _statusClearTimer.Stop();
        if (!sticky && text.Length > 0) _statusClearTimer.Start();
    }

    private void UpdateMemoryLabel()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            double totalMb = proc.WorkingSet64 / 1048576.0;
            var myStart = proc.StartTime;
            foreach (var p in Process.GetProcessesByName("msedgewebview2"))
            {
                try { if (p.StartTime >= myStart.AddSeconds(-5)) totalMb += p.WorkingSet64 / 1048576.0; }
                catch { }
                finally { p.Dispose(); }
            }
            int awake = _tabs.Count(t => !t.IsSuspended);
            _memLabel.Text = $"RAM {totalMb:F0} MB  ·  {awake}/{_tabs.Count} tabs awake";
            _memLabel.ForeColor = totalMb > 1024 ? Color.FromArgb(240, 120, 110) : Theme.TextMuted;
        }
        catch { _memLabel.Text = ""; }
    }

    private async Task ClearBrowsingDataAsync()
    {
        if (MessageBox.Show(this,
                "Clear cookies, cache and site data?\n\nYou will be signed out of websites. Your bookmarks, history list and favorites stay.",
                "Clear browsing data", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        try
        {
            var profile = AnyProfile() ?? throw new InvalidOperationException("No open tab.");
            await profile.ClearBrowsingDataAsync();
            SetStatus("Browsing data cleared.");
        }
        catch (Exception ex) { SetStatus("Couldn't clear data: " + ex.Message); }
    }

    private void Cleanup()
    {
        _memTimer.Stop();
        _suspendTimer.Stop();
        _store.Flush();
        foreach (var tab in _tabs.Concat(_parked).ToArray())
            try { tab.Dispose(); } catch { }
        _tabs.Clear();
        _parked.Clear();
        CrashLog.Write("Closed normally");
    }
}
