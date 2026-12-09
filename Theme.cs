using System.Drawing.Drawing2D;

namespace LiteBrowser;

/// <summary>White Tide colours and shared drawing helpers.</summary>
public static class Theme
{
    public static readonly Color TitleBar = Color.FromArgb(7, 12, 20);
    public static readonly Color Toolbar = Color.FromArgb(13, 20, 31);
    public static readonly Color TabActive = Color.FromArgb(13, 20, 31);
    public static readonly Color TabHover = Color.FromArgb(19, 28, 42);
    public static readonly Color Field = Color.FromArgb(9, 15, 24);
    public static readonly Color FieldBorder = Color.FromArgb(46, 62, 84);
    public static readonly Color FieldBorderFocus = Color.FromArgb(96, 156, 214);
    public static readonly Color Hover = Color.FromArgb(30, 42, 60);
    public static readonly Color Pressed = Color.FromArgb(40, 56, 80);
    public static readonly Color Icon = Color.FromArgb(206, 222, 238);
    public static readonly Color IconDisabled = Color.FromArgb(78, 92, 112);
    public static readonly Color Text = Color.FromArgb(226, 236, 246);
    public static readonly Color TextMuted = Color.FromArgb(132, 150, 172);
    public static readonly Color Accent = Color.FromArgb(92, 178, 255);
    public static readonly Color Gold = Color.FromArgb(255, 205, 96);
    public static readonly Color Separator = Color.FromArgb(28, 40, 56);
    public static readonly Color CloseHover = Color.FromArgb(196, 43, 28);

    private static Image? _logo;

    /// <summary>The small transparent wave logo (web/assets/wave.png).</summary>
    public static Image? Logo
    {
        get
        {
            if (_logo != null) return _logo;
            try
            {
                var p = Path.Combine(AppContext.BaseDirectory, "web", "assets", "wave.png");
                if (File.Exists(p))
                {
                    using var fs = File.OpenRead(p);
                    _logo = Image.FromStream(fs);
                }
            }
            catch { }
            return _logo;
        }
    }

    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>Path with only the top corners rounded (used for tabs).</summary>
    public static GraphicsPath TopRoundRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = radius * 2;
        path.AddLine(r.X - radius, r.Bottom, r.X, r.Bottom);
        path.AddArc(r.X - d, r.Bottom - d, d, d, 90, -90);
        path.AddLine(r.X, r.Bottom - radius, r.X, r.Y + radius);
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddLine(r.Right, r.Y + radius, r.Right, r.Bottom - radius);
        path.AddArc(r.Right, r.Bottom - d, d, d, 180, -90);
        path.AddLine(r.Right + radius, r.Bottom, r.X - radius, r.Bottom);
        path.CloseFigure();
        return path;
    }

    /// <summary>Dark colours for context menus.</summary>
    public sealed class MenuColors : ProfessionalColorTable
    {
        private static readonly Color Bg = Color.FromArgb(16, 24, 36);
        public override Color ToolStripDropDownBackground => Bg;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color MenuBorder => FieldBorder;
        public override Color MenuItemBorder => Hover;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color SeparatorDark => Separator;
        public override Color SeparatorLight => Separator;
        public override Color CheckBackground => Pressed;
        public override Color CheckSelectedBackground => Pressed;
        public override Color CheckPressedBackground => Pressed;
    }

    public sealed class MenuRenderer : ToolStripProfessionalRenderer
    {
        public MenuRenderer() : base(new MenuColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Text : TextMuted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Icon;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = e.ImageRectangle;
            using var pen = new Pen(Accent, 2f);
            g.DrawLines(pen, new[]
            {
                new PointF(r.Left + r.Width * 0.2f, r.Top + r.Height * 0.55f),
                new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.76f),
                new PointF(r.Left + r.Width * 0.82f, r.Top + r.Height * 0.28f)
            });
        }
    }
}
