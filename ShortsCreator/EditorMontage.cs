namespace ShortsEditor;

internal sealed record SourceRange(double Start, double End)
{
    public DataObject DragData() => new(DataFormats.UnicodeText, FormattableString.Invariant($"ShortsCreator:{Start:R}|{End:R}"));

    public static SourceRange? ReadDragData(IDataObject? data)
    {
        if (data?.GetData(DataFormats.UnicodeText) is not string text || !text.StartsWith("ShortsCreator:", StringComparison.Ordinal))
            return null;
        string[] fields = text["ShortsCreator:".Length..].Split('|');
        if (fields.Length != 2)
            return null;
        try { return new SourceRange(VideoTools.ParseTime(fields[0]), VideoTools.ParseTime(fields[1])); }
        catch (FormatException) { return null; }
    }
}
internal sealed record MontagePart(SourceRange Range, double Speed)
{
    public double Duration => (Range.End - Range.Start) / Speed;
    public override string ToString() =>
        $"{VideoTools.Stamp(Range.Start)} → {VideoTools.Stamp(Range.End)} · {Speed:0.##}×";
}

internal sealed partial class EditorForm
{
    private readonly MontageTimeline montage = new() { Dock = DockStyle.Top, Height = 52, AccessibleName = "Монтажная дорожка" };
    private readonly TrackBar montageSpeed = new() { Width = 220, Height = 31, AutoSize = false,
        TickStyle = TickStyle.BottomRight, TickFrequency = 5, AccessibleName = "Скорость отрезка", LargeChange = 5 };
    private readonly Label montageSpeedLabel = new() { AutoSize = true, Text = "Скорость —" };
    private readonly Label montageLength = new() { AutoSize = true };
    private static readonly double[] Speeds =
    [
        .12, .15, .2, .25, .3, .35, .4, .45, .5, .55, .6, .65, .7, .75, .8, .85, .9, .95,
        1, 1.05, 1.1, 1.15, 1.2, 1.25, 1.3, 1.35, 1.4, 1.45, 1.5, 1.55, 1.6, 1.65,
        1.7, 1.75, 1.8, 1.85, 1.9, 1.95, 2, 2.25, 2.5, 2.75, 3, 3.25, 3.5, 3.75, 4,
        4.5, 5, 5.5, 6, 6.5, 7, 7.5, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20
    ];
    private bool syncingMontage;
    private int playingMontageIndex = -1;
    private Button? montagePlaybackButton;
    private bool montagePaused;

    private Control CreateMontage()
    {
        var panel = Column();
        panel.AutoSize = true;
        panel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        panel.Dock = DockStyle.Top;
        panel.Controls.Add(new Label { Text = "Монтаж", AutoSize = true });
        panel.Controls.Add(montage);
        var actions = Row();
        actions.WrapContents = true;
        montagePlaybackButton = Button("▶ Монтаж", PlayMontage);
        actions.Controls.AddRange([Button("+ Отрезок", () =>
        {
            var (_, from, to) = ReadBounds();
            AddMontagePart(new SourceRange(from, to));
        }), Button("←", () => MoveMontagePart(-1)), Button("→", () => MoveMontagePart(1)),
            montagePlaybackButton, Button("Разрезать [S]", SplitMontagePart), Button("Удалить", RemoveMontagePart), montageSpeed, Center(montageSpeedLabel), Center(montageLength)]);
        panel.Controls.Add(actions);
        montageSpeed.Maximum = Speeds.Length - 1;
        var menu = new ContextMenuStrip();
        var split = menu.Items.Add("Разрезать здесь", null, (_, _) => SplitMontagePart());
        menu.Items.Add("Удалить кусок", null, (_, _) => RemoveMontagePart());
        var earlier = menu.Items.Add("Переместить раньше", null, (_, _) => MoveMontagePart(-1));
        var later = menu.Items.Add("Переместить позже", null, (_, _) => MoveMontagePart(1));
        menu.Opening += (_, e) =>
        {
            e.Cancel = busy || montage.SelectedItem is null;
            split.Enabled = CutSourceTime() is not null;
            earlier.Enabled = montage.SelectedIndex > 0;
            later.Enabled = montage.SelectedIndex >= 0 && montage.SelectedIndex < montage.Items.Count - 1;
        };
        montage.ContextMenuStrip = menu;
        Disposed += (_, _) => menu.Dispose();
        montage.SplitRequested += SplitMontagePart;
        montage.PositionPicked += PickMontagePosition;
        montage.DeleteRequested += RemoveMontagePart;
        montage.CanEdit = () => !busy && source is not null;
        montage.RangeDropped += (range, index) => AddMontagePart(range, index);
        montage.ReorderRequested += (index, insertion) =>
        {
            int target = insertion > index ? insertion - 1 : insertion;
            MoveMontagePart(target - index);
        };
        montage.SelectedIndexChanged += (_, _) => UpdateMontage();
        montage.DoubleClick += (_, _) =>
        {
            if (montage.SelectedItem is MontagePart part)
            {
                SetSelection(part.Range.Start, part.Range.End);
                Seek(part.Range.Start);
            }
        };
        montageSpeed.ValueChanged += (_, _) =>
        {
            if (syncingMontage || busy || montage.SelectedItem is not MontagePart part)
                return;
            StopMontagePlayback();
            int index = montage.SelectedIndex;
            montage.Items[index] = part with { Speed = Speeds[montageSpeed.Value] };
            montage.SelectedIndex = index;
            UpdateMontage();
        };
        UpdateMontage();
        return panel;
    }

