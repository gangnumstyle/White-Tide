using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LiteBrowser;

/// <summary>Flat, rounded toolbar button that paints a vector icon.</summary>
public sealed class IconButton : Control
{
    private static readonly ToolTip SharedTip = new() { InitialDelay = 400, ShowAlways = true };
    private bool _hover, _down, _badge;
    private IconKind _icon;
    private Color? _iconColor;

    public IconButton(IconKind icon, string tooltip)
    {
        _icon = icon;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        Cursor = Cursors.Default;
        BackColor = Theme.Toolbar;
        SharedTip.SetToolTip(this, tooltip);
    }

    public IconKind Icon { get => _icon; set { _icon = value; Invalidate(); } }
    public Color? IconColor { get => _iconColor; set { _iconColor = value; Invalidate(); } }
    /// <summary>Small dot in the corner (used for "update available").</summary>
    public bool Badge { get => _badge; set { _badge = value; Invalidate(); } }
    public void SetTooltip(string text) => SharedTip.SetToolTip(this, text);

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { _hover = _down = false; Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = DeviceDpi / 96f;
        var r = new RectangleF(1, 1, Width - 2, Height - 2);
        if (Enabled && (_hover || _down))
        {
            using var b = new SolidBrush(_down ? Theme.Pressed : Theme.Hover);
            using var p = Theme.RoundRect(r, 8 * k);
            g.FillPath(b, p);
        }
        float size = 18 * k;
        var ir = new RectangleF((Width - size) / 2f, (Height - size) / 2f, size, size);
        var col = !Enabled ? Theme.IconDisabled : (_iconColor ?? Theme.Icon);
        Icons.Draw(g, _icon, ir, col);
        if (_badge)
        {
            float d = 8 * k;
            using var ring = new SolidBrush(BackColor);
            using var dot = new SolidBrush(Theme.Accent);
            g.FillEllipse(ring, ir.Right - d * 0.6f - 1.5f * k, ir.Top - d * 0.3f - 1.5f * k, d + 3 * k, d + 3 * k);
            g.FillEllipse(dot, ir.Right - d * 0.6f, ir.Top - d * 0.3f, d, d);
        }
    }
}

/// <summary>Rounded "Search or enter address..." field.</summary>
public sealed class AddressBar : Control
{
    private const int EM_SETCUEBANNER = 0x1501;
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

    private readonly TextBox _box;
    private string _committed = "";

    /// <summary>Text to open. The flag is true when the user picked "Search the web" for it.</summary>
    public event Action<string, bool>? Submitted;

    /// <summary>Supplies the inline completion and dropdown rows for what has been typed.</summary>
    public Func<string, (string? Inline, List<Suggestion> Items)>? SuggestionProvider { get; set; }

    private SuggestionPopup? _popup;
    private string _typed = "";          // what the user typed, without the inline completion
    private bool _completeNext;          // the last change was a typed character, so complete it
    private bool _settingText;           // our own change to the text, not the user's
    private bool _arrowed;               // the user moved through the rows with the arrow keys

