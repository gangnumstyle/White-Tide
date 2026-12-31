using System.Drawing.Drawing2D;

namespace LiteBrowser;

public enum IconKind
{
    Back, Forward, Reload, Stop, Home, Star, StarFilled, Download, Update, Moon, Menu,
    Search, Plus, Close, Minimize, Maximize, Restore, History, Speaker, SpeakerMuted, Translate
}

/// <summary>
/// Draws simple line icons with GDI+ on a 24x24 design grid. No icon fonts are used,
/// so the icons look the same on every Windows build.
/// </summary>
public static class Icons
{
    public static void Draw(Graphics g, IconKind kind, RectangleF bounds, Color color, float strokeScale = 1f)
    {
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        float s = Math.Min(bounds.Width, bounds.Height) / 24f;
        float ox = bounds.X + (bounds.Width - 24 * s) / 2f;
        float oy = bounds.Y + (bounds.Height - 24 * s) / 2f;
        PointF P(float x, float y) => new(ox + x * s, oy + y * s);
        RectangleF R(float x, float y, float w, float h) => new(ox + x * s, oy + y * s, w * s, h * s);

        using var pen = new Pen(color, Math.Max(1.2f, 1.75f * s * strokeScale))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var brush = new SolidBrush(color);

        switch (kind)
        {
            case IconKind.Back:
                g.DrawLine(pen, P(19, 12), P(5, 12));
                g.DrawLines(pen, new[] { P(11, 6), P(5, 12), P(11, 18) });
                break;
            case IconKind.Forward:
                g.DrawLine(pen, P(5, 12), P(19, 12));
                g.DrawLines(pen, new[] { P(13, 6), P(19, 12), P(13, 18) });
                break;
            case IconKind.Reload:
                g.DrawArc(pen, R(4.5f, 4.5f, 15, 15), -60, 300);
                g.DrawLines(pen, new[] { P(15.2f, 3.6f), P(16.6f, 6.6f), P(13.4f, 7.6f) });
                break;
            case IconKind.Stop:
            case IconKind.Close:
                float a = kind == IconKind.Close ? 7f : 6f, b = 24 - a;
                g.DrawLine(pen, P(a, a), P(b, b));
                g.DrawLine(pen, P(b, a), P(a, b));
                break;
            case IconKind.Home:
                g.DrawLines(pen, new[] { P(3.5f, 11), P(12, 4), P(20.5f, 11) });
                g.DrawLines(pen, new[] { P(6, 9.5f), P(6, 20), P(10, 20), P(10, 14.5f), P(14, 14.5f), P(14, 20), P(18, 20), P(18, 9.5f) });
                break;
            case IconKind.Star:
            case IconKind.StarFilled:
            {
                var pts = new PointF[10];
                for (int i = 0; i < 10; i++)
                {
                    double ang = -Math.PI / 2 + i * Math.PI / 5;
                    float rad = i % 2 == 0 ? 9f : 4f;
                    pts[i] = P(12 + (float)(Math.Cos(ang) * rad), 12.6f + (float)(Math.Sin(ang) * rad));
                }
                if (kind == IconKind.StarFilled) g.FillPolygon(brush, pts);
                g.DrawPolygon(pen, pts);
                break;
            }
            case IconKind.Download:
                g.DrawLine(pen, P(12, 3.5f), P(12, 15));
                g.DrawLines(pen, new[] { P(7, 10), P(12, 15), P(17, 10) });
                g.DrawLines(pen, new[] { P(4, 15), P(4, 20), P(20, 20), P(20, 15) });
                break;
            case IconKind.Update:
                // A cloud with an up arrow: "get the newest version".
                using (var path = new GraphicsPath())
                {
                    path.AddArc(R(2.5f, 9.5f, 8, 8), 90, 180);
                    path.AddArc(R(6.5f, 4.5f, 10, 10), 200, 140);
                    path.AddArc(R(13.5f, 8.5f, 8, 9), 270, 180);
                    g.DrawPath(pen, path);
                }
                g.DrawLine(pen, P(12, 20.5f), P(12, 11.5f));
                g.DrawLines(pen, new[] { P(9, 14.5f), P(12, 11.5f), P(15, 14.5f) });
                break;
            case IconKind.Moon:
                // Crescent: outer circle (12,12) r8 minus inner circle (16,8.5) r7.
                using (var path = new GraphicsPath())
                {
                    path.AddArc(R(4, 4, 16, 16), 18.24f, 241.2f);
                    path.AddArc(R(9, 1.5f, 14, 14), 218.6f, -159.5f);
                    path.CloseFigure();
                    g.DrawPath(pen, path);
                }
                break;
            case IconKind.Menu:
                float d = 2.4f * s;
                foreach (var y in new[] { 5.5f, 12f, 18.5f })
                {
                    var c = P(12, y);
                    g.FillEllipse(brush, c.X - d / 2, c.Y - d / 2, d, d);
                }
                break;
            case IconKind.Search:
                g.DrawEllipse(pen, R(4, 4, 12, 12));
                g.DrawLine(pen, P(14.5f, 14.5f), P(20, 20));
                break;
            case IconKind.History:
                g.DrawEllipse(pen, R(4, 4, 16, 16));
                g.DrawLines(pen, new[] { P(12, 7.5f), P(12, 12), P(15, 14) });
                break;
            case IconKind.Plus:
                g.DrawLine(pen, P(12, 5), P(12, 19));
                g.DrawLine(pen, P(5, 12), P(19, 12));
                break;
            case IconKind.Minimize:
                g.DrawLine(pen, P(6, 12), P(18, 12));
                break;
            case IconKind.Maximize:
                using (var rp = Theme.RoundRect(R(6, 6, 12, 12), 1.5f * s)) g.DrawPath(pen, rp);
                break;
            case IconKind.Restore:
                using (var rp = Theme.RoundRect(R(5.5f, 8.5f, 10, 10), 1.5f * s)) g.DrawPath(pen, rp);
                g.DrawLines(pen, new[] { P(8.5f, 5.5f), P(18.5f, 5.5f), P(18.5f, 15.5f) });
                break;
            case IconKind.Translate:
                // A character-like glyph (a bar with a tick over a cross, like 文) beside a letter A.
                g.DrawLine(pen, P(2.5f, 6), P(12.5f, 6));
                g.DrawLine(pen, P(7.5f, 3), P(7.5f, 6));
                g.DrawLine(pen, P(4.5f, 9), P(11, 17));
                g.DrawLine(pen, P(10.5f, 9), P(3.5f, 17.5f));
                g.DrawLines(pen, new[] { P(12.5f, 21), P(16.75f, 10.5f), P(21, 21) });
                g.DrawLine(pen, P(14.2f, 17.2f), P(19.3f, 17.2f));
                break;
            case IconKind.Speaker:
            case IconKind.SpeakerMuted:
            {
                // Speaker body, then sound waves (playing) or a cross (muted).
                var body = new[] { P(3.5f, 9), P(7.5f, 9), P(12.5f, 4.5f), P(12.5f, 19.5f), P(7.5f, 15), P(3.5f, 15) };
                g.FillPolygon(brush, body);
                g.DrawPolygon(pen, body);
                if (kind == IconKind.Speaker)
                {
                    g.DrawArc(pen, R(10.5f, 8.5f, 7, 7), -50, 100);
                    g.DrawArc(pen, R(9, 5, 12, 14), -50, 100);
                }
                else
                {
                    g.DrawLine(pen, P(16, 9), P(21, 14.5f));
                    g.DrawLine(pen, P(21, 9), P(16, 14.5f));
                }
                break;
            }
        }

        g.Restore(state);
    }
}