    private void AddMontagePart(SourceRange range, int? insertion = null)
    {
        if (busy || source is not { } input || range.Start < 0 || range.End > Math.Round(input.Duration, 3)
            || range.End - range.Start < 1d / 60)
            return;
        StopMontagePlayback();
        int index = Math.Clamp(insertion ?? montage.Items.Count, 0, montage.Items.Count);
        montage.Items.Insert(index, new MontagePart(range, 1));
        montage.Playhead = null;
        montage.SelectedIndex = index;
        UpdateMontage();
    }

    private void MoveMontagePart(int offset)
    {
        int index = montage.SelectedIndex;
        int target = index + offset;
        if (busy || index < 0 || offset == 0 || target < 0 || target >= montage.Items.Count)
            return;
        StopMontagePlayback();
        var item = montage.Items[index];
        montage.Items.RemoveAt(index);
        montage.Items.Insert(target, item);
        montage.Playhead = null;
        montage.SelectedIndex = target;
    }

    private double? CutSourceTime()
    {
        if (montage.SelectedItem is not { } part || montage.Playhead is not double playhead)
            return null;
        double preceding = montage.Items.Take(montage.SelectedIndex).Sum(item => item.Duration);
        double sourceTime = Math.Round(part.Range.Start + (playhead - preceding) * part.Speed, 3);
        double minimum = Math.Max(1, part.Speed) / 60;
        return sourceTime - part.Range.Start >= minimum && part.Range.End - sourceTime >= minimum
            ? sourceTime : null;
    }

    private void SplitMontagePart()
    {
        if (busy || montage.SelectedItem is not { } part || CutSourceTime() is not double cut)
            return;
        int index = montage.SelectedIndex;
        StopMontagePlayback();
        montage.Items[index] = part with { Range = part.Range with { End = cut } };
        montage.Items.Insert(index + 1, part with { Range = part.Range with { Start = cut } });
        montage.SelectedIndex = index + 1;
        UpdateMontage();
    }

    private void RemoveMontagePart()
    {
        int index = montage.SelectedIndex;
        if (busy || index < 0)
            return;
        StopMontagePlayback();
        montage.Items.RemoveAt(index);
        montage.Playhead = null;
        montage.SelectedIndex = Math.Min(index, montage.Items.Count - 1);
        UpdateMontage();
    }

