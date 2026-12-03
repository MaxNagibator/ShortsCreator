using System.Drawing.Drawing2D;

namespace ShortsEditor;

internal static class ShortsGuide
{
    public static void Paint(Graphics graphics, Rectangle frame)
    {
        var state = graphics.Save();
        try
        {
            graphics.TranslateTransform(frame.X, frame.Y);
            graphics.ScaleTransform((float)frame.Width / VideoTools.OutputSize.Width,
                (float)frame.Height / VideoTools.OutputSize.Height);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            using var shade = new SolidBrush(Color.FromArgb(115, 9, 12, 16));
            using var accent = new Pen(Color.FromArgb(220, 250, 225, 125), 3) { DashStyle = DashStyle.Dash };
            using var label = new Font("Segoe UI", 30, FontStyle.Bold, GraphicsUnit.Pixel);
            using var icons = new Font("Segoe UI Symbol", 58, FontStyle.Regular, GraphicsUnit.Pixel);
            using var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

            graphics.FillRectangle(shade, 0, 0, 1080, 162);
            graphics.FillRectangle(shade, 900, 850, 180, 680);
            graphics.FillRectangle(shade, 0, 1530, 1080, 390);
            graphics.DrawLine(accent, 0, 162, 1080, 162);
            graphics.DrawLine(accent, 900, 850, 900, 1530);
            graphics.DrawLine(accent, 0, 1530, 1080, 1530);
            graphics.DrawString("Shorts", label, Brushes.White, 38, 42);

            string[] actions = ["♥", "▤", "↗", "♪"];
            for (int i = 0; i < actions.Length; i++)
            {
                var button = new Rectangle(944, 885 + i * 150, 88, 88);
                graphics.FillEllipse(shade, button);
                graphics.DrawString(actions[i], icons, Brushes.White, button, centered);
            }

            graphics.FillEllipse(Brushes.Gainsboro, 40, 1588, 62, 62);
            graphics.DrawString("@канал", label, Brushes.White, 120, 1595);
            graphics.DrawString("Подпись к видео", label, Brushes.White, 42, 1680);
            graphics.DrawString("♪  Звук", label, Brushes.White, 42, 1760);
        }
        finally { graphics.Restore(state); }
    }
}