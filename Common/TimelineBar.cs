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
    private bool? editingStart;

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

    public void SetDuration(double length)
    {
        duration = length;
        position = 0;
        Zoom(null);
    }

    public void Zoom(double? span)
    {
        double width = Math.Min(span ?? duration, duration);
        left = Math.Clamp(position - width / 2, 0, duration - width);
        right = left + width;
        Invalidate();
    }

    public void UpdateTimes(double time, double? from, double? to)
    {
        position = time;
        start = from;
        end = to;
        Invalidate();
    }

    private float X(double time) => (float)((time - left) / (right - left) * Math.Max(1, Width - 1));
    private double TimeAt(int x) => Math.Clamp(left + (right - left) * x / Math.Max(1, Width - 1), 0, duration);
    private bool VisibleTime(double time) => time >= left && time <= right;

    protected override void OnPaint(PaintEventArgs args)
    {
        base.OnPaint(args);
        if (right <= left)
            return;

        var g = args.Graphics;
        using var rangeBrush = new SolidBrush(Color.FromArgb(46, 115, 79));
        using var handlePen = new Pen(Color.FromArgb(144, 228, 178), 3);
        using var cursorPen = new Pen(Color.FromArgb(255, 202, 108), 2);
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
                if (time is double value && VisibleTime(value))
                    g.DrawLine(handlePen, X(value), 3, X(value), Height - 19);
            }
        }
        if (VisibleTime(position))
            g.DrawLine(cursorPen, X(position), 2, X(position), Height - 18);

        var labels = new Rectangle(4, Height - 18, Math.Max(1, Width - 8), 17);
        TextRenderer.DrawText(g, VideoTools.Stamp(left), Font, labels, ForeColor, TextFormatFlags.Left);
        TextRenderer.DrawText(g, VideoTools.Stamp(right), Font, labels, ForeColor, TextFormatFlags.Right);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || right <= left)
            return;
        Focus();
        Capture = true;
        editingStart = null;
        if (draggableBounds)
        {
            if (start is double a && VisibleTime(a) && Math.Abs(X(a) - e.X) <= 7)
                editingStart = true;
            else if (end is double b && VisibleTime(b) && Math.Abs(X(b) - e.X) <= 7)
                editingStart = false;
        }
        if (editingStart is null)
            PositionChanged?.Invoke(TimeAt(e.X), false);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Capture)
            Drag(e.X, false);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && Capture)
        {
            Drag(e.X, true);
            Capture = false;
            editingStart = null;
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && MouseButtons != MouseButtons.None && editingStart is null)
            PositionChanged?.Invoke(position, true);
    }

    private void Drag(int x, bool final)
    {
        double time = TimeAt(x);
        if (editingStart is bool from)
            BoundChanged?.Invoke(from, time);
        else
            PositionChanged?.Invoke(time, final);
    }
}
