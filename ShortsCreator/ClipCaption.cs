using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace ShortsEditor;

internal sealed record CaptionTheme(string Name, Color Text, Color Background, Color? Outline = null)
{
    public override string ToString() => Name;
}

internal sealed record ClipCaption(string Text, string FontName, int PixelSize, CaptionTheme Theme,
    StringAlignment Alignment, Point? Position = null, bool Visible = true, LayerFrame? Frame = null)
{
    public bool HasText => Visible && !string.IsNullOrWhiteSpace(Text);
    public const int Margin = 40;
    public const int Top = 350;

    public Rectangle Bounds()
    {
        if (!HasText)
            return Rectangle.Empty;
        using var font = new Font(FontName, PixelSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = CreateFormat();
        return Place(Measure(font, format));
    }

    private Rectangle Place(Size size)
    {
        int x = Alignment switch
        {
            StringAlignment.Near => Margin,
            StringAlignment.Far => VideoTools.OutputSize.Width - size.Width - Margin,
            _ => (VideoTools.OutputSize.Width - size.Width) / 2
        };
        var location = Position ?? new Point(x, Top);
        return new Rectangle(Math.Clamp(location.X, 0, VideoTools.OutputSize.Width - size.Width),
            Math.Clamp(location.Y, 0, VideoTools.OutputSize.Height - size.Height), size.Width, size.Height);
    }

    private int FramePadding => Frame is { Enabled: true } frame ? frame.Width + frame.Radius / 8 : 0;
    private int PaddingX => 16 + FramePadding;
    private int PaddingY => 9 + FramePadding;

    private StringFormat CreateFormat() => new()
    {
        Alignment = Alignment, Trimming = StringTrimming.EllipsisCharacter,
        FormatFlags = StringFormatFlags.LineLimit
    };

    private Size Measure(Font font, StringFormat format)
    {
        var maxText = new SizeF(VideoTools.OutputSize.Width - 2 * (Margin + PaddingX),
            VideoTools.OutputSize.Height - Top - Margin - 2 * PaddingY);
        using var scratch = new Bitmap(1, 1, PixelFormat.Format32bppArgb);
        using var measure = Graphics.FromImage(scratch);
        measure.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var measured = measure.MeasureString(Text, font, maxText, format);

        // Keep the wrapping width when a long line already spans most of the available frame.
        float textWidth = Math.Min(maxText.Width, (float)Math.Ceiling(measured.Width) + 2);
        float textHeight = Math.Clamp((float)Math.Ceiling(measured.Height) + 2, 1, maxText.Height);
        return new Size((int)textWidth + 2 * PaddingX, (int)textHeight + 2 * PaddingY);
    }

    public Rectangle WriteOverlay(string path)
    {
        using var image = CreateOverlay(out var bounds);
        image.Save(path, ImageFormat.Png);
        return bounds;
    }

    public Bitmap CreateOverlay(out Rectangle bounds)
    {
        using var font = new Font(FontName, PixelSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = CreateFormat();
        bounds = Place(Measure(font, format));
        var image = new Bitmap(bounds.Width, bounds.Height,
            PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(image);
        using var background = new SolidBrush(Theme.Background);
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var ink = new SolidBrush(Theme.Text);
        var textBounds = new RectangleF(PaddingX, PaddingY,
            bounds.Width - 2 * PaddingX, bounds.Height - 2 * PaddingY);
        void DrawText()
        {
            graphics.FillRectangle(background, 0, 0, image.Width, image.Height);
            if (Theme.Outline is Color border)
            {
                using var letters = new GraphicsPath();
                letters.AddString(Text, font.FontFamily, (int)font.Style, PixelSize, textBounds, format);
                using var outline = new Pen(border, Math.Clamp(PixelSize / 9f, 2f, 12f)) { LineJoin = LineJoin.Round };
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.DrawPath(outline, letters);
                graphics.FillPath(ink, letters);
            }
            else
                graphics.DrawString(Text, font, ink, textBounds, format);
        }

        if (Frame is { } frame)
            frame.Paint(graphics, new Rectangle(0, 0, image.Width, image.Height), 1, DrawText);
        else
            DrawText();
        return image;
    }
}
