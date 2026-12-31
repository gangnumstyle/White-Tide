using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LiteBrowser;

/// <summary>What a tab needs from the window that owns it.</summary>
public interface ITabHost
{
    CoreWebView2Environment Environment { get; }
    void TabChanged(BrowserTab tab);
    void TabStatus(BrowserTab tab, string message);
    void TabNavigated(BrowserTab tab);
    void TabWebMessage(BrowserTab tab, string json);
    void TabDownload(BrowserTab tab, CoreWebView2DownloadOperation op);
    Task<BrowserTab> TabPopupAsync(BrowserTab opener);
    void TabCloseRequested(BrowserTab tab);
    /// <summary>A shortcut key (Ctrl+L, Ctrl+T, ...) pressed while the page has focus. True if the browser used it.</summary>
    bool TabShortcut(BrowserTab tab, Keys keyData);
    /// <summary>A program or script file (.exe, .msi, ...) is about to download. True to keep it.</summary>
    bool TabConfirmRiskyDownload(BrowserTab tab, string fileName, string site);
    /// <summary>"Add to White Tide" was clicked on an extension's store page.</summary>
    void TabInstallExtension(BrowserTab tab, ExtensionStore.Store store, string id);
    /// <summary>The whole browser engine stopped (all tabs are blank until White Tide restarts).</summary>
    void TabEngineStopped(BrowserTab tab);
    /// <summary>A message from the page translator (web/inject/translate.js): "tr-page", "tr-req", ...</summary>
    void TabTranslateMessage(BrowserTab tab, System.Text.Json.JsonElement msg);
}

/// <summary>
/// A single browser tab. Wraps a WebView2 instance so we can suspend/resume it
/// to keep memory use down.
/// </summary>
public sealed class BrowserTab : IDisposable
{
    public const string HomeHost = "home.whitetide";
    public const string HomeOrigin = "https://" + HomeHost + "/";
    public const string HomeUrl = HomeOrigin + "start.html";

    private readonly ITabHost _host;

    /// <summary>Panel shown in the content area while this tab is selected.</summary>
    public Panel View { get; }
    public WebView2? WebView { get; private set; }

    public string Title { get; private set; } = "New Tab";
    public string Url { get; private set; } = "about:blank";
    public Image? Favicon { get; private set; }
    public bool IsLoading { get; private set; }
    public bool IsSuspended { get; private set; }
    public bool IsHome => IsHomeUrl(Url);
    /// <summary>
    /// The page is playing sound (also true while muted). Stays true through quiet moments while a
    /// video or song is still playing: WebView2 alone reports "not audible" after a second or two of silence.
    /// </summary>
    public bool IsPlayingAudio { get; private set; }
    private System.Windows.Forms.Timer? _quietCheck;

    // Any video/audio still playing with sound on: those on the page, plus the ones
    // web/inject/video-popout.js saw start (window.__wtMedia), which may not be on the page.
    private const string MediaPlayingScript =
        "(() => { try { const on = m => !!m && !m.paused && !m.ended && !m.muted && m.volume > 0 && m.readyState > 2;" +
        " if ([...document.querySelectorAll('video,audio')].some(on)) return true;" +
        " for (const r of (window.__wtMedia || [])) if (on(r.deref())) return true;" +
        " return false; } catch { return false; } })()";

    private void OnAudibleChanged(CoreWebView2 core)
    {
        bool audible;
        try { audible = core.IsDocumentPlayingAudio; } catch { return; }
        Trace($"audible={audible} {Url}");
        if (audible)
        {
            _quietCheck?.Stop();
            if (!IsPlayingAudio) { IsPlayingAudio = true; _host.TabChanged(this); }
            return;
        }
        if (!IsPlayingAudio) return;
        // Gone quiet: keep the icon while a video/song is still playing; check again every few seconds.
        _quietCheck ??= CreateQuietCheck();
        _quietCheck.Stop();
        _quietCheck.Start();
        _ = CheckStillPlayingAsync();
    }

    private System.Windows.Forms.Timer CreateQuietCheck()
    {
        var t = new System.Windows.Forms.Timer { Interval = 4000 };
        t.Tick += (_, _) => _ = CheckStillPlayingAsync();
        return t;
    }

    private bool _checkingQuiet;

