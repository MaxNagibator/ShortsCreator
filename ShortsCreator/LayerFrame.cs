using System.Drawing.Drawing2D;

namespace ShortsEditor;

internal sealed record LayerFrame(bool Enabled, int Width, int Radius, int Argb)
{
    public static LayerFrame CaptionDefault { get; } = new(false, 4, 18, Color.White.ToArgb());

    public static LayerFrame[] Defaults() => Enumerable.Range(0, VideoTools.LogoLayer + 1)
        .Select(index => new LayerFrame(index is 1 or 2, 3, 0, Color.White.ToArgb())).ToArray();

    public static LayerFrame[] Normalize(LayerFrame[]? settings)
    {
        var frames = Defaults();
        for (int i = 0; i < Math.Min(settings?.Length ?? 0, frames.Length); i++)
        {
            if (settings![i] is { } frame)
                frames[i] = frame.Clamp();
        }
        return frames;
    }

    public LayerFrame Clamp() => this with { Width = Math.Clamp(Width, 0, 40), Radius = Math.Clamp(Radius, 0, 160) };

    public static Rectangle Fit(Rectangle area, Size source)
    {
        double scale = Math.Min((double)area.Width / source.Width, (double)area.Height / source.Height);
        int width = Math.Max(1, (int)Math.Round(source.Width * scale));
        int height = Math.Max(1, (int)Math.Round(source.Height * scale));
        return new Rectangle(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }

    public static GraphicsPath Outline(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        float diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 0)
            path.AddRectangle(bounds);
        else
        {
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
        }
        return path;
    }

    public void Paint(Graphics graphics, RectangleF bounds, float scale, Action draw)
    {
        if (!Enabled || (Width == 0 && Radius == 0))
        {
            draw();
            return;
        }

        var state = graphics.Save();
        try
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var outline = Outline(bounds, Radius * scale);
            if (Radius > 0)
                graphics.SetClip(outline, CombineMode.Intersect);
            draw();
            PaintBorder(graphics, bounds, scale);
        }
        finally { graphics.Restore(state); }
    }

    public void PaintBorder(Graphics graphics, RectangleF bounds, float scale)
    {
        float width = Math.Min(Width * scale, Math.Min(bounds.Width, bounds.Height) / 2);
        if (width <= 0)
            return;
        var inner = RectangleF.Inflate(bounds, -width / 2, -width / 2);
        using var outline = Outline(inner, Math.Max(0, Radius * scale - width / 2));
        using var pen = new Pen(Color.FromArgb(Argb), width) { LineJoin = LineJoin.Round };
        graphics.DrawPath(pen, outline);
    }
}