    private void UpdateMontage()
    {
        syncingMontage = true;
        try
        {
            montageSpeed.Enabled = montage.SelectedItem is MontagePart;
            if (montage.SelectedItem is MontagePart part)
            {
                montageSpeed.Value = Math.Max(0, Array.IndexOf(Speeds, part.Speed));
                montageSpeedLabel.Text = $"Скорость {part.Speed:0.##}×";
            }
            else
                montageSpeedLabel.Text = "Скорость —";
        }
        finally { syncingMontage = false; }
        montage.Invalidate();
        montageLength.Text = montage.Items.Count == 0 ? "" :
            $"Итого {VideoTools.Stamp(montage.Duration)}";
    }

    private double MontageOffset(int index) => montage.Items.Take(index).Sum(part => part.Duration);

    private void PickMontagePosition(int index, double time)
    {
        if (busy || source is null || switchingSource || index < 0 || index >= montage.Items.Count)
            return;
        var part = montage.Items[index];
        double insidePart = Math.Clamp(time - MontageOffset(index), 0, part.Duration);
        StopMontagePlayback();
        player!.Pause(true);
        if (!previewSwitch.Checked)
            previewSwitch.Checked = true;
        Seek(Math.Min(part.Range.End, part.Range.Start + insidePart * part.Speed));
    }

    private void PlayMontage()
    {
        if (busy || source is null || switchingSource || montage.Items.Count == 0)
            return;
        if (playingMontageIndex >= 0)
        {
            montagePaused = !montagePaused;
            player!.Pause(montagePaused);
            if (montagePaused)
                RequestPreviewFrame(position);
            UpdateMontagePlaybackButton();
            return;
        }
        if (!previewSwitch.Checked)
            previewSwitch.Checked = true;
        int index = montage.Playhead is not null && montage.SelectedIndex >= 0 ? montage.SelectedIndex : 0;
        var part = montage.Items[index];
        double offset = MontageOffset(index);
        double within = Math.Clamp((montage.Playhead ?? offset) - offset, 0, part.Duration);
        StartMontagePart(index, within < part.Duration - .025 ? within : 0);
    }

    private void StartMontagePart(int index, double offset = 0)
    {
        var part = montage.Items[index];
        playingMontageIndex = index;
        montagePaused = false;
        UpdateMontagePlaybackButton();
        stopAt = null;
        try
        {
            player!.Play();
            if (!player.SetRate(part.Speed))
                throw new InvalidOperationException($"VLC не поддерживает {part.Speed:0.##}× в предпросмотре. Экспорт сохранит скорость.");
            Seek(part.Range.Start + offset * part.Speed, keepMontage: true);
            montage.SelectedIndex = index;
            montage.Playhead = MontageOffset(index) + offset;
            montage.Invalidate();
        }
        catch
        {
            StopMontagePlayback();
            throw;
        }
    }

    private void AdvanceMontage(double actual)
    {
        if (playingMontageIndex < 0 || montagePaused || !player!.IsPlaying)
            return;
        var part = montage.Items[playingMontageIndex];
        montage.Playhead = MontageOffset(playingMontageIndex) +
            Math.Clamp((actual - part.Range.Start) / part.Speed, 0, part.Duration);
        montage.Invalidate();
        if (actual < part.Range.End)
            return;
        int next = playingMontageIndex + 1;
        if (next < montage.Items.Count)
            Guard(() => StartMontagePart(next));
        else
        {
            player.Pause(true);
            StopMontagePlayback();
            RequestPreviewFrame(Math.Max(part.Range.Start, part.Range.End - .02));
        }
    }

    private void StopMontagePlayback()
    {
        if (playingMontageIndex < 0)
            return;
        playingMontageIndex = -1;
        montagePaused = false;
        player?.SetRate(1);
        UpdateMontagePlaybackButton();
    }

    private void UpdateMontagePlaybackButton()
    {
        if (montagePlaybackButton is not null)
            montagePlaybackButton.Text = playingMontageIndex >= 0 && !montagePaused ? "Ⅱ Пауза" : "▶ Монтаж";
    }

    private void SetSelection(double from, double to)
    {
        start.Text = VideoTools.Stamp(from);
        end.Text = VideoTools.Stamp(to);
    }
}