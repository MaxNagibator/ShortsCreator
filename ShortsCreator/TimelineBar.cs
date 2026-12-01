namespace ShortsEditor;

internal sealed class TimelineBar : Control
{
    private readonly bool draggableBounds;
    private double duration;
    private double position;
    private double? start;
    private double? end;
    private double left;
    private double right;
    private (double Left, double Right)? highlightedWindow;
    private bool? editingStart;
    private bool dragging;
    private (int X, double Start, double End)? movingRange;

    public TimelineBar(bool draggableBounds)
    {
        this.draggableBounds = draggableBounds;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(32, 38, 48);
        ForeColor = Color.WhiteSmoke;
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
    }

    public event Action<double, bool>? PositionChanged;
    public event Action<bool, double>? BoundChanged;
    public event Action<double, double>? RangeMoved;

    public void SetDuration(double length)
    {
        duration = length;
        position = 0;
        CenterOn(0, duration);
    }

    public (double Left, double Right) Window => (left, right);
    public bool IsDragging => dragging;

    public void CenterOn(double time, double span)
    {
        double width = Math.Min(span, duration);
        left = Math.Clamp(time - width / 2, 0, duration - width);
        right = left + width;
        Invalidate();
    }

    public void UpdateTimes(double time, double? from, double? to,
        (double Left, double Right)? window = null)
    {
        position = time;
        start = from;
        end = to;
        highlightedWindow = window;
        Invalidate();
    }

    private float X(double time) => (float)((time - left) / (right - left) * Math.Max(1, Width - 1));
    private double TimeAt(int x) => Math.Clamp(left + (right - left) * x / Math.Max(1, Width - 1), 0, duration);
    public bool ContainsTime(double time) => time >= left && time <= right;

    protected override void OnPaint(PaintEventArgs args)
    {
        base.OnPaint(args);
        if (right <= left)
            return;

        var g = args.Graphics;
        using var rangeBrush = new SolidBrush(Color.FromArgb(46, 115, 79));
        using var handlePen = new Pen(Color.FromArgb(144, 228, 178), 3);
        using var cursorPen = new Pen(Color.FromArgb(255, 202, 108), 2);
        if (highlightedWindow is { } window && window.Right - window.Left < right - left)
        {
            using var windowBrush = new SolidBrush(Color.FromArgb(77, 108, 158));
            float width = X(window.Right) - X(window.Left);
            g.FillRectangle(windowBrush, X(window.Left), 3, Math.Max(2, width), Height - 21);
        }
        if (start is double a && end is double b && b > a && b >= left && a <= right)
        {
            float x1 = X(Math.Max(a, left));
            float x2 = X(Math.Min(b, right));
            g.FillRectangle(rangeBrush, x1, 4, x2 - x1, Height - 23);
        }
        if (draggableBounds)
        {
            foreach (var time in new[] { start, end })
            {
                if (time is double value && ContainsTime(value))
                    g.DrawLine(handlePen, X(value), 3, X(value), Height - 19);
            }
        }
        if (ContainsTime(position))
            g.DrawLine(cursorPen, X(position), 2, X(position), Height - 18);

        var labels = new Rectangle(4, Height - 18, Math.Max(1, Width - 8), 17);
        TextRenderer.DrawText(g, VideoTools.Stamp(left), Font, labels, ForeColor, TextFormatFlags.Left);
        TextRenderer.DrawText(g, Text, Font, labels, ForeColor, TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g, VideoTools.Stamp(right), Font, labels, ForeColor, TextFormatFlags.Right);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || right <= left)
            return;
        Focus();
        dragging = true;
        Capture = true;
        editingStart = null;
        movingRange = null;
        if (draggableBounds)
        {
            float startDistance = start is double a && ContainsTime(a) ? Math.Abs(X(a) - e.X) : float.PositiveInfinity;
            float endDistance = end is double b && ContainsTime(b) ? Math.Abs(X(b) - e.X) : float.PositiveInfinity;
            if (startDistance <= 7 && startDistance <= endDistance)
                editingStart = true;
            else if (endDistance <= 7)
                editingStart = false;
            else if (IsInsideRange(e.Location) && start is double from && end is double to)
                movingRange = (e.X, from, to);
        }
        if (editingStart is null && movingRange is null)
            PositionChanged?.Invoke(TimeAt(e.X), false);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragging)
            Drag(e.X, false);
        Cursor = movingRange is not null || !dragging && IsInsideRange(e.Location)
            ? Cursors.SizeWE : Cursors.Default;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && dragging)
        {
            Drag(e.X, true);
            dragging = false;
            Capture = false;
            editingStart = null;
            movingRange = null;
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && dragging)
        {
            dragging = false;
            if (editingStart is null && movingRange is null)
                PositionChanged?.Invoke(position, true);
            editingStart = null;
            movingRange = null;
        }
    }

    private bool IsInsideRange(Point point) => draggableBounds && right > left
        && point.Y >= 4 && point.Y < Height - 19
        && start is double from && end is double to && to > from
        && from >= 0 && to <= Math.Round(duration, 3)
        && point.X > X(from) && point.X < X(to);

    private void Drag(int x, bool final)
    {
        double time = TimeAt(x);
        if (movingRange is { } range)
        {
            double delta = (x - range.X) * (right - left) / Math.Max(1, Width - 1);
            double offset = Math.Clamp(Math.Round(delta, 3), -range.Start,
                Math.Max(0, Math.Round(duration, 3) - range.End));
            RangeMoved?.Invoke(range.Start + offset, range.End + offset);
        }
        else if (editingStart is bool from)
            BoundChanged?.Invoke(from, time);
        else
            PositionChanged?.Invoke(time, final);
    }
}