    public AddressBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Toolbar;
        _box = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Field,
            ForeColor = Theme.Text,
            Font = new Font("Segoe UI", 10.5f),
        };
        Controls.Add(_box);
        _box.HandleCreated += (_, _) => SendMessage(_box.Handle, EM_SETCUEBANNER, (IntPtr)1, "Search or enter address...");
        _box.GotFocus += (_, _) => { Invalidate(); BeginInvoke(() => _box.SelectAll()); };
        _box.LostFocus += (_, _) => { Invalidate(); BeginInvoke(() => { if (!_box.Focused) HideSuggestions(); }); };
        _box.KeyPress += (_, e) => { if (!char.IsControl(e.KeyChar)) _completeNext = true; };
        _box.TextChanged += (_, _) => OnUserTyped();
        _box.KeyDown += (_, e) =>
        {
            bool open = _popup is { Visible: true } && _popup.Items.Count > 0;
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                if (open && _arrowed && _popup!.Selected >= 0) Pick(_popup.Selected);
                else { HideSuggestions(); Submitted?.Invoke(_box.Text, false); }
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                if (open)
                {
                    HideSuggestions();
                    SetText(_typed, _typed.Length); // drop the inline completion
                }
                else
                {
                    SetText(_committed, 0);
                    _box.SelectAll();
                }
            }
            else if (open && (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up))
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                int n = _popup!.Items.Count;
                int i = _popup.Selected + (e.KeyCode == Keys.Down ? 1 : -1);
                if (i >= n) i = 0;
                if (i < 0) i = n - 1;
                _popup.Select(i);
                _arrowed = true;
                var it = _popup.Items[i];
                SetText(it.Kind == SuggestionKind.Search ? _typed : it.Text, -1);
            }
        };
        Cursor = Cursors.IBeam;
    }

    public bool IsEditing => _box.Focused;

    private void SetText(string text, int selectFrom)
    {
        _settingText = true;
        try
        {
            _box.Text = text;
            if (selectFrom < 0 || selectFrom >= text.Length) _box.Select(text.Length, 0);
            else _box.Select(selectFrom, text.Length - selectFrom);
        }
        finally { _settingText = false; }
    }

    private void OnUserTyped()
    {
        bool complete = _completeNext;
        _completeNext = false;
        if (_settingText || !_box.Focused) return;
        _arrowed = false;
        _typed = _box.Text;
        if (SuggestionProvider == null || _typed.Trim().Length == 0) { HideSuggestions(); return; }

        var (inline, items) = SuggestionProvider(_typed);
        bool atEnd = _box.SelectionStart == _typed.Length;
        if (complete && atEnd && inline != null && inline.Length > _typed.Length &&
            inline.StartsWith(_typed, StringComparison.OrdinalIgnoreCase))
            SetText(_typed + inline[_typed.Length..], _typed.Length); // "git" -> "git[hub.com]"
        ShowSuggestions(items);
    }

    private void ShowSuggestions(List<Suggestion> items)
    {
        if (items.Count == 0) { HideSuggestions(); return; }
        if (_popup == null || _popup.IsDisposed)
        {
            _popup = new SuggestionPopup();
            _popup.Picked += Pick;
        }
        float k = DeviceDpi / 96f;
        _popup.UiScale = k;
        _popup.SetItems(items, 0);
        var pt = PointToScreen(new Point(0, Height + (int)(4 * k)));
        _popup.SetBounds(pt.X, pt.Y, Width, _popup.HeightFor(items.Count));
        if (!_popup.Visible)
        {
            var owner = FindForm();
            if (owner != null && _popup.Owner != owner) _popup.Owner = owner;
            _popup.Show();
        }
    }

    public void HideSuggestions()
    {
        if (_popup is { Visible: true }) _popup.Hide();
        _arrowed = false;
    }

    private void Pick(int index)
    {
        if (_popup == null || index < 0 || index >= _popup.Items.Count) return;
        var it = _popup.Items[index];
        HideSuggestions();
        bool search = it.Kind == SuggestionKind.Search;
        SetText(search ? _typed : it.Text, -1);
        Submitted?.Invoke(search ? _typed : it.Text, search);
    }

    /// <summary>Show the page URL, unless the user is typing.</summary>
    public void SetUrl(string text)
    {
        _committed = text;
        if (!_box.Focused) _box.Text = text;
    }

    public void FocusAndSelectAll()
    {
        _box.Focus();
        _box.SelectAll();
    }

    protected override void OnMouseDown(MouseEventArgs e) { _box.Focus(); base.OnMouseDown(e); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        float k = DeviceDpi / 96f;
        int left = (int)(38 * k);
        int h = _box.PreferredHeight;
        _box.SetBounds(left, (Height - h) / 2 + 1, Math.Max(10, Width - left - (int)(16 * k)), h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = DeviceDpi / 96f;
        var r = new RectangleF(1, 1, Width - 3, Height - 3);
        using (var path = Theme.RoundRect(r, r.Height / 2f))
        {
            using var fill = new SolidBrush(Theme.Field);
            g.FillPath(fill, path);
            using var pen = new Pen(_box.Focused ? Theme.FieldBorderFocus : Theme.FieldBorder, _box.Focused ? 1.6f * k : 1f * k);
            g.DrawPath(pen, path);
        }
        float s = 17 * k;
        Icons.Draw(g, IconKind.Search, new RectangleF(13 * k, (Height - s) / 2f, s, s), Theme.TextMuted);
    }
}

