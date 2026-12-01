namespace ShortsEditor;

internal sealed class LayoutPreview : PictureBox
{
    private const int HandleSize = 9;
    private const int MinimumZoneSize = 24;
    private int selected = -1;
    private bool dragging;
    private Point corner;
    private Point origin;
    private Rectangle initial;
    private Rectangle destination;
    private Rectangle? crop;

    public LayoutPreview()
    {
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
        SizeMode = PictureBoxSizeMode.Zoom;
        BackColor = Color.FromArgb(19, 22, 28);
    }

    public Rectangle[] Zones { get; set; } = VideoTools.DefaultLayout();
    public Rectangle[] Regions { get; set; } = [];
    public bool AllowDrag { get; set; } = true;
    public event Action<int, Rectangle, Rectangle?>? ZoneEdited;
    public int SelectedZone => selected;

    public void SetZones(Rectangle[] zones)
    {
        Zones = zones;
        if (selected >= 0 && (selected >= zones.Length || zones[selected].IsEmpty))
            ClearSelection();
        Invalidate();
    }

    public void ClearSelection()
    {
        selected = -1;
        dragging = false;
        Capture = false;
        Invalidate();
    }

    private Rectangle ImageBounds
    {
        get
        {
            if (Image is null || ClientSize.Width == 0 || ClientSize.Height == 0)
                return Rectangle.Empty;
            float scale = Math.Min((float)ClientSize.Width / Image.Width, (float)ClientSize.Height / Image.Height);
            var size = new Size((int)(Image.Width * scale), (int)(Image.Height * scale));
            return new Rectangle((ClientSize.Width - size.Width) / 2, (ClientSize.Height - size.Height) / 2,
                size.Width, size.Height);
        }
    }

    private static Point OutputPoint(Point point, Rectangle image) =>
        new((int)Math.Round((point.X - image.X) * (double)VideoTools.OutputSize.Width / image.Width),
            (int)Math.Round((point.Y - image.Y) * (double)VideoTools.OutputSize.Height / image.Height));

    private static RectangleF ScreenBounds(Rectangle zone, Rectangle image)
    {
        float x = (float)image.Width / VideoTools.OutputSize.Width;
        float y = (float)image.Height / VideoTools.OutputSize.Height;
        return new RectangleF(image.X + zone.X * x, image.Y + zone.Y * y, zone.Width * x, zone.Height * y);
    }

    private static RectangleF HandleBounds(RectangleF box, int x, int y) =>
        new((x < 0 ? box.Left : box.Right) - HandleSize / 2f,
            (y < 0 ? box.Top : box.Bottom) - HandleSize / 2f, HandleSize, HandleSize);

    private Point HitHandle(Point point, Rectangle image)
    {
        if (selected < 0 || selected >= Regions.Length)
            return Point.Empty;
        var box = ScreenBounds(Zones[selected], image);
        foreach (int x in new[] { -1, 1 })
        foreach (int y in new[] { -1, 1 })
        {
            if (HandleBounds(box, x, y).Contains(point))
                return new Point(x, y);
        }
        return Point.Empty;
    }

    private int HitZone(Point point, Rectangle image)
    {
        if (!image.Contains(point))
            return -1;
        Point output = OutputPoint(point, image);
        for (int i = Zones.Length - 1; i >= 0; i--)
        {
            if (Zones[i].Contains(output))
                return i;
        }
        return -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var image = ImageBounds;
        if (e.Button != MouseButtons.Left || !AllowDrag || image.IsEmpty)
            return;
        Focus();
        corner = HitHandle(e.Location, image);
        if (corner.IsEmpty)
            selected = HitZone(e.Location, image);
        Invalidate();
        if (selected < 0)
            return;

        initial = destination = Zones[selected];
        origin = OutputPoint(e.Location, image);
        crop = null;
        dragging = true;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var image = ImageBounds;
        if (!AllowDrag || image.IsEmpty)
        {
            Cursor = Cursors.Default;
            return;
        }
        if (dragging)
        {
            UpdateDrag(e.Location, image, ModifierKeys);
            Invalidate();
        }

        var handle = dragging ? corner : HitHandle(e.Location, image);
        Cursor = !handle.IsEmpty
            ? (handle.X == handle.Y ? Cursors.SizeNWSE : Cursors.SizeNESW)
            : dragging || HitZone(e.Location, image) >= 0 ? Cursors.SizeAll : Cursors.Default;
    }