    private async Task CheckStillPlayingAsync()
    {
        if (_checkingQuiet) return;
        _checkingQuiet = true;
        try
        {
            var core = WebView?.CoreWebView2;
            bool playing = false;
            if (core != null)
            {
                if (core.IsDocumentPlayingAudio) { _quietCheck?.Stop(); return; } // sound came back
                if (core.IsSuspended) return; // frozen in the background: nothing is playing anyway, decide later
                var result = await core.ExecuteScriptAsync(MediaPlayingScript);
                playing = result == "true";
                Trace($"quiet check: media playing={result} {Url}");
                if (core.IsDocumentPlayingAudio) { _quietCheck?.Stop(); return; }
            }
            if (!playing)
            {
                _quietCheck?.Stop();
                if (IsPlayingAudio) { IsPlayingAudio = false; _host.TabChanged(this); }
            }
        }
        catch
        {
            _quietCheck?.Stop();
            if (IsPlayingAudio) { IsPlayingAudio = false; _host.TabChanged(this); }
        }
        finally { _checkingQuiet = false; }
    }
    /// <summary>This tab's sound is muted. Kept across sleep/wake.</summary>
    public bool IsMuted { get; private set; }
    /// <summary>Show the speaker icon on the tab: it's playing sound, or it's muted.</summary>
    public bool ShowsAudioIcon => IsPlayingAudio || IsMuted;

    public void ToggleMute()
    {
        IsMuted = !IsMuted;
        try { if (WebView?.CoreWebView2 != null) WebView.CoreWebView2.IsMuted = IsMuted; } catch { }
        _host.TabChanged(this);
    }

    public static bool IsHomeUrl(string? url) =>
        url != null && url.StartsWith(HomeOrigin, StringComparison.OrdinalIgnoreCase);

    private string _suspendedUrl = "about:blank";
    private bool _isInitialized;
    private bool _filterRegistered;
    private bool _blockAds, _blockImages, _blockMedia;

