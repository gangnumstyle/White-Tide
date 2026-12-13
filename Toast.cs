using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace LiteBrowser;

/// <summary>
/// A small notification bubble under a toolbar button ("Bookmarked: github.com").
/// It never takes focus, fades out on its own, and closes when clicked.
/// </summary>
internal sealed class Toast : Form
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private readonly Font _titleFont = new("Segoe UI Semibold", 10.5f);
    private readonly Font _textFont = new("Segoe UI", 9.5f);
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private IconKind _icon;
    private Color _iconColor;
    private string _title = "", _text = "";
    private float _k = 1f;
    private long _hideAt;

    public Toast()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Toolbar;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        _timer.Tick += (_, _) => Step();
        Click += (_, _) => HideNow();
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
            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(Handle, 33, ref round, 4);
            int border = Theme.FieldBorder.R | (Theme.FieldBorder.G << 8) | (Theme.FieldBorder.B << 16);
            DwmSetWindowAttribute(Handle, 34, ref border, 4);
        }
        catch { }
    }

    /// <summary>Shows the bubble with its right edge under <paramref name="anchor"/>'s right edge.</summary>
    public void ShowUnder(Control anchor, IconKind icon, Color iconColor, string title, string text, int ms = 2600)
    {
        _icon = icon; _iconColor = iconColor; _title = title; _text = text;
        _k = anchor.DeviceDpi / 96f;
        int pad = (int)(14 * _k), iconW = (int)(22 * _k), gap = (int)(10 * _k);
        var tSize = TextRenderer.MeasureText(_title, _titleFont);
        var xSize = string.IsNullOrEmpty(_text) ? Size.Empty : TextRenderer.MeasureText(_text, _textFont);
        int textW = Math.Min((int)(320 * _k), Math.Max(tSize.Width, xSize.Width));
        int w = pad + iconW + gap + textW + pad;
        int h = string.IsNullOrEmpty(_text) ? (int)(44 * _k) : (int)(58 * _k);

        var screen = anchor.PointToScreen(new Point(anchor.Width, anchor.Height + (int)(6 * _k)));
        var area = Screen.FromControl(anchor).WorkingArea;
        int x = Math.Max(area.Left + 4, Math.Min(screen.X - w, area.Right - w - 4));
        SetBounds(x, screen.Y, w, h);

        var owner = anchor.FindForm();
        if (owner != null && Owner != owner) Owner = owner;
        Opacity = 1;
        Invalidate();
        if (!Visible) Show();
        _hideAt = Environment.TickCount64 + ms;
        _timer.Start();
    }

    public void HideNow() { _timer.Stop(); Hide(); }

    private void Step()
    {
        long left = _hideAt - Environment.TickCount64;
        if (left > 250) return;
        if (left <= 0) { HideNow(); return; }
        Opacity = left / 250.0; // fade out over the last quarter second
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Toolbar);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = _k;
        int pad = (int)(14 * k);
        float isz = 20 * k;
        Icons.Draw(g, _icon, new RectangleF(pad, (Height - isz) / 2f, isz, isz), _iconColor);
        int x = pad + (int)(22 * k) + (int)(10 * k);
        var flags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.Left;
        if (string.IsNullOrEmpty(_text))
        {
            TextRenderer.DrawText(g, _title, _titleFont, new Rectangle(x, 0, Width - x - pad, Height), Theme.Text, flags | TextFormatFlags.VerticalCenter);
        }
        else
        {
            int mid = Height / 2;
            TextRenderer.DrawText(g, _title, _titleFont, new Rectangle(x, mid - (int)(21 * k), Width - x - pad, (int)(20 * k)), Theme.Text, flags | TextFormatFlags.Bottom);
            TextRenderer.DrawText(g, _text, _textFont, new Rectangle(x, mid + (int)(1 * k), Width - x - pad, (int)(20 * k)), Theme.TextMuted, flags | TextFormatFlags.Top);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); _titleFont.Dispose(); _textFont.Dispose(); }
        base.Dispose(disposing);
    }
}
