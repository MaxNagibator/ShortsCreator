namespace ShortsEditor;

internal sealed partial class LayoutPreview : PictureBox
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
    private double viewZoom = 1;
    private Point viewOffset;
    private Point? panOrigin;
    private Point panStart;
    private readonly List<(ClipCaption Style, Bitmap? Image)> captionImages = [];
    private Bitmap? speechBitmap;
    private SpeechPhrase? speechPhrase;
    private int activeSpeechWord = -1;

    public void UpdateSpeech(SpeechPhrase? phrase, int active)
    {
        if (ReferenceEquals(speechPhrase, phrase) && activeSpeechWord == active)
            return;
        var next = phrase is null ? null : SpeechTrack.DrawPreview(phrase, active);
        speechBitmap?.Dispose();
        speechBitmap = next;
        speechPhrase = phrase;
        activeSpeechWord = active;
        Invalidate();
    }

    public void ResetView()
    {
        viewZoom = 1;
        viewOffset = Point.Empty;
        Invalidate();
    }

    private Point ClampViewOffset(Point offset)
    {
        var image = ImageBounds;
        int x = Math.Max(0, (image.Width - ClientSize.Width) / 2);
        int y = Math.Max(0, (image.Height - ClientSize.Height) / 2);
        return new Point(Math.Clamp(offset.X, -x, x), Math.Clamp(offset.Y, -y, y));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        viewOffset = ClampViewOffset(viewOffset);
        Invalidate();
    }
    public void UpdateCaptions(IReadOnlyList<ClipCaption> captions)
    {
        for (int i = captionImages.Count - 1; i >= captions.Count; i--)
        {
            captionImages[i].Image?.Dispose();
            captionImages.RemoveAt(i);
        }
        for (int i = 0; i < captions.Count; i++)
        {
            var style = captions[i] with { Position = null };
            if (i < captionImages.Count && captionImages[i].Style == style)
                continue;
            var next = style.HasText ? style.CreateOverlay(out _) : null;
            if (i < captionImages.Count)
            {
                captionImages[i].Image?.Dispose();
                captionImages[i] = (style, next);
            }
            else
                captionImages.Add((style, next));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            speechBitmap?.Dispose();
            foreach (var item in captionImages)
                item.Image?.Dispose();
        }
        base.Dispose(disposing);
    }

    public LayoutPreview()
    {
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(19, 22, 28);
    }

    public Rectangle[] Zones { get; set; } = VideoTools.DefaultLayout();
    public Bitmap? Logo { get; set; }
    public LayerFrame[] Frames { get; set; } = LayerFrame.Defaults();
    public bool ShowShortsGuide { get; set; }
    public Size SourceFrameSize { get; set; }
    public Rectangle? BackgroundRegion { get; set; }
    public Rectangle[] Regions { get; set; } = [];
    public bool AllowDrag { get; set; } = true;
    public event Action<int, Rectangle, Rectangle?>? ZoneEdited;
    public event Action<int>? ZoneSelected;
    public int SelectedZone => selected;

    public void SetZones(Rectangle[] zones)
    {
        Zones = zones;
        if (selected >= 0 && (selected >= zones.Length || zones[selected].IsEmpty))
            ClearSelection();
        Invalidate();
    }

    public void SelectZone(int index)
    {
        if (index < 0 || index >= Zones.Length || Zones[index].IsEmpty)
            return;
        selected = index;
        Focus();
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
            float scale = Math.Min((float)ClientSize.Width / VideoTools.OutputSize.Width, (float)ClientSize.Height / VideoTools.OutputSize.Height);
            var size = new Size((int)(VideoTools.OutputSize.Width * scale * viewZoom),
                (int)(VideoTools.OutputSize.Height * scale * viewZoom));
            return new Rectangle((ClientSize.Width - size.Width) / 2 + viewOffset.X,
                (ClientSize.Height - size.Height) / 2 + viewOffset.Y,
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

    private static RectangleF HandleBounds(RectangleF box, Rectangle viewport, int x, int y) =>
                new(Math.Clamp(x < 0 ? box.Left : box.Right, viewport.Left, viewport.Right - 1) - HandleSize / 2f,
            Math.Clamp(y < 0 ? box.Top : box.Bottom, viewport.Top, viewport.Bottom - 1) - HandleSize / 2f,
            HandleSize, HandleSize);

    private Point HitHandle(Point point, Rectangle image)
    {
        if (selected < 0 || selected >= VideoTools.SubtitlesLayer)
            return Point.Empty;
        var box = ScreenBounds(Zones[selected], image);
        foreach (int x in new[] { -1, 1 })
        foreach (int y in new[] { -1, 1 })
        {
            if (HandleBounds(box, image, x, y).Contains(point))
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
            if (i != VideoTools.BackgroundLayer && (i != VideoTools.SubtitlesLayer || speechBitmap is not null)
                && Zones[i].Contains(output))
                return i;
        }
        int background = VideoTools.BackgroundLayer;
        return background < Zones.Length && Zones[background].Contains(output) ? background : -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var image = ImageBounds;
        if (e.Button == MouseButtons.Middle && !dragging && viewZoom > 1 && image.Contains(e.Location))
        {
            Focus();
            panOrigin = e.Location;
            panStart = viewOffset;
            Capture = true;
            Cursor = Cursors.Hand;
            return;
        }
        if (e.Button != MouseButtons.Left || !AllowDrag || image.IsEmpty)
            return;
        Focus();
        corner = HitHandle(e.Location, image);
        if (corner.IsEmpty)
            selected = HitZone(e.Location, image);
        Invalidate();
        ZoneSelected?.Invoke(selected);
        if (selected < 0)
            return;

        initial = destination = Zones[selected];
        origin = OutputPoint(e.Location, image);
        crop = null;
        dragging = true;
        Capture = true;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        var before = ImageBounds;
        if ((ModifierKeys & Keys.Control) == 0 || dragging || panOrigin is not null
            || e.Delta == 0 || !before.Contains(e.Location))
        {
            base.OnMouseWheel(e);
            return;
        }

        viewZoom = Math.Clamp(viewZoom * Math.Pow(1.2, e.Delta / 120d), 1, 8);
        var after = ImageBounds;
        var offset = new Point(
            viewOffset.X + e.X - after.X - (int)Math.Round((e.X - before.X) * (double)after.Width / before.Width),
            viewOffset.Y + e.Y - after.Y - (int)Math.Round((e.Y - before.Y) * (double)after.Height / before.Height));
        viewOffset = ClampViewOffset(offset);
        Invalidate();
        if (e is HandledMouseEventArgs handled)
            handled.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (panOrigin is Point origin)
        {
            viewOffset = ClampViewOffset(new Point(panStart.X + e.X - origin.X, panStart.Y + e.Y - origin.Y));
            Invalidate();
            return;
        }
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
        guideX = guideY = null;
        snapDistance = (modifiers & Keys.Alt) != 0 ? 0 : Math.Min(24, 6d * VideoTools.OutputSize.Width / image.Width);
        crop = null;
        if (delta.IsEmpty)
        {
            destination = initial;
            return;
        }
        if (corner.IsEmpty)
        {
            destination = initial;
            destination.Location = SnapPosition(new Point(initial.X + delta.X, initial.Y + delta.Y), initial.Size);
        }
        else if (selected < VideoTools.LogoLayer && (modifiers & Keys.Control) != 0)
            Crop(delta);
        else
            ResizeZone(delta, proportional: (modifiers & Keys.Shift) == 0);
    }

    private void ResizeZone(Point delta, bool proportional)
    {
        int fixedX = corner.X < 0 ? initial.Right : initial.Left;
        int fixedY = corner.Y < 0 ? initial.Bottom : initial.Top;
        int maxWidth = VideoTools.MaximumLayerSize.Width;
        int maxHeight = VideoTools.MaximumLayerSize.Height;
        int minWidth = Math.Max(MinimumZoneSize, corner.X < 0
            ? fixedX - VideoTools.OutputSize.Width + MinimumZoneSize : MinimumZoneSize - fixedX);
        int minHeight = Math.Max(MinimumZoneSize, corner.Y < 0
            ? fixedY - VideoTools.OutputSize.Height + MinimumZoneSize : MinimumZoneSize - fixedY);
        int width = initial.Width + corner.X * delta.X;
        int height = initial.Height + corner.Y * delta.Y;
        if (proportional)
        {
            double scale = (width * (double)initial.Width + height * (double)initial.Height) /
                ((double)initial.Width * initial.Width + (double)initial.Height * initial.Height);
            double maxScale = Math.Min((double)maxWidth / initial.Width, (double)maxHeight / initial.Height);
            double minScale = Math.Min(maxScale, Math.Max((double)minWidth / initial.Width,
                (double)minHeight / initial.Height));
            scale = Math.Clamp(scale, minScale, maxScale);
            width = (int)Math.Round(initial.Width * scale);
            height = (int)Math.Round(initial.Height * scale);
        }
        else
        {
            width = Math.Clamp(width, Math.Min(minWidth, maxWidth), maxWidth);
            height = Math.Clamp(height, Math.Min(minHeight, maxHeight), maxHeight);
        }
        var snapped = SnapSize(new Size(width, height), new Point(fixedX, fixedY),
            new Size(minWidth, minHeight), new Size(maxWidth, maxHeight), proportional);
        width = snapped.Width;
        height = snapped.Height;
        destination = new Rectangle(corner.X < 0 ? fixedX - width : fixedX,
            corner.Y < 0 ? fixedY - height : fixedY, width, height);
    }

    private void Crop(Point delta)
    {
        if (Image is null)
            return;
        var source = selected == VideoTools.BackgroundLayer
            ? BackgroundRegion ?? new Rectangle(Point.Empty, SourceFrameSize) : Regions[selected];
        var fitted = Rectangle.Intersect(initial, Fit(initial, source.Size));
        int availableX = corner.X < 0 ? source.X : SourceFrameSize.Width - source.Right;
        int availableY = corner.Y < 0 ? source.Y : SourceFrameSize.Height - source.Bottom;
        int roomX = VideoTools.MaximumLayerSize.Width - fitted.Width;
        int roomY = VideoTools.MaximumLayerSize.Height - fitted.Height;
        int trimX = CropDelta(-corner.X * delta.X, fitted.Width, source.Width, availableX, roomX);
        int trimY = CropDelta(-corner.Y * delta.Y, fitted.Height, source.Height, availableY, roomY);
        int sourceX = (int)Math.Round(trimX * (double)source.Width / fitted.Width);
        int sourceY = (int)Math.Round(trimY * (double)source.Height / fitted.Height);
        if (sourceX == 0 && sourceY == 0)
        {
            destination = initial;
            return;
        }
        crop = new Rectangle(source.X + (corner.X < 0 ? sourceX : 0),
            source.Y + (corner.Y < 0 ? sourceY : 0), source.Width - sourceX, source.Height - sourceY);
        destination = new Rectangle(fitted.X + (corner.X < 0 ? trimX : 0),
            fitted.Y + (corner.Y < 0 ? trimY : 0), fitted.Width - trimX, fitted.Height - trimY);
        destination.Location = VideoTools.ClampLayerPosition(destination.Location, destination.Size, keepInside: false);
    }

    private static int CropDelta(int delta, int size, int sourceSize, int available, int room)
    {
        int extend = Math.Min(room, (int)Math.Floor(available * (double)size / sourceSize));
        int trim = Math.Min(Math.Max(0, size - MinimumZoneSize),
            (int)Math.Floor((sourceSize - 2) * (double)size / sourceSize));
        return Math.Clamp(delta, -extend, trim);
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
        if (e.Button == MouseButtons.Middle && panOrigin is not null)
        {
            panOrigin = null;
            Capture = false;
            Cursor = Cursors.Default;
            return;
        }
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
        if (!Capture)
            panOrigin = null;
        if (!Capture && dragging)
        {
            dragging = false;
            Invalidate();
        }
    }

    private RectangleF ToBitmapRegion(Rectangle region, Size bitmap)
    {
        float x = (float)bitmap.Width / SourceFrameSize.Width;
        float y = (float)bitmap.Height / SourceFrameSize.Height;
        return new RectangleF(region.X * x, region.Y * y, region.Width * x, region.Height * y);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var image = ImageBounds;
        if (Image is { } source && !image.IsEmpty)
        {
            var g = e.Graphics;
            var state = g.Save();
            g.SetClip(image, System.Drawing.Drawing2D.CombineMode.Intersect);
            g.FillRectangle(Brushes.Black, image);
            float frameScale = (float)image.Width / VideoTools.OutputSize.Width;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            for (int layer = -1; layer < Zones.Length; layer++)
            {
                int i = layer < 0 ? VideoTools.BackgroundLayer : layer;
                if (i >= Zones.Length || layer is VideoTools.BackgroundLayer or VideoTools.SubtitlesLayer)
                    continue;
                if (Zones[i].IsEmpty)
                    continue;
                bool moving = dragging && selected == i;
                var layerBox = moving ? destination : Zones[i];
                if (i == VideoTools.BackgroundLayer)
                {
                    var regionOfBackground = moving && crop is Rectangle trimmedBackground
                        ? trimmedBackground : BackgroundRegion ?? new Rectangle(Point.Empty, SourceFrameSize);
                    var fullFrame = ScreenBounds(Fit(layerBox, regionOfBackground.Size), image);
                    Frames[i].Paint(g, fullFrame, frameScale, () =>
                    {
                        g.DrawImage(source, fullFrame, ToBitmapRegion(regionOfBackground, source.Size), GraphicsUnit.Pixel);
                        using var foregroundShade = new SolidBrush(Color.FromArgb(89, Color.Black));
                        g.FillRectangle(foregroundShade, fullFrame);
                    });
                    continue;
                }
                if (i == VideoTools.LogoLayer)
                {
                    if (Logo is { } logo)
                    {
                        var targetLogo = ScreenBounds(Fit(layerBox, logo.Size), image);
                        Frames[i].Paint(g, targetLogo, frameScale, () => g.DrawImage(logo, targetLogo));
                    }
                    continue;
                }
                if (i >= VideoTools.FirstCaptionLayer)
                {
                    if (captionImages[i - VideoTools.FirstCaptionLayer].Image is { } captionBitmap)
                        g.DrawImage(captionBitmap, ScreenBounds(layerBox, image));
                    continue;
                }
                var region = moving && crop is Rectangle trimmed ? trimmed : Regions[i];
                var target = ScreenBounds(Fit(layerBox, region.Size), image);
                Frames[i].Paint(g, target, frameScale,
                    () => g.DrawImage(source, target, ToBitmapRegion(region, source.Size), GraphicsUnit.Pixel));
            }
            int speechLayer = VideoTools.SubtitlesLayer;
            if (speechBitmap is not null && speechLayer < Zones.Length && !Zones[speechLayer].IsEmpty)
            {
                var speechBox = dragging && selected == speechLayer ? destination : Zones[speechLayer];
                g.DrawImage(speechBitmap, ScreenBounds(speechBox, image));
            }
            if (ShowShortsGuide)
                ShortsGuide.Paint(g, image);
            PaintSnapGuides(g, image);
            g.Restore(state);
        }
        if (selected < 0 || image.IsEmpty)
            return;
        var box = ScreenBounds(dragging ? destination : Zones[selected], image);
        Color color = crop is not null && dragging ? Color.Orange : Color.FromArgb(144, 228, 178);
        using var outline = new Pen(color, 2);
        using var fill = new SolidBrush(color);
        e.Graphics.DrawRectangle(outline, box.X, box.Y, box.Width, box.Height);
        foreach (int x in new[] { -1, 1 })
        foreach (int y in new[] { -1, 1 })
            if (selected < VideoTools.SubtitlesLayer)
                e.Graphics.FillRectangle(fill, HandleBounds(box, image, x, y));
    }
}