    public BrowserTab(ITabHost host)
    {
        _host = host;
        View = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Field, Visible = false };
    }

    public async Task InitializeAsync()
    {
        if (_isInitialized || IsSuspended) return;
        _isInitialized = true;

        var webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Theme.Field
        };
        WebView = webView;
        View.Controls.Add(webView);

        await webView.EnsureCoreWebView2Async(_host.Environment);
        var core = webView.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping(HomeHost, Path.Combine(AppContext.BaseDirectory, "web"),
            CoreWebView2HostResourceAccessKind.DenyCors);
        if (IsMuted) core.IsMuted = true; // a muted tab stays muted after waking from sleep
        foreach (var script in new[] { PopoutScript, StoreScript, TranslateScript })
            if (script != null)
                try { await core.AddScriptToExecuteOnDocumentCreatedAsync(script); } catch { }
        WireEvents(webView);
        ApplySettings(core);
    }

    private void WireEvents(WebView2 webView)
    {
        var core = webView.CoreWebView2;
        webView.KeyDown += (_, e) =>
        {
            if (_host.TabShortcut(this, e.KeyData)) { e.Handled = true; e.SuppressKeyPress = true; }
        };

        core.DocumentTitleChanged += (_, _) =>
        {
            Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "New Tab" : core.DocumentTitle;
            _host.TabChanged(this);
        };

        core.IsDocumentPlayingAudioChanged += (_, _) =>
        {
            OnAudibleChanged(core);
        };

        core.IsMutedChanged += (_, _) =>
        {
            if (IsMuted == core.IsMuted) return;
            IsMuted = core.IsMuted;
            _host.TabChanged(this);
        };

        core.SourceChanged += (_, _) =>
        {
            Url = core.Source ?? "about:blank";
            _host.TabChanged(this);
        };

        core.NavigationStarting += (_, e) =>
        {
            // Dark behind White Tide's own start page (no white flash), white behind web pages
            // like every other browser (pages that don't set a background expect white).
            try { webView.DefaultBackgroundColor = IsHomeUrl(e.Uri) ? Theme.Field : Color.White; } catch { }
            IsLoading = true;
            PageLanguage = ""; IsTranslated = false; // a new page (this event is for the main page only)
            Trace($"nav start {e.Uri}");
            _host.TabChanged(this);
        };

        core.DOMContentLoaded += (_, _) =>
        {
            Trace($"dom ready {Url}");
            // White Tide's own start page is ready as soon as it's built; site icons on it
            // still downloading shouldn't keep the tab spinning.
            if (IsLoading && IsHome) { IsLoading = false; _host.TabChanged(this); }
        };

        core.NavigationCompleted += (_, e) =>
        {
            Trace($"nav done {Url} ok={e.IsSuccess}");
            IsLoading = false;
            _host.TabChanged(this);
            if (e.IsSuccess) _host.TabNavigated(this);
            // Sites like YouTube cancel the browser's navigation and load the page themselves; that's not an error.
            else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled &&
                     e.WebErrorStatus != CoreWebView2WebErrorStatus.ConnectionAborted)
                _host.TabStatus(this, $"Couldn't load page ({e.WebErrorStatus})");
        };

        core.FaviconChanged += async (_, _) =>
        {
            try
            {
                using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
                Image? img = null;
                if (stream != null && stream.Length > 0)
                {
                    var ms = new MemoryStream();
                    await stream.CopyToAsync(ms);
                    ms.Position = 0;
                    img = Image.FromStream(ms);
                }
                var old = Favicon;
                Favicon = img;
                old?.Dispose();
                _host.TabChanged(this);
            }
            catch { }
        };

        core.NewWindowRequested += async (_, e) =>
        {
            // Open links/popups in a new tab. Handing the new tab's CoreWebView2 back keeps
            // window.opener working, which sign-in popups rely on.
            var deferral = e.GetDeferral();
            try
            {
                var tab = await _host.TabPopupAsync(this);
                if (tab.WebView?.CoreWebView2 != null)
                    e.NewWindow = tab.WebView.CoreWebView2;
                e.Handled = true;
            }
            catch
            {
                e.Handled = true;
                if (!string.IsNullOrWhiteSpace(e.Uri)) core.Navigate(e.Uri);
            }
            finally { deferral.Complete(); }
        };

        core.StatusBarTextChanged += (_, _) => _host.TabStatus(this, core.StatusBarText ?? "");

        core.WebMessageReceived += (_, e) =>
        {
            // Only the built-in start page may talk to the browser...
            if (IsHomeUrl(e.Source))
            {
                try { _host.TabWebMessage(this, e.WebMessageAsJson); } catch { }
            }
            // ...apart from YouTube's one request: "click the ad's Skip button for me".
            else if (_blockYouTube && IsYouTubeHost(e.Source) && e.WebMessageAsJson == "{\"wt\":\"yt-skip\"}")
                _ = ClickYouTubeSkipAsync(core);
            // ...and an extension store page's "Add to White Tide" button. Which extension comes from
            // the page's own address, never from the message.
            else if (e.WebMessageAsJson == "{\"wt\":\"store-install\"}" && ExtensionStore.ParseStorePage(e.Source) is { } item)
                _host.TabInstallExtension(this, item.store, item.id);
            // ...and the page translator (web/inject/translate.js).
            else if (e.WebMessageAsJson.StartsWith("{\"wt\":\"tr-", StringComparison.Ordinal) && e.WebMessageAsJson.Length < 200_000 &&
                     e.Source.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(e.WebMessageAsJson);
                    if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
                        _host.TabTranslateMessage(this, doc.RootElement.Clone());
                }
                catch { }
            }
        };

        core.DownloadStarting += (_, e) =>
        {
            _downloads.Add(e.DownloadOperation);
            _host.TabDownload(this, e.DownloadOperation);
        };

        core.ProcessFailed += (_, e) => OnProcessFailed(e);

        // Program files (.exe, .msi, ...) from a site you haven't visited before are blocked by the
        // engine with no way to keep them. Ask instead, like other browsers' "Keep" button.
        try
        {
            core.SaveFileSecurityCheckStarting += (_, e) =>
            {
                string ext = (e.FileExtension ?? "").TrimStart('.').ToLowerInvariant();
                if (!RiskyExtensions.Contains(ext)) return; // ordinary files: the engine's normal rules
                var deferral = e.GetDeferral();
                string file = Path.GetFileName(e.FilePath ?? "") is { Length: > 0 } f ? f : "file." + ext;
                string site = e.DocumentOriginUri ?? "";
                try { if (Uri.TryCreate(site, UriKind.Absolute, out var u) && u.Host.Length > 0) site = u.Host; } catch { }
                webView.BeginInvoke(() =>
                {
                    try
                    {
                        if (_host.TabConfirmRiskyDownload(this, file, site)) e.SuppressDefaultPolicy = true;
                        else e.CancelSave = true;
                    }
                    catch { e.CancelSave = true; }
                    finally { deferral.Complete(); }
                });
            };
        }
        catch { } // older engine without this event: its own rules apply

        core.ContainsFullScreenElementChanged += (_, _) => _host.TabChanged(this);

        // window.close() from a popup (e.g. a finished sign-in window) closes its tab
        core.WindowCloseRequested += (_, _) => _host.TabCloseRequested(this);
    }

    /// <summary>The password keychain: the engine offers to save passwords and fills saved ones in.</summary>
    public static bool SavePasswords = true;

    public void ApplyPasswordSaving()
    {
        try
        {
            if (WebView?.CoreWebView2 is not { } core) return;
            core.Settings.IsPasswordAutosaveEnabled = SavePasswords;
            core.Settings.IsGeneralAutofillEnabled = SavePasswords;
        }
        catch { }
    }

    /// <summary>File types that can run code on the PC; downloading one asks first.</summary>
    private static readonly HashSet<string> RiskyExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "exe", "msi", "msix", "msixbundle", "appx", "appxbundle", "appinstaller", "bat", "cmd", "com", "scr", "pif",
        "ps1", "psm1", "vbs", "vbe", "js", "jse", "wsf", "wsh", "hta", "jar", "dll", "sys", "reg", "lnk", "url",
        "cpl", "msc", "msp", "application", "gadget", "inf", "scf", "settingcontent-ms", "library-ms", "iso", "img", "vhd", "vhdx"
    };

    private static void ApplySettings(CoreWebView2 core)
    {
        var s = core.Settings;
        s.IsStatusBarEnabled = false;
        s.AreDefaultScriptDialogsEnabled = true;
        s.IsWebMessageEnabled = true; // used only by the start page (checked by origin)
        s.AreDevToolsEnabled = true;
        s.IsSwipeNavigationEnabled = true;
        s.IsPasswordAutosaveEnabled = SavePasswords;
        s.IsGeneralAutofillEnabled = SavePasswords;
        s.IsZoomControlEnabled = true;
        s.AreBrowserAcceleratorKeysEnabled = true;
        try { s.IsReputationCheckingRequired = false; } catch { }
    }

    public void ConfigureResourceBlocking(bool blockAds, bool blockImages, bool blockMedia, bool blockYouTube)
    {
        UpdateBlocking(blockAds, blockImages, blockMedia, blockYouTube);
        if (WebView?.CoreWebView2 == null || _filterRegistered) return;
        _filterRegistered = true;

        var core = WebView.CoreWebView2;
        core.WebResourceRequested += (_, e) =>
        {
            var uri = e.Request.Uri ?? string.Empty;
            if (IsHomeUrl(uri)) return;
            if (ShouldBlock(uri, e.ResourceContext))
                e.Response = core.Environment.CreateWebResourceResponse(Stream.Null, 403, "Blocked", "Content-Type: text/plain");
        };
        SyncFilters();
    }

    // Only requests that match one of these patterns are sent to WebResourceRequested. Everything
    // else (page loads, video chunks, ...) goes straight through without a round trip to this app.
    private readonly HashSet<(string Pattern, CoreWebView2WebResourceContext Context)> _filters = new();

    private void SyncFilters()
    {
        var core = WebView?.CoreWebView2;
        if (core == null || !_filterRegistered) return;
        var want = new HashSet<(string, CoreWebView2WebResourceContext)>();
        if (_blockAds) foreach (var p in AdBlockList.FilterPatterns()) want.Add((p, CoreWebView2WebResourceContext.All));
        if (_blockYouTube) foreach (var m in YouTubeAdMarkers) want.Add(("*" + m + "*", CoreWebView2WebResourceContext.All));
        if (_blockImages) want.Add(("*", CoreWebView2WebResourceContext.Image));
        if (_blockMedia) want.Add(("*", CoreWebView2WebResourceContext.Media));
        try
        {
            foreach (var f in _filters.Except(want).ToList())
            {
                core.RemoveWebResourceRequestedFilter(f.Item1, f.Item2);
                _filters.Remove(f);
            }
            foreach (var f in want.Except(_filters).ToList())
            {
                core.AddWebResourceRequestedFilter(f.Item1, f.Item2);
                _filters.Add(f);
            }
        }
        catch { }
    }

    public void UpdateBlocking(bool blockAds, bool blockImages, bool blockMedia, bool blockYouTube)
    {
        _blockAds = blockAds;
        _blockImages = blockImages;
        _blockMedia = blockMedia;
        _blockYouTube = blockYouTube;
        SyncFilters();
        _ = SyncYouTubeScriptAsync();
    }

    private bool ShouldBlock(string uri, CoreWebView2WebResourceContext context)
    {
        if (_blockImages && context == CoreWebView2WebResourceContext.Image) return true;
        if (_blockMedia && context == CoreWebView2WebResourceContext.Media) return true;
        if (_blockYouTube && IsYouTubeAd(uri)) return true;
        return _blockAds && AdBlockList.IsBlocked(uri);
    }

    // ---- YouTube ad blocking ----
    // Network part: YouTube's ad and ad-tracking endpoints. Page part: web/inject/youtube-adblock.js,
    // which skips ads as they start (see the note at the top of that file for why it doesn't
    // remove them from YouTube's data) and asks for a real click on "Skip" (ClickYouTubeSkipAsync).
    private bool _blockYouTube;
    private string? _ytScriptId;
    private bool _ytScriptBusy, _ytScriptDirty;

    private static readonly string[] YouTubeAdMarkers =
    [
        "youtube.com/api/stats/ads", "youtube.com/pagead/", "youtube.com/ptracking",
        "youtube.com/get_midroll_info", "youtube.com/youtubei/v1/player/ad_break",
        "youtube.com/pcs/activeview", "youtube.com/api/stats/atr",
        "googleads.g.doubleclick.net", "static.doubleclick.net", "imasdk.googleapis.com",
        "googlesyndication.com", "/pagead/viewthroughconversion"
    ];

    private static bool IsYouTubeAd(string uri)
    {
        var lower = uri.ToLowerInvariant();
        foreach (var m in YouTubeAdMarkers) if (lower.Contains(m)) return true;
        return false;
    }

    private static bool IsYouTubeHost(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" &&
        (u.Host == "youtube.com" || u.Host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase));

    private DateTime _lastSkipClick;

    /// <summary>
    /// YouTube ignores clicks made by page scripts on its Skip button, so the browser clicks it
    /// itself (a real mouse click at the button's position). Only ever clicks the Skip button.
    /// </summary>
    private async Task ClickYouTubeSkipAsync(CoreWebView2 core)
    {
        if ((DateTime.UtcNow - _lastSkipClick).TotalMilliseconds < 350) return;
        _lastSkipClick = DateTime.UtcNow;
        try
        {
            var pos = await core.ExecuteScriptAsync(
                "(() => { const p = document.querySelector('#movie_player'); if (!p || !p.classList.contains('ad-showing')) return null;" +
                " const b = [...document.querySelectorAll('.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern, .ytp-ad-skip-button-slot button')]" +
                ".find(e => e.getClientRects().length); if (!b) return null; const r = b.getBoundingClientRect();" +
                " return [r.left + r.width / 2, r.top + r.height / 2]; })()");
            using var doc = System.Text.Json.JsonDocument.Parse(pos);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array) return;
            double x = doc.RootElement[0].GetDouble(), y = doc.RootElement[1].GetDouble();
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var type in new[] { "mouseMoved", "mousePressed", "mouseReleased" })
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    string.Format(inv, "{{\"type\":\"{0}\",\"x\":{1},\"y\":{2},\"button\":\"left\",\"clickCount\":1}}", type, x, y));
        }
        catch { }
    }

    // Scripts added to every page (each returns at once where it has nothing to do):
    // "Pop out" button on videos (web/inject/video-popout.js), the "Add to White Tide" button on
    // extension store pages (web/inject/store-install.js) and the page translator (web/inject/translate.js).
    private static string? _popoutScript, _storeScript, _translateScript;
    private static string? PopoutScript => _popoutScript ??= ReadInjectScript("video-popout.js");
    private static string? StoreScript => _storeScript ??= ReadInjectScript("store-install.js");
    private static string? TranslateScript => _translateScript ??= ReadInjectScript("translate.js");

    // ---- translation (see Translator.cs and web/inject/translate.js) ----
    /// <summary>The language the current page is in, as far as its script could tell ("" = not known).</summary>
    public string PageLanguage { get; set; } = "";
    /// <summary>The current page is showing a translation.</summary>
    public bool IsTranslated { get; set; }
    /// <summary>
    /// After you translate a page, later pages in the same language in this tab are translated too
    /// (like other browsers), until you press "Show original". "" = none.
    /// </summary>
    public string KeepTranslatingFrom { get; set; } = "";
    /// <summary>Translation requests from this tab still waiting for an answer.</summary>
    public int TranslateRequestsInFlight { get; set; }

    public void PostTranslateCommand(object command) =>
        PostJson(System.Text.Json.JsonSerializer.Serialize(command));

    private static string? ReadInjectScript(string name)
    {
        try
        {
            var p = Path.Combine(AppContext.BaseDirectory, "web", "inject", name);
            if (File.Exists(p)) return File.ReadAllText(p);
        }
        catch { }
        return null;
    }

    /// <summary>Tells the store page's "Add to White Tide" button how the install went.</summary>
    public void PostStoreStatus(string text, bool done = false) =>
        PostJson(System.Text.Json.JsonSerializer.Serialize(new { wt = "store-install-status", text, done }));

    private static string? _ytScript;
    private static string? YouTubeScript
    {
        get
        {
            if (_ytScript != null) return _ytScript;
            try
            {
                var p = Path.Combine(AppContext.BaseDirectory, "web", "inject", "youtube-adblock.js");
                if (File.Exists(p)) _ytScript = File.ReadAllText(p);
            }
            catch { }
            return _ytScript;
        }
    }

    /// <summary>Adds or removes the YouTube script; it takes effect on the next page load.</summary>
    private async Task SyncYouTubeScriptAsync()
    {
        var core = WebView?.CoreWebView2;
        if (core == null) return;
        if (_ytScriptBusy) { _ytScriptDirty = true; return; } // the running call picks the change up
        _ytScriptBusy = true;
        try
        {
            do
            {
                _ytScriptDirty = false;
                bool want = _blockYouTube;
                if (want && _ytScriptId == null && YouTubeScript is { } js)
                    _ytScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(js);
                else if (!want && _ytScriptId != null)
                {
                    core.RemoveScriptToExecuteOnDocumentCreated(_ytScriptId);
                    _ytScriptId = null;
                }
            } while (_ytScriptDirty); // a toggle happened while we were busy
        }
        catch { }
        finally { _ytScriptBusy = false; }
    }

    // ---- background tabs ----
    // A tab that isn't showing first drops its caches (memory target "Low"), then a minute later is
    // frozen (scripts and timers paused, like Edge's sleeping tabs). It wakes instantly when shown.
    // Tabs playing sound and chat / call / music sites are never frozen so they keep notifying.
    private CancellationTokenSource? _bgCts;

    private static readonly string[] StayAwakeHosts =
    [
        "discord.com", "web.whatsapp.com", "web.telegram.org", "messages.google.com", "mail.google.com",
        "outlook.live.com", "outlook.office.com", "outlook.office365.com", "app.slack.com",
        "teams.microsoft.com", "teams.live.com", "meet.google.com", "zoom.us", "music.youtube.com",
        "open.spotify.com", "music.apple.com", "soundcloud.com", "twitch.tv", "messenger.com",
    ];

    // ---- downloads ----
    // A download is reported through the tab that started it. When that tab's engine goes (closing
    // the tab, or putting it to sleep), the file still downloads, but White Tide hears nothing more:
    // the list stays stuck on "Downloading" and Pause/Resume/Cancel stop working. So a tab with a
    // download running, or one that can still be resumed, never sleeps, and closing it only hides it
    // until the download ends.
    private readonly List<CoreWebView2DownloadOperation> _downloads = new();

    /// <summary>Set on a tab opened only to retry a download: once the file starts, close it and select this tab.</summary>
    public BrowserTab? ReturnAfterDownload { get; set; }

    public bool KeepsDownloadsAlive
    {
        get
        {
            _downloads.RemoveAll(op => !Matters(op));
            return _downloads.Count > 0;
        }
    }

    private static bool Matters(CoreWebView2DownloadOperation op)
    {
        try
        {
            return op.State == CoreWebView2DownloadState.InProgress ||
                   (op.State == CoreWebView2DownloadState.Interrupted && op.CanResume);
        }
        catch { return false; } // the engine is gone
    }

    /// <summary>Forget a download (its list entry was cleared), so the tab may sleep or go.</summary>
    public void ForgetDownload(CoreWebView2DownloadOperation op) => _downloads.Remove(op);

    /// <summary>
    /// The tab was closed while downloading: keep its engine running out of sight until the
    /// download ends. The page itself is unloaded so it doesn't play sound or use memory.
    /// </summary>
    public void Park()
    {
        IsParked = true;
        _bgCts?.Cancel();
        _bgCts = null;
        _quietCheck?.Stop();
        try
        {
            View.Visible = false;
            if (WebView != null) WebView.Visible = false;
            if (WebView?.CoreWebView2 is { } core)
            {
                core.IsMuted = true;
                core.Navigate("about:blank"); // a running download carries on after the page goes
            }
        }
        catch { }
    }

    public bool IsParked { get; private set; }

    // ---- engine crashes ----
    private long _lastRendererCrash;

    private void OnProcessFailed(CoreWebView2ProcessFailedEventArgs e)
    {
        string what = $"{e.ProcessFailedKind} reason={e.Reason} exit={e.ExitCode}";
        try { if (!string.IsNullOrEmpty(e.ProcessDescription)) what += $" ({e.ProcessDescription})"; } catch { }
        CrashLog.Write($"Engine problem: {what} on {CrashLog.Site(Url)}");
        if (IsParked) return;
        switch (e.ProcessFailedKind)
        {
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                _host.TabEngineStopped(this);
                break;
            case CoreWebView2ProcessFailedKind.RenderProcessExited:
                // The page crashed and is blank now. Reload it once; if it crashes again right away, don't loop.
                long now = System.Environment.TickCount64;
                bool again = now - _lastRendererCrash < 30_000;
                _lastRendererCrash = now;
                if (again) _host.TabStatus(this, "This page keeps crashing. Press F5 to try again.");
                else
                {
                    _host.TabStatus(this, "This page crashed, so White Tide reloaded it.");
                    try
                    {
                        if (WebView?.CoreWebView2 is { } core && (Url.StartsWith("http", StringComparison.OrdinalIgnoreCase) || IsHome))
                            core.Navigate(Url);
                    }
                    catch { }
                }
                break;
        }
    }

    /// <summary>True when the tab should keep running in the background (sound, chat, calls, music, downloads).</summary>
    public bool ShouldStayAwake
    {
        get
        {
            if (KeepsDownloadsAlive) return true;
            // IsPlayingAudio also covers quiet moments in a still-playing video, so a quiet stream isn't frozen.
            if (IsPlayingAudio) return true;
            try { if (WebView?.CoreWebView2?.IsDocumentPlayingAudio == true) return true; } catch { }
            if (!Uri.TryCreate(Url, UriKind.Absolute, out var u)) return false;
            foreach (var h in StayAwakeHosts)
                if (u.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
    }

    public void SetForeground(bool foreground)
    {
        _bgCts?.Cancel();
        _bgCts = null;
        var core = WebView?.CoreWebView2;
        if (core == null) return;
        try
        {
            // Hiding the parent panel isn't enough: WebView2 only counts itself hidden (and lets the
            // page be frozen) when the control itself is hidden.
            WebView!.Visible = foreground;
            if (foreground)
            {
                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
                if (core.IsSuspended) { core.Resume(); Trace($"wake (frozen) {Url}"); }
            }
            else
            {
                Trace($"to background {Url}");
                _bgCts = new CancellationTokenSource();
                _ = BackgroundAsync(core, _bgCts.Token);
            }
        }
        catch { }
    }

    private async Task BackgroundAsync(CoreWebView2 core, CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct); // quick tab flips cost nothing
            if (!ShouldStayAwake) core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            await Task.Delay(TimeSpan.FromSeconds(50), ct);
            if (!ShouldStayAwake && !IsLoading)
            {
                bool ok = await core.TrySuspendAsync();
                Trace($"freeze {Url}: {ok}");
            }
            else Trace($"stay awake {Url} (loading={IsLoading})");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Trace($"freeze failed {Url}: {ex.InnerException?.Message ?? ex.Message}"); }
    }

    internal static void Trace(string msg)
    {
        var dir = Environment.GetEnvironmentVariable("WHITETIDE_TRACE");
        if (string.IsNullOrEmpty(dir)) return;
        try { File.AppendAllText(Path.Combine(dir, "whitetide-trace.log"), $"{DateTime.Now:HH:mm:ss.fff} {msg}" + Environment.NewLine); } catch { }
    }

    public void Navigate(string input, string searchTemplate)
    {
        var target = NormalizeInput(input, searchTemplate);
        if (WebView?.CoreWebView2 == null) { _suspendedUrl = target; return; }
        Url = target;
        WebView.CoreWebView2.Navigate(target);
    }

    public static string NormalizeInput(string input, string searchTemplate)
    {
        var text = (input ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(text)) return HomeUrl;

        bool hasScheme = text.Contains("://", StringComparison.Ordinal) ||
                         text.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ||
                         text.StartsWith("edge:", StringComparison.OrdinalIgnoreCase);
        bool looksLikeHost = !text.Contains(' ') &&
                             (text.Contains('.') || text.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                              text.StartsWith("localhost:", StringComparison.OrdinalIgnoreCase));

        if (hasScheme) return text;
        if (looksLikeHost) return "https://" + text;
        if (string.IsNullOrWhiteSpace(searchTemplate)) searchTemplate = "https://duckduckgo.com/?q=";
        return searchTemplate + Uri.EscapeDataString(text);
    }

    public void GoBack() { if (WebView?.CoreWebView2?.CanGoBack == true) WebView.CoreWebView2.GoBack(); }
    public void GoForward() { if (WebView?.CoreWebView2?.CanGoForward == true) WebView.CoreWebView2.GoForward(); }
    public void Reload() { WebView?.CoreWebView2?.Reload(); }
    public void Stop() { WebView?.CoreWebView2?.Stop(); }
    public void OpenDevTools() { WebView?.CoreWebView2?.OpenDevToolsWindow(); }

    public bool CanGoBack => WebView?.CoreWebView2?.CanGoBack == true;
    public bool CanGoForward => WebView?.CoreWebView2?.CanGoForward == true;

    public void PostJson(string json)
    {
        try { WebView?.CoreWebView2?.PostWebMessageAsJson(json); } catch { }
    }

    /// <summary>
    /// Suspends the tab by disposing the WebView2 control. This releases the
    /// renderer/GPU/utility processes for this tab, which is the main memory win.
    /// </summary>
    public void Suspend()
    {
        if (IsSuspended || WebView == null) return;
        if (KeepsDownloadsAlive) return; // disposing the engine would lose track of the download
        _bgCts?.Cancel();
        _bgCts = null;
        _suspendedUrl = Url;
        IsSuspended = true;
        IsLoading = false;
        IsPlayingAudio = false;
        _quietCheck?.Stop();
        _isInitialized = false;
        _filterRegistered = false;
        _filters.Clear();
        _ytScriptId = null;
        try
        {
            var wv = WebView;
            WebView = null;
            View.Controls.Remove(wv);
            wv.Dispose();
        }
        catch { }
        _host.TabChanged(this);
    }

    public async Task ResumeAsync()
    {
        if (!IsSuspended) return;
        IsSuspended = false;
        Trace($"wake (discarded) {_suspendedUrl}");
        await InitializeAsync();
        ConfigureResourceBlocking(_blockAds, _blockImages, _blockMedia, _blockYouTube);
        if (WebView?.CoreWebView2 != null)
        {
            Url = _suspendedUrl;
            WebView.CoreWebView2.Navigate(_suspendedUrl);
        }
        _host.TabChanged(this);
    }

    public void Dispose()
    {
        try
        {
            if (WebView != null)
            {
                var wv = WebView;
                WebView = null;
                View.Controls.Remove(wv);
                wv.Dispose();
            }
            _quietCheck?.Dispose();
            _quietCheck = null;
            Favicon?.Dispose();
            View.Dispose();
        }
        catch { }
    }
}