/// <summary>
/// Dark tab strip that also acts as the window's title bar: logo, tabs, new-tab
/// button and minimize / maximize / close.
/// </summary>
public sealed class TabStrip : Control
{
    private const int WM_NCHITTEST = 0x84;
    private const int HTTRANSPARENT = -1;

    private readonly System.Windows.Forms.Timer _spin = new() { Interval = 50 };
    private float _spinAngle;
    private int _hoverTab = -1, _hoverClose = -1, _hoverAudio = -1;
    private string? _hoverSys; // "new", "min", "max", "close"
    private string? _downSys;
    private readonly ToolTip _tip = new() { InitialDelay = 400, ShowAlways = true };

    public IReadOnlyList<BrowserTab> Tabs { get; set; } = Array.Empty<BrowserTab>();
    public int SelectedIndex { get; set; } = -1;

    public event Action<int>? TabClicked;
    public event Action<int>? TabCloseClicked;
    public event Action<int>? TabMuteClicked;
    public event Action? NewTabClicked;

    public TabStrip()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        BackColor = Theme.TitleBar;
        _spin.Tick += (_, _) =>
        {
            _spinAngle = (_spinAngle + 30) % 360;
            if (!Tabs.Any(t => t.IsLoading)) _spin.Stop();
            Invalidate();
        };
    }

    private float K => DeviceDpi / 96f;
    private int SysButtonWidth => (int)(46 * K);
    private int LogoWidth => (int)(156 * K);

    public void RefreshTabs()
    {
        if (Tabs.Any(t => t.IsLoading)) { if (!_spin.Enabled) _spin.Start(); }
        Invalidate();
    }

    private Rectangle SysRect(int i) => new(Width - SysButtonWidth * (3 - i), 0, SysButtonWidth, Height);

    private (List<Rectangle> tabs, Rectangle add) ComputeLayout()
    {
        int left = LogoWidth;
        int right = Width - SysButtonWidth * 3 - (int)(48 * K);
        int n = Math.Max(1, Tabs.Count);
        int top = (int)(7 * K);
        int w = (int)Math.Clamp((right - left) / (float)n, 72 * K, 240 * K);
        var list = new List<Rectangle>();
        for (int i = 0; i < Tabs.Count; i++)
            list.Add(new Rectangle(left + i * w, top, w - (int)(2 * K), Height - top));
        int addX = left + Tabs.Count * w + (int)(6 * K);
        int sz = (int)(30 * K);
        var add = new Rectangle(addX, top + (Height - top - sz) / 2, sz, sz);
        return (list, add);
    }

    private Rectangle CloseRect(Rectangle tab)
    {
        int sz = (int)(20 * K);
        return new Rectangle(tab.Right - sz - (int)(8 * K), tab.Top + (tab.Height - sz) / 2, sz, sz);
    }

    /// <summary>Speaker icon spot, just left of the close button (fixed, so it doesn't move on hover).</summary>
    private Rectangle AudioRect(Rectangle tab)
    {
        var cr = CloseRect(tab);
        return new Rectangle(cr.Left - cr.Width - (int)(2 * K), cr.Top, cr.Width, cr.Height);
    }

    private bool AudioHit(int i, Rectangle tab, Point p) =>
        i < Tabs.Count && Tabs[i].ShowsAudioIcon && AudioRect(tab).Contains(p);

    /// <summary>True when the point is on something clickable (not draggable caption).</summary>
    public bool IsInteractive(Point p)
    {
        if (p.Y < (int)(5 * K) && FindForm()?.WindowState != FormWindowState.Maximized && p.X < Width - SysButtonWidth * 3)
            return false; // let the form handle top-edge resize
        var (tabs, add) = ComputeLayout();
        if (add.Contains(p)) return true;
        for (int i = 0; i < 3; i++) if (SysRect(i).Contains(p)) return true;
        return tabs.Any(t => t.Contains(p));
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST && !DesignMode)
        {
            var screen = new Point(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16)));
            if (!IsInteractive(PointToClient(screen)))
            {
                m.Result = HTTRANSPARENT; // pass to the form, which reports caption / resize border
                return;
            }
        }
        base.WndProc(ref m);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var (tabs, add) = ComputeLayout();
        int ht = -1, hc = -1, ha = -1;
        for (int i = 0; i < tabs.Count; i++)
        {
            if (!tabs[i].Contains(e.Location)) continue;
            ht = i;
            if (CloseRect(tabs[i]).Contains(e.Location)) hc = i;
            else if (AudioHit(i, tabs[i], e.Location)) ha = i;
        }
        string? hs = add.Contains(e.Location) ? "new"
            : SysRect(0).Contains(e.Location) ? "min"
            : SysRect(1).Contains(e.Location) ? "max"
            : SysRect(2).Contains(e.Location) ? "close" : null;
        if (ha != _hoverAudio)
            _tip.SetToolTip(this, ha < 0 ? null : Tabs[ha].IsMuted ? "Unmute tab" : "Mute tab");
        if (ht != _hoverTab || hc != _hoverClose || ha != _hoverAudio || hs != _hoverSys)
        {
            _hoverTab = ht; _hoverClose = hc; _hoverAudio = ha; _hoverSys = hs;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoverTab = _hoverClose = _hoverAudio = -1; _hoverSys = null; _downSys = null;
        _tip.SetToolTip(this, null);
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        var (tabs, _) = ComputeLayout();
        if (e.Button == MouseButtons.Left)
        {
            _downSys = _hoverSys;
            for (int i = 0; i < tabs.Count; i++)
            {
                if (tabs[i].Contains(e.Location) && !CloseRect(tabs[i]).Contains(e.Location) && !AudioHit(i, tabs[i], e.Location))
                {
                    TabClicked?.Invoke(i);
                    break;
                }
            }
            Invalidate();
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var (tabs, add) = ComputeLayout();
        var form = FindForm();
        if (e.Button == MouseButtons.Middle)
        {
            for (int i = 0; i < tabs.Count; i++)
                if (tabs[i].Contains(e.Location)) { TabCloseClicked?.Invoke(i); return; }
        }
        else if (e.Button == MouseButtons.Left)
        {
            string? down = _downSys;
            _downSys = null;
            for (int i = 0; i < tabs.Count; i++)
            {
                if (CloseRect(tabs[i]).Contains(e.Location)) { TabCloseClicked?.Invoke(i); return; }
                if (AudioHit(i, tabs[i], e.Location))
                {
                    TabMuteClicked?.Invoke(i);
                    _tip.SetToolTip(this, i < Tabs.Count && Tabs[i].IsMuted ? "Unmute tab" : "Mute tab");
                    Invalidate();
                    return;
                }
            }
            if (down == "new" && add.Contains(e.Location)) NewTabClicked?.Invoke();
            else if (down == "min" && form != null) form.WindowState = FormWindowState.Minimized;
            else if (down == "max" && form != null)
                form.WindowState = form.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            else if (down == "close") form?.Close();
        }
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        float k = K;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        // Logo + wordmark
        var logo = Theme.Logo;
        int lx = (int)(12 * k);
        if (logo != null)
        {
            float lh = 22 * k, lw = lh * logo.Width / logo.Height;
            g.DrawImage(logo, new RectangleF(lx, (Height - lh) / 2f + 1 * k, lw, lh));
            lx += (int)(lw + 8 * k);
        }
        using (var f = new Font("Segoe UI Semibold", 9.5f))
            TextRenderer.DrawText(g, "WHITE TIDE", f, new Rectangle(lx, 0, LogoWidth - lx, Height),
                Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        var (tabs, add) = ComputeLayout();
        using var titleFont = new Font("Segoe UI", 9.25f);
        for (int i = 0; i < tabs.Count && i < Tabs.Count; i++)
        {
            var tab = Tabs[i];
            var r = tabs[i];
            bool active = i == SelectedIndex;
            bool hover = i == _hoverTab;
            if (active || hover)
            {
                using var path = Theme.TopRoundRect(r, 8 * k);
                using var b = new SolidBrush(active ? Theme.TabActive : Theme.TabHover);
                if (active) g.FillPath(b, path);
                else using (var hp = Theme.RoundRect(new RectangleF(r.X, r.Y, r.Width, r.Height - 5 * k), 8 * k)) g.FillPath(b, hp);
            }
            else if (i + 1 != SelectedIndex && i + 1 < tabs.Count)
            {
                using var sep = new Pen(Theme.Separator, 1);
                g.DrawLine(sep, r.Right, r.Top + 9 * k, r.Right, r.Bottom - 9 * k);
            }

            // Icon: spinner while loading, else favicon / logo
            float isz = 16 * k;
            var ir = new RectangleF(r.X + 12 * k, r.Y + (r.Height - isz) / 2f, isz, isz);
            if (tab.ShowsAudioIcon && AudioRect(r).Left < ir.Right) { } // tab too narrow: the speaker takes the icon's place
            else if (tab.IsLoading)
            {
                using var pen = new Pen(Theme.Accent, 2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(pen, ir.X + 1.5f * k, ir.Y + 1.5f * k, ir.Width - 3 * k, ir.Height - 3 * k, _spinAngle, 270);
            }
            else if (tab.IsHome && logo != null)
            {
                float lw = isz * 1.5f;
                g.DrawImage(logo, new RectangleF(ir.X - 2 * k, ir.Y + 1 * k, lw, lw * logo.Height / logo.Width));
            }
            else if (tab.Favicon != null)
            {
                g.DrawImage(tab.Favicon, ir);
            }
            else
            {
                using var pen = new Pen(Theme.TextMuted, 1.3f * k);
                g.DrawEllipse(pen, ir.X + 1, ir.Y + 1, ir.Width - 2, ir.Height - 2);
                g.DrawEllipse(pen, ir.X + ir.Width * 0.3f, ir.Y + 1, ir.Width * 0.4f, ir.Height - 2);
                g.DrawLine(pen, ir.X + 1, ir.Y + ir.Height / 2, ir.Right - 1, ir.Y + ir.Height / 2);
            }

            bool showClose = active || hover || r.Width > 150 * k;
            var cr = CloseRect(r);
            int textLeft = (int)(ir.Right + 8 * k);
            int textRight = showClose ? cr.Left - (int)(4 * k) : r.Right - (int)(8 * k);
            if (tab.ShowsAudioIcon)
            {
                var ar = AudioRect(r);
                textRight = Math.Min(textRight, ar.Left - (int)(2 * k));
                if (_hoverAudio == i)
                {
                    using var hb = new SolidBrush(Theme.Pressed);
                    g.FillEllipse(hb, ar);
                }
                Icons.Draw(g, tab.IsMuted ? IconKind.SpeakerMuted : IconKind.Speaker,
                    RectangleF.Inflate(ar, -3 * k, -3 * k),
                    tab.IsMuted ? Theme.TextMuted : (active ? Theme.Text : Theme.Icon));
            }
            string title = tab.IsSuspended ? "💤 " + tab.Title : tab.Title;
            TextRenderer.DrawText(g, title, titleFont,
                new Rectangle(textLeft, r.Y, Math.Max(0, textRight - textLeft), r.Height),
                active ? Theme.Text : Theme.TextMuted,
                active ? Theme.TabActive : (hover ? Theme.TabHover : Theme.TitleBar),
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

            if (showClose)
            {
                if (_hoverClose == i)
                {
                    using var hb = new SolidBrush(Theme.Pressed);
                    g.FillEllipse(hb, cr);
                }
                Icons.Draw(g, IconKind.Close, RectangleF.Inflate(cr, -3 * k, -3 * k), active ? Theme.Text : Theme.TextMuted);
            }
        }

        // New tab
        if (_hoverSys == "new")
        {
            using var hb = new SolidBrush(Theme.Hover);
            using var hp = Theme.RoundRect(add, 8 * k);
            g.FillPath(hb, hp);
        }
        Icons.Draw(g, IconKind.Plus, RectangleF.Inflate(add, -6 * k, -6 * k), Theme.Icon);

        // Window buttons
        var form = FindForm();
        var kinds = new[] { IconKind.Minimize, form?.WindowState == FormWindowState.Maximized ? IconKind.Restore : IconKind.Maximize, IconKind.Close };
        var names = new[] { "min", "max", "close" };
        for (int i = 0; i < 3; i++)
        {
            var sr = SysRect(i);
            bool hov = _hoverSys == names[i];
            if (hov)
            {
                using var hb = new SolidBrush(i == 2 ? Theme.CloseHover : Theme.Hover);
                g.FillRectangle(hb, sr);
            }
            float sz = 16 * k;
            Icons.Draw(g, kinds[i], new RectangleF(sr.X + (sr.Width - sz) / 2f, (sr.Height - sz) / 2f, sz, sz),
                hov && i == 2 ? Color.White : Theme.Icon, 0.75f);
        }
    }
}
