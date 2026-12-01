using System.Drawing.Imaging;
using System.Drawing.Text;

namespace ShortsEditor;

internal sealed record CaptionTheme(string Name, Color Text, Color Background)
{
    public override string ToString() => Name;
}

internal sealed record ClipCaption(string Text, string FontName, int PixelSize, CaptionTheme Theme,
    StringAlignment Alignment)
{
    public bool HasText => Text.Length != 0;
    public const int Margin = 40;
    public const int Top = 350;

    public string OverlayX => Alignment switch
    {
        StringAlignment.Near => Margin.ToString(System.Globalization.CultureInfo.InvariantCulture),
        StringAlignment.Far => $"main_w-overlay_w-{Margin}",
        _ => "(main_w-overlay_w)/2"
    };

    public void WriteOverlay(string path)
    {
        if (!HasText)
            return;
        const int paddingX = 16;
        const int paddingY = 9;
        var maxText = new SizeF(VideoTools.OutputSize.Width - 2 * (Margin + paddingX),
            VideoTools.OutputSize.Height - Top - Margin - 2 * paddingY);
        using var font = new Font(FontName, PixelSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = Alignment,
            Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.LineLimit };
        using var scratch = new Bitmap(1, 1, PixelFormat.Format32bppArgb);
        using var measure = Graphics.FromImage(scratch);
        measure.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var measured = measure.MeasureString(Text, font, maxText, format);

        // Keep the wrapping width when a long line already spans most of the available frame.
        float textWidth = Math.Min(maxText.Width, (float)Math.Ceiling(measured.Width) + 2);
        float textHeight = Math.Clamp((float)Math.Ceiling(measured.Height) + 2, 1, maxText.Height);
        using var image = new Bitmap((int)textWidth + 2 * paddingX, (int)textHeight + 2 * paddingY,
            PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(image);
        graphics.Clear(Theme.Background);
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var ink = new SolidBrush(Theme.Text);
        graphics.DrawString(Text, font, ink,
            new RectangleF(paddingX, paddingY, textWidth, textHeight), format);
        image.Save(path, ImageFormat.Png);
    }
}
