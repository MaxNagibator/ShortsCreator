using System.ComponentModel;

namespace ShortsEditor;

public static class EditorApp
{
    public static void Run()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new EditorForm());
    }
}

internal sealed partial class EditorForm : Form
{
    private readonly Panel video = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(19, 22, 28) };
    private readonly TimelineBar overview = new(draggableBounds: false) { Dock = DockStyle.Fill, Text = "Вся запись" };
    private readonly TimelineBar detail = new(draggableBounds: true) { Dock = DockStyle.Fill, Text = "Точная нарезка" };
    private readonly Label clock = new() { AutoSize = true, Text = "00:00:00.000" };
    private readonly ToolStripStatusLabel status = new("Откройте запись");
    private readonly TextBox jump = new() { Width = 105 };
    private readonly Label clipLength = new() { AutoSize = true, Text = "Длительность —" };
    private readonly TextBox start = new() { Width = 105, Text = VideoTools.Stamp(0) };
    private readonly TextBox end = new() { Width = 105, Text = VideoTools.Stamp(0) };
    private readonly TextBox[] regions = VideoTools.Preset.Select(_ => new TextBox { Width = 145 }).ToArray();
    private readonly LayoutPreview preview = new() { Dock = DockStyle.Fill };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 70 };
    private readonly CancellationTokenSource lifetime = new();
    private VlcPlayer? player;
    private SourceVideo? source;
    private double position;
    private double? stopAt;
    private double? deferredSeek;
    private bool scrubbing;
    private double detailSpan = 60;
    private long seekUntil;
    private bool busy;
    private bool switchingSource;
    private Rectangle[] layout = VideoTools.DefaultLayout();
    private Clip? previewedClip;

    public EditorForm() : this(new SceneStore(SceneStore.DefaultPath)) { }

    internal EditorForm(SceneStore sceneStore)
    {
        this.sceneStore = sceneStore;
        Text = "Шортсы — Студия";
        ClientSize = new Size(1440, 780);
        MinimumSize = new Size(1120, 600);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9);
        KeyPreview = true;

        var toolbar = Row();
        toolbar.Controls.AddRange([
            Button("Открыть запись", BrowseAsync), Button("Пуск / пауза", Toggle),
            Center(clock), jump, Button("Перейти", () => Seek(VideoTools.ParseTime(jump.Text)))
        ]);
        jump.AccessibleName = "Время перехода";
        jump.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter)
                return;
            e.SuppressKeyPress = true;
            Guard(() => Seek(VideoTools.ParseTime(jump.Text)));
        };

        var bounds = Row();
        bounds.WrapContents = true;
        start.AccessibleName = "Начало клипа";
        end.AccessibleName = "Конец клипа";
        bounds.Controls.AddRange([
            Button("Начало [I]", () => Mark(start)), start, Button("Конец [O]", () => Mark(end)), end,
            Button("▶ Фрагмент", PlayClip), Button("Стоп-кадр 9:16", PreviewAsync),
            Button("Вся запись", SelectAll), Center(clipLength)
        ]);
        var left = Column();
        left.Controls.Add(video, 0, 0);
        var skip = Row();
        skip.Controls.AddRange([Button("−5 с", () => Seek(position - 5)), Button("+5 с", () => Seek(position + 5))]);
        left.Controls.Add(skip, 0, 1);
        left.Controls.Add(overview, 0, 2);
        left.Controls.Add(detail, 0, 3);
        var zoom = Row();
        zoom.Controls.AddRange([
            Center(new Label { Text = "Окно вокруг курсора", AutoSize = true }),
            Button("10 с", () => ZoomDetail(10)), Button("30 с", () => ZoomDetail(30)),
            Button("1 мин", () => ZoomDetail(60)), Button("5 мин", () => ZoomDetail(300))
        ]);
        left.Controls.Add(zoom, 0, 4);
        left.Controls.Add(bounds, 0, 5);
        left.Controls.Add(toolbar, 0, 6);
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        preview.ZoneEdited += (index, destination, crop) => Guard(() => EditZone(index, destination, crop));
        preview.Margin = new Padding(8, 0, 8, 0);
        var settings = MakeSettings();
        settings.Dock = DockStyle.Top;
        var settingsPane = new Panel
        {
            Dock = DockStyle.Fill, AutoScroll = true, Margin = new Padding(4, 0, 0, 0),
            BackColor = SystemColors.Control
        };
        settingsPane.Controls.Add(settings);

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Padding = new Padding(8, 6, 8, 3)
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 310));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.Controls.Add(left, 0, 0);
        body.Controls.Add(preview, 1, 0);
        body.Controls.Add(settingsPane, 2, 0);
        var statusBar = new StatusStrip();
        statusBar.Items.Add(status);
        Controls.Add(body);
        Controls.Add(statusBar);

        start.TextChanged += (_, _) => RefreshTimelines();
        end.TextChanged += (_, _) => RefreshTimelines();
        overview.PositionChanged += (time, final) => Scrub(time, final, overviewDrag: true);
        detail.PositionChanged += (time, final) => Scrub(time, final, overviewDrag: false);
        detail.BoundChanged += (isStart, time) => (isStart ? start : end).Text = VideoTools.Stamp(time);
        detail.RangeMoved += (from, to) =>
        {
            start.Text = VideoTools.Stamp(from);
            end.Text = VideoTools.Stamp(to);
        };
        timer.Tick += (_, _) => Tick();
        geometryTimer.Tick += async (_, _) => await Guard(RenderGeometryAsync);
        scenes.SelectionChangeCommitted += async (_, _) => await Guard(() => SelectSceneAsync(scenes.SelectedIndex));
        Shown += async (_, _) =>
        {
            Guard(() => PopulateScenes(sceneStore.Read()));
            if (File.Exists(VideoTools.DefaultSource))
                await Guard(() => OpenAsync(VideoTools.DefaultSource));
        };
        FormClosing += (_, e) =>
        {
            if (busy)
            {
                e.Cancel = true;
                lifetime.Cancel();
            }
        };
        FormClosed += (_, _) =>
        {
            timer.Dispose();
            geometryTimer.Dispose();
            lifetime.Cancel();
            player?.Dispose();
            preview.Image?.Dispose();
            lifetime.Dispose();
        };
    }

    private Control MakeSettings()
    {
        var settings = Column();
        settings.AutoSize = true;
        settings.Dock = DockStyle.Bottom;
        settings.Padding = new Padding(6);
        settings.Controls.Add(new Label { Text = "Сцена · Ctrl+1…9", AutoSize = true });
        settings.Controls.Add(scenes);
        var sceneActions = Row();
        sceneActions.Controls.Add(Button("Сохранить", () => SaveScene(saveAs: false)));
        sceneActions.Controls.Add(Button("Сохранить как…", () => SaveScene(saveAs: true)));
        settings.Controls.Add(sceneActions);
        AddLayerSettings(settings);
        AddCaptionSettings(settings);
        settings.Controls.Add(new Label { Text = "Области · x, y, ширина, высота", AutoSize = true,
            Margin = new Padding(3, 10, 3, 3) });
        for (int i = 0; i < regions.Length; i++)
        {
            var row = Row();
            row.Controls.Add(new Label { Text = VideoTools.Preset[i].Name, Width = 91, TextAlign = ContentAlignment.MiddleLeft });
            row.Controls.Add(regions[i]);
            settings.Controls.Add(row);
        }
        var actions = Row();
        actions.Controls.Add(Button("Экспорт MP4", ExportAsync));
        actions.Controls.Add(Button("Стандартная сцена", () => SelectSceneAsync(0)));
        settings.Controls.Add(actions);
        return settings;
    }

    private static TableLayoutPanel Column() => new() { Dock = DockStyle.Fill, ColumnCount = 1,
        Margin = Padding.Empty, ColumnStyles = { new ColumnStyle(SizeType.Percent, 100) } };

    private static FlowLayoutPanel Row() => new() { Dock = DockStyle.Fill, AutoSize = true,
        WrapContents = false, Margin = Padding.Empty };

    private static Label Center(Label label)
    {
        label.Margin = new Padding(6, 7, 6, 0);
        return label;
    }

    private Button Button(string text, Action action) => Button(text, () =>
    {
        action();
        return Task.CompletedTask;
    });

    private Button Button(string text, Func<Task> action)
    {
        var button = new Button { Text = text, AutoSize = true, Height = 27 };
        button.Click += async (_, _) => await Guard(action);
        return button;
    }

    private async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or FormatException or InvalidOperationException
            or Win32Exception or DllNotFoundException or UnauthorizedAccessException or ArgumentException
            or System.Text.Json.JsonException or BadImageFormatException)
        {
            if (!IsDisposed)
                MessageBox.Show(this, error.Message, "Шортсы", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async void Guard(Action action) => await Guard(() =>
    {
        action();
        return Task.CompletedTask;
    });

    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (HandleSceneShortcut(keys))
            return true;
        if (ActiveControl is TextBoxBase or ComboBox)
            return base.ProcessCmdKey(ref message, keys);

        switch (keys)
        {
            case Keys.Space: Guard(Toggle); return true;
            case Keys.Left: Guard(() => MoveOrSeek(-1, 0)); return true;
            case Keys.Right: Guard(() => MoveOrSeek(1, 0)); return true;
            case Keys.Up when preview.SelectedZone >= 0: Guard(() => MoveOrSeek(0, -1)); return true;
            case Keys.Down when preview.SelectedZone >= 0: Guard(() => MoveOrSeek(0, 1)); return true;
            case Keys.Escape when preview.SelectedZone >= 0: preview.ClearSelection(); return true;
            case Keys.I: Mark(start); return true;
            case Keys.O: Mark(end); return true;
            default: return base.ProcessCmdKey(ref message, keys);
        }
    }

    private async Task BrowseAsync()
    {
        using var dialog = new OpenFileDialog { Filter = "Видео|*.mkv;*.mp4;*.mov;*.webm;*.avi|Все файлы|*.*" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            await OpenAsync(dialog.FileName);
    }

    private Task OpenAsync(string path) => WorkAsync("Открываю запись…", async token =>
    {
        SourceVideo loaded;
        using (var probeTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            probeTimeout.CancelAfter(TimeSpan.FromSeconds(15));
            try { loaded = await VideoTools.ProbeAsync(path, probeTimeout.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new IOException("Видео не ответило за 15 секунд. Проверьте доступ к файлу.");
            }
        }
        token.ThrowIfCancellationRequested();
        var newCrops = CropsForSource(loaded);
        nint videoWindow = video.Handle;
        switchingSource = true;
        timer.Stop();
        try
        {
            var playback = player;
            player = await Task.Run(() =>
            {
                // VLC can wait for messages from its video window while stopping the old file.
                var next = playback ?? new VlcPlayer(videoWindow);
                try { next.Open(path); }
                catch
                {
                    if (playback is null)
                        next.Dispose();
                    throw;
                }
                return next;
            });
        }
        finally
        {
            switchingSource = false;
            if (source is not null && !token.IsCancellationRequested)
                timer.Start();
        }
        token.ThrowIfCancellationRequested();
        source = loaded;
        ClearEditHistory();
        position = 0;
        stopAt = null;
        deferredSeek = null;
        seekUntil = 0;
        scrubbing = false;
        overview.SetDuration(source.Duration);
        detail.SetDuration(source.Duration);
        detail.CenterOn(0, detailSpan);
        UpdatePosition(0);
        start.Text = VideoTools.Stamp(0);
        end.Text = VideoTools.Stamp(Math.Min(25, loaded.Duration));
        WriteCrops(newCrops);

        SetPreview(null);
        preview.ClearSelection();
        previewedClip = null;
        timer.Start();
        ActiveControl = null;
        status.Text = $"{Path.GetFileName(path)} · {loaded.Width}×{loaded.Height} · {VideoTools.Stamp(loaded.Duration)}";
    });

    private void Toggle()
    {
        if (source is null || switchingSource)
            return;
        stopAt = null;
        if (player!.IsPlaying)
            player.Pause(true);
        else
            player.Play();
        ActiveControl = null;
    }

    private void Seek(double seconds)
    {
        if (source is null || switchingSource)
            return;
        scrubbing = false;
        double target = Math.Clamp(seconds, 0, Math.Max(0, source.Duration - 0.02));
        if (player!.Time < 0)
            deferredSeek = target;
        else
        {
            player.Seek(target);
            seekUntil = Environment.TickCount64 + 800;
        }
        UpdatePosition(target);
    }

    private void Tick()
    {
        double actual = player!.Time;
        if (actual < 0)
            return;
        if (deferredSeek is double target)
        {
            deferredSeek = null;
            Seek(target);
            return;
        }
        if (scrubbing || Environment.TickCount64 < seekUntil && Math.Abs(actual - position) > 0.45)
            return;
        seekUntil = 0;
        UpdatePosition(actual);
        if (stopAt is double endTime && actual >= endTime)
        {
            player.Pause(true);
            stopAt = null;
        }
    }

    private void UpdatePosition(double time)
    {
        position = time;
        clock.Text = VideoTools.Stamp(time);
        RefreshTimelines();
    }

    private void Scrub(double time, bool final, bool overviewDrag)
    {
        if (switchingSource)
            return;
        scrubbing = !final;
        if (overviewDrag)
            detail.CenterOn(time, detailSpan);
        if (final)
            Seek(time);
        else
            UpdatePosition(time);
    }

    private void ZoomDetail(double span)
    {
        detailSpan = span;
        detail.CenterOn(position, detailSpan);
        RefreshTimelines();
    }

    private void RefreshTimelines()
    {
        if (!scrubbing && !detail.IsDragging && !detail.ContainsTime(position))
            detail.CenterOn(position, detailSpan);
        double? from = TimeOrNull(start.Text);
        double? to = TimeOrNull(end.Text);
        clipLength.Text = from is double a && to is double b && b > a
            && source is not null && b <= Math.Round(source.Duration, 3)
            ? $"Длительность {VideoTools.Stamp(b - a)}"
            : "Длительность —";
        detail.UpdateTimes(position, from, to);
        overview.UpdateTimes(position, from, to, detail.Window);
    }

    private static double? TimeOrNull(string text)
    {
        try { return VideoTools.ParseTime(text); }
        catch (FormatException) { return null; }
    }

    private void Mark(TextBox field)
    {
        if (source is not null)
            field.Text = VideoTools.Stamp(position);
    }

    private void SelectAll()
    {
        if (source is null)
            return;
        start.Text = VideoTools.Stamp(0);
        end.Text = VideoTools.Stamp(source.Duration);
    }

    private (SourceVideo Source, double Start, double End) ReadBounds()
    {
        var input = source ?? throw new InvalidOperationException("Сначала откройте запись");
        double from = VideoTools.ParseTime(start.Text);
        double to = VideoTools.ParseTime(end.Text);
        if (from < 0 || to > Math.Round(input.Duration, 3) || to - from < 1d / 60)
            throw new FormatException("Проверьте границы фрагмента");
        return (input, from, to);
    }

    private Clip ReadClip()
    {
        var (input, from, to) = ReadBounds();
        return new Clip(input, from, to, ReadRegions(input), layout, ReadCaption(), hiddenLayers);
    }

    private Rectangle[] ReadRegions(SourceVideo input) =>
        regions.Select((field, i) => VideoTools.ParseRegion(field.Text, input, VideoTools.Preset[i].Name)).ToArray();

    private void PlayClip()
    {
        if (switchingSource)
            return;
        var (_, from, to) = ReadBounds();
        player!.Play();
        Seek(from);
        stopAt = to;
    }

    private Task PreviewAsync()
    {
        var input = source ?? throw new InvalidOperationException("Сначала откройте запись");
        double time = Math.Min(position, Math.Max(0, input.Duration - 0.02));
        var clip = new Clip(input, time, time, ReadRegions(input), layout, ReadCaption(), hiddenLayers);
        return WorkAsync("Готовлю кадр…", async token =>
        {
            player!.Pause(true);
            stopAt = null;
            await ShowPreviewAsync(clip, token);
            if (clip.Caption != ReadCaption())
                SchedulePreviewRefresh();
        });
    }

    private async Task ShowPreviewAsync(Clip clip, CancellationToken token, int? expectedVersion = null)
    {
        var image = await VideoTools.PreviewAsync(clip, token);
        if (token.IsCancellationRequested)
        {
            image.Dispose();
            token.ThrowIfCancellationRequested();
        }
        if (expectedVersion is int version && version != geometryVersion)
        {
            image.Dispose();
            return;
        }
        previewedClip = clip;
        SetPreviewLayers(clip.Caption);
        preview.Regions = clip.Regions;
        SetPreview(image);
        status.Text = $"Кадр {VideoTools.Stamp(clip.Start)} · стрелки: 1 px · Ctrl+Z: отмена · Esc: снять выделение";
    }

    private void SetPreview(Image? image)
    {
        var previous = preview.Image;
        preview.Image = image;
        previous?.Dispose();
        preview.Invalidate();
    }

    private async Task ExportAsync()
    {
        var clip = ReadClip();
        using var dialog = new SaveFileDialog { Filter = "Видео MP4|*.mp4", DefaultExt = "mp4",
            FileName = $"{Path.GetFileNameWithoutExtension(clip.Source.Path)}_{(int)clip.Start}.mp4" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        if (string.Equals(Path.GetFullPath(dialog.FileName), clip.Source.Path, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Выберите путь, отличный от исходника");
        await WorkAsync("Экспорт MP4…", async token =>
        {
            await VideoTools.ExportAsync(clip, dialog.FileName, token);
            status.Text = $"Готово · {dialog.FileName}";
        });
    }

    private async Task WorkAsync(string text, Func<CancellationToken, Task> action)
    {
        if (busy)
            throw new InvalidOperationException("Дождитесь текущей операции");
        busy = true;
        preview.AllowDrag = false;
        scenes.Enabled = false;
        status.Text = text;
        try { await action(lifetime.Token); }
        catch
        {
            status.Text = "Операция прервана";
            throw;
        }
        finally
        {
            busy = false;
            preview.AllowDrag = true;
            scenes.Enabled = true;
            if (lifetime.IsCancellationRequested && IsHandleCreated)
                BeginInvoke(Close);
        }
    }
}
