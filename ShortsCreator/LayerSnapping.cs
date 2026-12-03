namespace ShortsEditor;

internal sealed partial class LayoutPreview
{
    private int? guideX;
    private int? guideY;
    private double snapDistance;

    private (int Offset, int Line)? NearestGuide(int[] edges, bool horizontal)
    {
        (int Offset, int Line)? nearest = null;
        double distance = snapDistance;
        if (distance <= 0)
            return null;

        void Check(int line)
        {
            foreach (int edge in edges)
            {
                int offset = line - edge;
                int candidate = Math.Abs(offset);
                if (candidate <= distance && (nearest is null || candidate < distance))
                {
                    nearest = (offset, line);
                    distance = candidate;
                }
            }
        }

        int limit = horizontal ? VideoTools.OutputSize.Width : VideoTools.OutputSize.Height;
        Check(0);
        Check(limit / 2);
        Check(limit);
        for (int i = 0; i < Zones.Length; i++)
        {
            if (i == selected || Zones[i].IsEmpty)
                continue;
            var box = Zones[i];
            int start = horizontal ? box.Left : box.Top;
            int length = horizontal ? box.Width : box.Height;
            foreach (int line in new[] { start, start + length / 2, start + length })
                if (line > 0 && line < limit)
                    Check(line);
        }
        return nearest;
    }

    private Point SnapPosition(Point at, Size size)
    {
        var x = NearestGuide([at.X, at.X + size.Width / 2, at.X + size.Width], horizontal: true);
        var y = NearestGuide([at.Y, at.Y + size.Height / 2, at.Y + size.Height], horizontal: false);
        var target = new Point(at.X + (x?.Offset ?? 0), at.Y + (y?.Offset ?? 0));
        var result = VideoTools.ClampLayerPosition(target, size, keepInside: selected >= VideoTools.SubtitlesLayer);
        guideX = result.X == target.X ? x?.Line : null;
        guideY = result.Y == target.Y ? y?.Line : null;
        return result;
    }

    private Size SnapSize(Size size, Point anchor, Size minimum, Size maximum, bool proportional)
    {
        var x = NearestGuide([anchor.X + corner.X * size.Width], horizontal: true);
        var y = NearestGuide([anchor.Y + corner.Y * size.Height], horizontal: false);
        if (!proportional)
        {
            if (x is { } sx && size.Width + corner.X * sx.Offset >= minimum.Width
                && size.Width + corner.X * sx.Offset <= maximum.Width)
                size.Width += corner.X * sx.Offset;
            if (y is { } sy && size.Height + corner.Y * sy.Offset >= minimum.Height
                && size.Height + corner.Y * sy.Offset <= maximum.Height)
                size.Height += corner.Y * sy.Offset;
        }
        else
        {
            Size? fromX = null;
            Size? fromY = null;
            if (x is { } sx)
            {
                int width = size.Width + corner.X * sx.Offset;
                fromX = new Size(width, (int)Math.Round(width * (double)initial.Height / initial.Width));
            }
            if (y is { } sy)
            {
                int height = size.Height + corner.Y * sy.Offset;
                fromY = new Size((int)Math.Round(height * (double)initial.Width / initial.Height), height);
            }
            bool Fits(Size? box) => box is { } s && s.Width >= minimum.Width && s.Width <= maximum.Width
                && s.Height >= minimum.Height && s.Height <= maximum.Height;
            if (Fits(fromX) && (!Fits(fromY) || Math.Abs(x!.Value.Offset) <= Math.Abs(y!.Value.Offset)))
                size = fromX!.Value;
            else if (Fits(fromY))
                size = fromY!.Value;
        }
        guideX = x is { } gx && anchor.X + corner.X * size.Width == gx.Line ? gx.Line : null;
        guideY = y is { } gy && anchor.Y + corner.Y * size.Height == gy.Line ? gy.Line : null;
        return size;
    }

    private void PaintSnapGuides(Graphics graphics, Rectangle image)
    {
        if (!dragging || (guideX is null && guideY is null))
            return;
        using var pen = new Pen(Color.FromArgb(244, 77, 201, 255), 1)
        {
            DashStyle = System.Drawing.Drawing2D.DashStyle.Dash
        };
        if (guideX is int x)
        {
            float screen = image.Left + (float)x * image.Width / VideoTools.OutputSize.Width;
            graphics.DrawLine(pen, screen, image.Top, screen, image.Bottom);
        }
        if (guideY is int y)
        {
            float screen = image.Top + (float)y * image.Height / VideoTools.OutputSize.Height;
            graphics.DrawLine(pen, image.Left, screen, image.Right, screen);
        }
    }
}