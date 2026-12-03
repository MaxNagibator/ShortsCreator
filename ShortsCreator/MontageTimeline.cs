namespace ShortsEditor;

internal sealed class MontageTimeline : Control
{
    private const int PaddingX = 7;
    private const int BlocksY = 18;
    private int selected = -1;
    private Point? press;
    private int insertion = -1;
    private bool draggingPart;
    public double? Playhead { get; set; }

    public MontageTimeline()
    {
        DoubleBuffered = true;
        AllowDrop = true;
        BackColor = Color.FromArgb(32, 38, 48);
        ForeColor = Color.WhiteSmoke;
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
    }

    public List<MontagePart> Items { get; } = [];
    public double Duration => Items.Sum(part => part.Duration);
    public Func<bool>? CanEdit { get; set; }
    public event EventHandler? SelectedIndexChanged;
    public event Action<SourceRange, int>? RangeDropped;
    public event Action<int, int>? ReorderRequested;
    public event Action? SplitRequested;
    public event Action<int, double>? PositionPicked;
    public event Action? DeleteRequested;

    public int SelectedIndex
    {
        get => selected;
        set
        {
            value = value >= 0 && value < Items.Count ? value : -1;
            if (value == selected)
                return;
            selected = value;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public MontagePart? SelectedItem => selected >= 0 && selected < Items.Count ? Items[selected] : null;

    private int TrackWidth => Math.Max(1, ClientSize.Width - PaddingX * 2);
    private int X(double seconds, double total) =>
        PaddingX + (total > 0 ? (int)Math.Round(seconds / total * TrackWidth) : 0);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        double total = Duration;
        var g = e.Graphics;
        if (total <= 0)
        {
            TextRenderer.DrawText(g, "Перетащите отрезок сюда", Font, ClientRectangle, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (insertion >= 0)
                g.DrawLine(Pens.Gold, PaddingX, 2, PaddingX, Height - 3);
            return;
        }

        string end = VideoTools.Stamp(total);
        var ruler = new Rectangle(PaddingX, 0, TrackWidth, BlocksY);
        TextRenderer.DrawText(g, "00:00:00.000", Font, ruler, ForeColor, TextFormatFlags.Left);
        TextRenderer.DrawText(g, end, Font, ruler, ForeColor, TextFormatFlags.Right);
        using var regular = new SolidBrush(Color.FromArgb(51, 101, 154));
        using var highlighted = new SolidBrush(Color.FromArgb(59, 140, 113));
        double cumulative = 0;
        for (int i = 0; i < Items.Count; i++)
        {
            var part = Items[i];
            int x = X(cumulative, total);
            cumulative += part.Duration;
            int width = Math.Max(1, X(cumulative, total) - x - 1);
            var box = new Rectangle(x, BlocksY, width, Math.Max(1, Height - BlocksY - 5));
            g.FillRectangle(i == selected ? highlighted : regular, box);
            if (width > 28)
                TextRenderer.DrawText(g, $"{i + 1} · {part.Speed:0.##}× · {part.Duration:0.##} с",
                    Font, box, ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                        | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping);
        }
        if (Playhead is double time)
        {
            int cursor = X(Math.Clamp(time, 0, total), total);
            using var pen = new Pen(Color.White, 2);
            g.DrawLine(pen, cursor, 2, cursor, Height - 2);
        }
        if (insertion >= 0)
        {
            double at = Items.Take(insertion).Sum(part => part.Duration);
            int x = X(at, total);
            using var marker = new Pen(Color.Gold, 2);
            g.DrawLine(marker, x, BlocksY - 3, x, Height - 2);
        }
    }

    private int FindIndex(int x, bool insertionPoint)
    {
        double total = Duration;
        double cumulative = 0;
        for (int i = 0; i < Items.Count; i++)
        {
            double width = Items[i].Duration;
            if (x < X(cumulative + width * (insertionPoint ? .5 : 1), total))
                return i;
            cumulative += width;
        }
        return insertionPoint ? Items.Count : -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button is not (MouseButtons.Left or MouseButtons.Right))
            return;
        Focus();
        int index = e.X >= PaddingX ? FindIndex(e.X, false) : -1;
        Playhead = index >= 0 ? Math.Clamp((e.X - PaddingX) / (double)TrackWidth * Duration, 0, Duration) : null;
        SelectedIndex = index;
        Invalidate();
        press = e.Button == MouseButtons.Left && SelectedItem is not null ? e.Location : null;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.S)
        {
            SplitRequested?.Invoke();
            return true;
        }
        if (keyData == Keys.Delete)
        {
            DeleteRequested?.Invoke();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Button != MouseButtons.Left || press is not Point origin || SelectedItem is null
            || CanEdit?.Invoke() == false || Math.Abs(e.X - origin.X) < SystemInformation.DragSize.Width / 2)
            return;
        press = null;
        draggingPart = true;
        try { DoDragDrop(new DataObject(DataFormats.UnicodeText, "ShortsCreator:montage"), DragDropEffects.Move); }
        finally
        {
            draggingPart = false;
            ClearInsertion();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && press is not null && SelectedIndex >= 0 && Playhead is double time)
            PositionPicked?.Invoke(SelectedIndex, time);
        press = null;
        base.OnMouseUp(e);
    }

    protected override void OnDragEnter(DragEventArgs e) => UpdateDrop(e);
    protected override void OnDragOver(DragEventArgs e) => UpdateDrop(e);

    protected override void OnDragLeave(EventArgs e)
    {
        ClearInsertion();
        base.OnDragLeave(e);
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        int target = FindIndex(PointToClient(new Point(e.X, e.Y)).X, insertionPoint: true);
        ClearInsertion();
        if (CanEdit?.Invoke() == false)
            return;
        if (draggingPart && SelectedIndex >= 0)
            ReorderRequested?.Invoke(SelectedIndex, target);
        else if (SourceRange.ReadDragData(e.Data) is { } range)
            RangeDropped?.Invoke(range, target);
    }

    private void UpdateDrop(DragEventArgs e)
    {
        e.Effect = CanEdit?.Invoke() == false ? DragDropEffects.None :
            draggingPart ? DragDropEffects.Move :
            SourceRange.ReadDragData(e.Data) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        int target = e.Effect == DragDropEffects.None ? -1 :
            FindIndex(PointToClient(new Point(e.X, e.Y)).X, insertionPoint: true);
        if (insertion != target)
        {
            insertion = target;
            Invalidate();
        }
    }

    private void ClearInsertion()
    {
        insertion = -1;
        Invalidate();
    }
}