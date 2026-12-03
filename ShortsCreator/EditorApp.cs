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
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 25 };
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
    private readonly CheckBox previewSwitch = new() { Text = "Предпросмотр 9:16", Appearance = Appearance.Button,
        AutoSize = true, Height = 27 };
    private int playbackPreviewIntervalMs = 50;
    private double? requestedFrame;
    private long nextPlaybackPreview;
    private bool requestedDuringPlayback;
    private Task<Bitmap?>? snapshotTask;
    private bool waitingToClose;
    private bool fetchingFrame;
    private int previewSession;

    public EditorForm() : this(new SceneStore(SceneStore.DefaultPath)) { }

    internal EditorForm(SceneStore sceneStore)
    {
        this.sceneStore = sceneStore;
        preferencesPath = sceneStore.PreferencesPath;
        preferences = StudioPreferences.Load(preferencesPath);
        Text = "Шортсы — Студия";
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize = new Size(1440, 780);
        MinimumSize = new Size(1120, 600);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9);
        KeyPreview = true;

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
            Button("▶ Фрагмент", PlayClip), previewSwitch,
            Button("Вся запись", SelectAll), Center(clipLength)
        ]);
        var left = Column();
        left.AutoSize = true;
        left.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        left.Dock = DockStyle.Top;
        var skip = Row();
        skip.WrapContents = true;
        skip.Controls.AddRange([SkipButton(-30), SkipButton(-10), SkipButton(-5), Button("Пуск / пауза", Toggle),
            SkipButton(5), SkipButton(10), SkipButton(30), Center(clock), jump,
            Button("Перейти", () => Seek(VideoTools.ParseTime(jump.Text))), Button("Открыть запись", BrowseAsync)]);
        left.Controls.Add(skip, 0, 0);
        left.Controls.Add(overview, 0, 1);
        left.Controls.Add(detail, 0, 2);
        var zoom = Row();
        zoom.Controls.AddRange([
            Center(new Label { Text = "Окно вокруг курсора", AutoSize = true }),
            Button("10 с", () => ZoomDetail(10)), Button("30 с", () => ZoomDetail(30)),
            Button("1 мин", () => ZoomDetail(60)), Button("5 мин", () => ZoomDetail(300))
        ]);
        left.Controls.Add(zoom, 0, 3);
        left.Controls.Add(bounds, 0, 4);
        left.Controls.Add(CreateMontage(), 0, 5);
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        left.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        preview.ZoneEdited += (index, destination, crop) => Guard(() => EditZone(index, destination, crop));
        var settings = MakeSettings();
        settings.Dock = DockStyle.Top;
        var settingsPane = new Panel
        {
            Dock = DockStyle.Fill, AutoScroll = true, Margin = new Padding(4, 0, 0, 0),
            BackColor = SystemColors.Control
        };
        settingsPane.Controls.Add(settings);

        var right = new SplitContainer
        {
            Dock = DockStyle.Fill, Width = 690, SplitterWidth = 8, SplitterDistance = 372,
            Panel1MinSize = 140, Panel2MinSize = 240, FixedPanel = FixedPanel.Panel2,
            BackColor = SystemColors.ControlLight, AccessibleName = "Предпросмотр и настройки"
        };
        right.Panel1.Controls.Add(CreatePreviewPane());
        right.Panel2.Controls.Add(settingsPane);

        var columns = new SplitContainer
        {
            Dock = DockStyle.Fill, Width = 1424, SplitterWidth = 8, SplitterDistance = 724,
            Panel1MinSize = 460, Panel2MinSize = 388,
            BackColor = SystemColors.ControlLight, AccessibleName = "Исходное видео и предпросмотр"
        };
        var transport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = SystemColors.Control };
        transport.Controls.Add(left);
        var sourcePane = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Height = 750,
            SplitterWidth = 8, SplitterDistance = 455, Panel1MinSize = 100, Panel2MinSize = 100,
            FixedPanel = FixedPanel.Panel2, BackColor = SystemColors.ControlLight,
            AccessibleName = "Исходное видео и управление"
        };
        sourcePane.Panel1.Controls.Add(video);
        sourcePane.Panel2.Controls.Add(transport);
        columns.Panel1.Controls.Add(sourcePane);
        columns.Panel2.Controls.Add(right);

        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 6, 8, 3) };
        body.Controls.Add(columns);
        var statusBar = new StatusStrip();
        statusBar.Items.Add(status);
        Controls.Add(body);
        Controls.Add(statusBar);

        start.TextChanged += (_, _) => RefreshTimelines();
        end.TextChanged += (_, _) => RefreshTimelines();
        overview.PositionChanged += (time, final) => Scrub(time, final, overviewDrag: true);
        detail.PositionChanged += (time, final) => Scrub(time, final, overviewDrag: false);
        detail.BoundChanged += (isStart, time) => (isStart ? start : end).Text = VideoTools.Stamp(time);
        detail.RangeMoved += SetSelection;
        overview.RangeMoved += SetSelection;
        overview.AddToMontageRequested += range => AddMontagePart(range);
        detail.AddToMontageRequested += range => AddMontagePart(range);
        timer.Tick += (_, _) => Tick();
        geometryTimer.Tick += async (_, _) => await Guard(FetchPreviewFrameAsync);
        previewSwitch.CheckedChanged += (_, _) =>
        {
            if (previewSwitch.Checked)
                RequestPreviewFrame(position);
            else
                ClearPreviewFrame();
        };
        scenes.SelectionChangeCommitted += async (_, _) => await Guard(() => SelectSceneAsync(scenes.SelectedIndex));
        Shown += async (_, _) =>
        {
            await Guard(async () =>
            {
                PopulateScenes(sceneStore.Read());
                if (preferences.LastScene is not { } last)
                    return;
                int index = Array.FindIndex(savedScenes, scene => string.Equals(scene.Name, last, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                    await SelectSceneAsync(index + 1);
            });
            if (File.Exists(VideoTools.DefaultSource))
                await Guard(async () =>
                {
                    await OpenAsync(VideoTools.DefaultSource);
                    const double clipStart = 1 * 3600 + 33 * 60 + 57;
                    const double clipEnd = 1 * 3600 + 34 * 60 + 35.676;
                    start.Text = VideoTools.Stamp(clipStart);
                    end.Text = VideoTools.Stamp(clipEnd);
                    Seek(clipStart);
                });
        };
        FormClosing += async (_, e) =>
        {
            if (snapshotTask is { IsCompleted: false } pending)
            {
                e.Cancel = true;
                if (!waitingToClose)
                {
                    waitingToClose = true;
                    try { await pending; }
                    catch (Exception) { }
                    if (!IsDisposed)
                        BeginInvoke(Close);
                }
                return;
            }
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
            logoImage?.Dispose();
            foreach (var field in regions)
                field.Dispose();
            lifetime.Dispose();
        };
    }

    private Control CreatePreviewPane()
    {
        var panel = Column();
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.Controls.Add(preview, 0, 0);

        var controls = Column();
        controls.AutoSize = true;
        controls.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        controls.BackColor = SystemColors.Control;
        var label = new Label { Text = $"Предпросмотр · {preferences.PreviewFps} кадров/с", AutoSize = true, Margin = new Padding(6, 4, 6, 0) };
        var slider = new TrackBar
        {
            Minimum = 1, Maximum = 12, Value = preferences.PreviewFps / 5, LargeChange = 1, SmallChange = 1,
            AutoSize = false, Height = 28, Dock = DockStyle.Top,
            AccessibleName = "Кадры в секунду предпросмотра, шаг 5"
        };
        ApplyPreviewFps(preferences.PreviewFps);
        slider.ValueChanged += (_, _) =>
        {
            int fps = slider.Value * 5;
            ApplyPreviewFps(fps);
            SavePreferences(preferences with { PreviewFps = fps });
            label.Text = $"Предпросмотр · {fps} кадров/с";
        };
        controls.Controls.Add(label);
        controls.Controls.Add(slider);
        panel.Controls.Add(controls, 0, 1);
        return panel;
    }

    private void ApplyPreviewFps(int fps)
    {
        playbackPreviewIntervalMs = (int)Math.Ceiling(1000d / fps);
        timer.Interval = Math.Min(25, playbackPreviewIntervalMs);
        nextPlaybackPreview = 0;
    }

    private Control MakeSettings()
    {
        var settings = Column();
        settings.AutoSize = true;
        settings.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        settings.Padding = new Padding(6);

        var scene = AddSettingsGroup(settings, "Сцена · Ctrl+1…9");
        scene.Controls.Add(scenes);
        var sceneActions = Row();
        sceneActions.WrapContents = true;
        sceneActions.Controls.Add(Button("Сохранить", () => SaveScene(saveAs: false)));
        sceneActions.Controls.Add(Button("Сохранить как…", () => SaveScene(saveAs: true)));
        sceneActions.Controls.Add(Button("Стандартная сцена", () => SelectSceneAsync(0)));
        scene.Controls.Add(sceneActions);

        var layers = AddSettingsGroup(settings, "Слои");
        AddLayerSettings(layers);
        AddCaptionSettings(layers);

        var properties = AddSettingsGroup(settings, "Свойства слоя");
        layerPropertiesGroup = properties.Parent;
        AddLayerPropertyPanels(properties);
        AddSubtitleSettings(AddSettingsGroup(settings, "Субтитры"));

        var output = AddSettingsGroup(settings, "Экспорт");
        output.Controls.Add(Button("Экспорт MP4", ExportAsync));
        AddExportHistory(output);
        return settings;
    }

    private static TableLayoutPanel AddSettingsGroup(TableLayoutPanel settings, string title)
    {
        var group = new GroupBox
        {
            Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top, Padding = new Padding(8, 4, 8, 7), Margin = new Padding(0, 0, 0, 7)
        };
        var body = Column();
        body.Dock = DockStyle.Top;
        body.AutoSize = true;
        body.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        group.Controls.Add(body);
        settings.Controls.Add(group);
        return body;
    }

    private static TableLayoutPanel Column() => new() { Dock = DockStyle.Fill, ColumnCount = 1,
        Margin = Padding.Empty, ColumnStyles = { new ColumnStyle(SizeType.Percent, 100) } };

    private static FlowLayoutPanel Row() => new() { Dock = DockStyle.Fill, AutoSize = true,
        WrapContents = false, Margin = Padding.Empty };

    private Button SkipButton(int seconds)
    {
        string sign = seconds < 0 ? "−" : "+";
        var button = Button($"{sign}{Math.Abs(seconds)} с", () => Seek(position + seconds));
        button.AutoSize = false;
        button.Width = 46;
        button.Margin = new Padding(1, 3, 1, 3);
        return button;
    }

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
        StopMontagePlayback();
        switchingSource = true;
        timer.Stop();
        try
        {
            if (snapshotTask is { IsCompleted: false } pending)
            {
                try { await pending; }
                catch (Exception) { }
            }
            token.ThrowIfCancellationRequested();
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
        if (backgroundRegion is Rectangle crop)
        {
            Size oldSize = source is not null ? SizeOf(source)
                : activeScene is not null ? new Size(activeScene.SourceWidth, activeScene.SourceHeight) : SizeOf(loaded);
            backgroundRegion = SavedScene.Scale(crop, oldSize, SizeOf(loaded));
        }
        if (!string.Equals(source?.Path, loaded.Path, StringComparison.OrdinalIgnoreCase))
        {
            montage.Items.Clear();
            montage.Playhead = null;
            montage.SelectedIndex = -1;
            UpdateMontage();
        }
        source = loaded;
        Text = $"Шортсы — Студия · {Path.GetFileName(loaded.Path)}";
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
        UpdateLayerProperties();

        ClearPreviewFrame();
        preview.Regions = newCrops;
        preview.SourceFrameSize = SizeOf(loaded);
        RequestPreviewFrame(0);
        timer.Start();
        ActiveControl = null;
        status.Text = $"{Path.GetFileName(path)} · {loaded.Width}×{loaded.Height} · {VideoTools.Stamp(loaded.Duration)}";
    });

    private void Toggle()
    {
        if (source is null || switchingSource)
            return;
        if (playingMontageIndex >= 0)
        {
            PlayMontage();
            ActiveControl = null;
            return;
        }
        stopAt = null;
        if (player!.IsPlaying)
        {
            player.Pause(true);
            RequestPreviewFrame(position);
        }
        else
            player.Play();
        ActiveControl = null;
    }

    private void Seek(double seconds, bool keepMontage = false)
    {
        if (source is null || switchingSource)
            return;
        if (!keepMontage)
            StopMontagePlayback();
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
        previewSession++;
        RequestPreviewFrame(target);
    }

    private void Tick()
    {
        double actual = player!.Time;
        if (actual < 0)
            return;
        if (deferredSeek is double target)
        {
            deferredSeek = null;
            Seek(target, keepMontage: playingMontageIndex >= 0);
            return;
        }
        double seekTolerance = playingMontageIndex >= 0 ? Math.Max(.45, montage.Items[playingMontageIndex].Speed * .09) : .45;
        if (scrubbing || Environment.TickCount64 < seekUntil && Math.Abs(actual - position) > seekTolerance)
            return;
        seekUntil = 0;
        UpdatePosition(actual);
        if (preview.Image is not null && player.IsPlaying && CurrentSpeech(source!) is not null)
        {
            previewFrameTime = actual;
            RefreshSpeechPreview();
        }
        if (playingMontageIndex >= 0)
            AdvanceMontage(actual);
        if (stopAt is double endTime && actual >= endTime)
        {
            player.Pause(true);
            RequestPreviewFrame(position);
            stopAt = null;
        }
        else if (previewSwitch.Checked && !busy && !waitingToClose && player.IsPlaying
            && Environment.TickCount64 >= nextPlaybackPreview)
        {
            long now = Environment.TickCount64;
            nextPlaybackPreview = Math.Max(nextPlaybackPreview + playbackPreviewIntervalMs, now + 1);
            if (requestedFrame is null || requestedDuringPlayback)
                RequestPreviewFrame(position, duringPlayback: true);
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
        {
            UpdatePosition(time);
            RequestPreviewFrame(time);
        }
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
        return CreateClip(input, from, to);
    }

    private Clip CreateClip(SourceVideo input, double from, double to)
    {
        return new Clip(input, from, to, ReadRegions(input), layout, captions.ToArray(), hiddenLayers, background, backgroundRegion, CurrentSpeech(input),
            logoPath is not null && (hiddenLayers & (1 << VideoTools.LogoLayer)) == 0
                ? new SavedLogo(logoPath, SceneBox.FromRectangle(logoPosition)) : null, subtitlePosition, Frames: layerFrames);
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

    private Task TogglePreviewAsync()
    {
        previewSwitch.Checked = !previewSwitch.Checked;
        return Task.CompletedTask;
    }

    private void ClearPreviewFrame()
    {
        previewSession++;
        requestedFrame = null;
        geometryTimer.Stop();
        preview.ClearSelection();
        previewFrameTime = null;
        RefreshSpeechPreview();
        SetPreview(null);
    }

    private void RequestPreviewFrame(double time, bool duringPlayback = false)
    {
        if (!previewSwitch.Checked || source is null)
            return;
        requestedDuringPlayback = duringPlayback;
        requestedFrame = Math.Clamp(time, 0, Math.Max(0, source.Duration - 0.05));
        if (duringPlayback && !fetchingFrame)
            _ = Guard(FetchPreviewFrameAsync);
        else
            geometryTimer.Start();
    }

    private async Task FetchPreviewFrameAsync()
    {
        if (fetchingFrame)
            return;
        geometryTimer.Stop();
        if (requestedFrame is not double time || source is not { } input || !previewSwitch.Checked)
            return;
        bool duringPlayback = requestedDuringPlayback;
        if (duringPlayback && (busy || switchingSource || waitingToClose || !player!.IsPlaying))
        {
            requestedFrame = null;
            return;
        }
        requestedFrame = null;
        int session = previewSession;
        fetchingFrame = true;
        var token = lifetime.Token;
        try
        {
            Bitmap? frame = null;
            if (duringPlayback)
            {
                var playback = player!;
                snapshotTask = Task.Run(playback.CaptureFrame);
                try { frame = await snapshotTask; }
                finally { snapshotTask = null; }
            }
            if (session != previewSession || switchingSource || waitingToClose || token.IsCancellationRequested)
            {
                frame?.Dispose();
                return;
            }
            frame ??= await VideoTools.ReadFrameAsync(input, time, token, fast: duringPlayback);
            if (token.IsCancellationRequested || session != previewSession)
            {
                frame.Dispose();
                return;
            }
            previewFrameTime = duringPlayback ? position : time;
            RefreshSpeechPreview();
            SetPreview(frame);
            SchedulePreviewRefresh();
        }
        catch (Exception error) when (duringPlayback && error is InvalidDataException or InvalidOperationException)
        {
            if (session == previewSession)
            {
                nextPlaybackPreview = Environment.TickCount64 + 1000;
                status.Text = "Предпросмотр пропустил кадр";
            }
        }
        finally
        {
            fetchingFrame = false;
            if (!token.IsCancellationRequested && requestedFrame is not null)
                geometryTimer.Start();
        }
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
        var parts = montage.Items.ToArray();
        var input = source ?? throw new InvalidOperationException("Сначала откройте запись");
        var clip = parts.Length == 0 ? ReadClip() : CreateClip(input, parts[0].Range.Start, parts[0].Range.End);
        using var dialog = new SaveFileDialog { Filter = "Видео MP4|*.mp4", DefaultExt = "mp4",
            FileName = $"{Path.GetFileNameWithoutExtension(clip.Source.Path)}_{(int)clip.Start}.mp4" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        if (string.Equals(Path.GetFullPath(dialog.FileName), clip.Source.Path, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Выберите путь, отличный от исходника");
        await WorkAsync("Экспорт MP4…", async token =>
        {
            if (parts.Length == 0)
                await VideoTools.ExportAsync(clip, dialog.FileName, token);
            else
                await VideoTools.ExportMontageAsync(clip, parts, dialog.FileName, token,
                    (done, total) => status.Text = $"Экспорт монтажа · {done}/{total}");
            status.Text = $"Готово · {dialog.FileName}";
            RecordExport(Path.GetFullPath(dialog.FileName));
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