    private void UpdateDrag(Point mouse, Rectangle image, Keys modifiers)
    {
        var output = OutputPoint(mouse, image);
        var delta = new Point(output.X - origin.X, output.Y - origin.Y);
        crop = null;
        if (delta.IsEmpty)
        {
            destination = initial;
            return;
        }
        if (corner.IsEmpty)
        {
            destination = initial;
            destination.X = Math.Clamp(initial.X + delta.X, 0, VideoTools.OutputSize.Width - initial.Width);
            destination.Y = Math.Clamp(initial.Y + delta.Y, 0, VideoTools.OutputSize.Height - initial.Height);
        }
        else if ((modifiers & Keys.Control) != 0)
            Crop(delta);
        else
            ResizeZone(delta, proportional: (modifiers & Keys.Shift) == 0);
    }

    private void ResizeZone(Point delta, bool proportional)
    {
        int fixedX = corner.X < 0 ? initial.Right : initial.Left;
        int fixedY = corner.Y < 0 ? initial.Bottom : initial.Top;
        int maxWidth = corner.X < 0 ? fixedX : VideoTools.OutputSize.Width - fixedX;
        int maxHeight = corner.Y < 0 ? fixedY : VideoTools.OutputSize.Height - fixedY;
        int width = initial.Width + corner.X * delta.X;
        int height = initial.Height + corner.Y * delta.Y;
        if (proportional)
        {
            double scale = (width * (double)initial.Width + height * (double)initial.Height) /
                ((double)initial.Width * initial.Width + (double)initial.Height * initial.Height);
            double maxScale = Math.Min((double)maxWidth / initial.Width, (double)maxHeight / initial.Height);
            double minScale = Math.Min(maxScale, Math.Max((double)MinimumZoneSize / initial.Width,
                (double)MinimumZoneSize / initial.Height));
            scale = Math.Clamp(scale, minScale, maxScale);
            width = (int)Math.Round(initial.Width * scale);
            height = (int)Math.Round(initial.Height * scale);
        }
        else
        {
            width = Math.Clamp(width, Math.Min(MinimumZoneSize, maxWidth), maxWidth);
            height = Math.Clamp(height, Math.Min(MinimumZoneSize, maxHeight), maxHeight);
        }
        destination = new Rectangle(corner.X < 0 ? fixedX - width : fixedX,
            corner.Y < 0 ? fixedY - height : fixedY, width, height);
    }

    private void Crop(Point delta)
    {
        var source = Regions[selected];
        var fitted = Rectangle.Intersect(initial, Fit(initial, source.Size));
        int trimX = Math.Clamp(-corner.X * delta.X, 0, Math.Max(0, fitted.Width - MinimumZoneSize));
        int trimY = Math.Clamp(-corner.Y * delta.Y, 0, Math.Max(0, fitted.Height - MinimumZoneSize));
        int sourceX = Math.Min(source.Width - 2, (int)Math.Round(trimX * (double)source.Width / fitted.Width));
        int sourceY = Math.Min(source.Height - 2, (int)Math.Round(trimY * (double)source.Height / fitted.Height));
        if (sourceX == 0 && sourceY == 0)
        {
            destination = initial;
            return;
        }
        crop = new Rectangle(source.X + (corner.X < 0 ? sourceX : 0),
            source.Y + (corner.Y < 0 ? sourceY : 0), source.Width - sourceX, source.Height - sourceY);
        destination = new Rectangle(fitted.X + (corner.X < 0 ? trimX : 0),
            fitted.Y + (corner.Y < 0 ? trimY : 0), fitted.Width - trimX, fitted.Height - trimY);
    }

    private static Rectangle Fit(Rectangle slot, Size source)
    {
        double scale = Math.Min((double)slot.Width / source.Width, (double)slot.Height / source.Height);
        int width = Math.Max(1, (int)Math.Round(source.Width * scale));
        int height = Math.Max(1, (int)Math.Round(source.Height * scale));
        return new Rectangle(slot.X + (slot.Width - width) / 2, slot.Y + (slot.Height - height) / 2, width, height);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || !dragging)
            return;
        var image = ImageBounds;
        if (!image.IsEmpty)
            UpdateDrag(e.Location, image, ModifierKeys);
        dragging = false;
        Capture = false;
        Invalidate();
        if (AllowDrag && (destination != initial || crop is not null))
            ZoneEdited?.Invoke(selected, destination, crop);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && dragging)
        {
            dragging = false;
            Invalidate();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var image = ImageBounds;
        if (selected < 0 || image.IsEmpty)
            return;
        var box = ScreenBounds(dragging ? destination : Zones[selected], image);
        Color color = crop is not null && dragging ? Color.Orange : Color.FromArgb(144, 228, 178);
        using var outline = new Pen(color, 2);
        using var fill = new SolidBrush(color);
        e.Graphics.DrawRectangle(outline, box.X, box.Y, box.Width, box.Height);
        foreach (int x in new[] { -1, 1 })
        foreach (int y in new[] { -1, 1 })
            if (selected < Regions.Length)
                e.Graphics.FillRectangle(fill, HandleBounds(box, x, y));
    }
}
