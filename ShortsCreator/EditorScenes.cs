namespace ShortsEditor;

internal sealed partial class EditorForm
{
    private record CaptionGeometry(Point? Position, LayerFrame? Frame);
    private record Geometry(Rectangle[] Crops, Rectangle[] Layout, CaptionGeometry[] CaptionStyles, Rectangle Background, Rectangle? BackgroundRegion, Rectangle LogoPosition, Point SubtitlePosition, LayerFrame[] Frames);

    private readonly ComboBox scenes = new() { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly SceneStore sceneStore;
    private readonly System.Windows.Forms.Timer geometryTimer = new() { Interval = 70 };
    private readonly Stack<Geometry> undo = new();
    private readonly Stack<Geometry> redo = new();
    private SavedScene[] savedScenes = [];
    private SavedScene? activeScene;

    private bool HandleSceneShortcut(Keys keys)
    {
        if ((keys & Keys.Modifiers) == Keys.Control && (keys & Keys.KeyCode) is >= Keys.D1 and <= Keys.D9)
        {
            int index = (keys & Keys.KeyCode) - Keys.D0;
            if (index <= savedScenes.Length)
                _ = Guard(() => SelectSceneAsync(index));
            return true;
        }
        switch (keys)
        {
            case Keys.Control | Keys.S: Guard(() => SaveScene(saveAs: false)); return true;
            case Keys.Control | Keys.Shift | Keys.S: Guard(() => SaveScene(saveAs: true)); return true;
            case Keys.Control | Keys.Z when ActiveControl is not TextBoxBase:
                Guard(() => RestoreEdit(undo, redo)); return true;
            case Keys.Control | Keys.Y or (Keys.Control | Keys.Shift | Keys.Z) when ActiveControl is not TextBoxBase:
                Guard(() => RestoreEdit(redo, undo)); return true;
            case Keys.Control | Keys.D0: preview.ResetView(); return true;
            case Keys.F5: _ = Guard(TogglePreviewAsync); return true;
            default: return false;
        }
    }

    private static Size SizeOf(SourceVideo input) => new(input.Width, input.Height);

    private static Rectangle[] DefaultCrops(Size size) => VideoTools.Preset.Select(item =>
        SavedScene.Scale(item.Region, new Size(1920, 1080), size)).ToArray();

    private Rectangle[] CropsForSource(SourceVideo input)
    {
        var size = SizeOf(input);
        if (source is not null)
        {
            try
            {
                var oldSize = SizeOf(source);
                return ReadRegions(source).Select(box => SavedScene.Scale(box, oldSize, size)).ToArray();
            }
            catch (FormatException) { }
        }
        return activeScene?.CropsFor(size) ?? DefaultCrops(size);
    }

    private void WriteCrops(Rectangle[] crops)
    {
        for (int i = 0; i < crops.Length; i++)
            regions[i].Text = VideoTools.FormatRegion(crops[i]);
    }

    private void PopulateScenes(SavedScene[] items)
    {
        savedScenes = items;
        scenes.Items.Clear();
        scenes.Items.Add("Стандартная");
        for (int i = 0; i < items.Length; i++)
            scenes.Items.Add(i < 9 ? $"{i + 1}  {items[i].Name}" : items[i].Name);
        scenes.SelectedIndex = ActiveSceneIndex();
    }

    private int ActiveSceneIndex() => Array.FindIndex(savedScenes,
        item => string.Equals(item.Name, activeScene?.Name, StringComparison.OrdinalIgnoreCase)) + 1;

    private Task SelectSceneAsync(int index)
    {
        if (index < 0 || index > savedScenes.Length)
            return Task.CompletedTask;
        if (busy)
        {
            scenes.SelectedIndex = ActiveSceneIndex();
            throw new InvalidOperationException("Дождитесь текущей операции");
        }

        activeScene = index == 0 ? null : savedScenes[index - 1];
        scenes.SelectedIndex = index;
        var nextLayout = activeScene?.Layout.Select(box => box.ToRectangle()).ToArray() ?? VideoTools.DefaultLayout();
        var savedBackground = activeScene?.Background?.ToRectangle();
        background = savedBackground is Rectangle box && box.Size != VideoTools.OutputSize
            ? box : DefaultBackground();
        backgroundRegion = activeScene is { BackgroundRegion: SceneBox savedCrop } scene
            ? SavedScene.Scale(savedCrop.ToRectangle(), new Size(scene.SourceWidth, scene.SourceHeight),
                source is null ? new Size(scene.SourceWidth, scene.SourceHeight) : SizeOf(source))
            : null;
        int mask = activeScene?.HiddenLayers ?? 0;
        if (activeScene?.Captions is null)
        {
            bool hiddenBackground = activeScene?.Background is null || (mask & (1 << 5)) != 0;
            mask = (mask & 15) | (hiddenBackground ? 1 << VideoTools.BackgroundLayer : 0);
        }
        SetHiddenLayers(mask);
        LoadSceneCaptions(activeScene);
        layerFrames = LayerFrame.Normalize(activeScene?.Frames);
        LoadLogo(activeScene?.Logo);
        subtitlePosition = activeScene is { SubtitleX: int subtitleX, SubtitleY: int subtitleY }
            ? VideoTools.ClampLayerPosition(new Point(subtitleX, subtitleY), SpeechTrack.DefaultPosition.Size, keepInside: true)
            : SpeechTrack.DefaultPosition.Location;
        if (source is null)
            layout = nextLayout;
        else
        {
            var size = SizeOf(source);
            ApplyGeometry(new Geometry(activeScene?.CropsFor(size) ?? DefaultCrops(size), nextLayout, CaptionStyles(), background, backgroundRegion, logoPosition, subtitlePosition, layerFrames));
        }
        ClearEditHistory();
        status.Text = $"Сцена · {activeScene?.Name ?? "Стандартная"}";
        SavePreferences(preferences with { LastScene = activeScene?.Name });
        return Task.CompletedTask;
    }

    private void SaveScene(bool saveAs)
    {
        var input = source ?? throw new InvalidOperationException("Сначала откройте запись");
        var geometry = CurrentGeometry(input);
        string? name = saveAs || activeScene is null ? AskSceneName() : activeScene.Name;
        if (name is null)
            return;

        var scene = new SavedScene(name, input.Width, input.Height,
            geometry.Crops.Select(SceneBox.FromRectangle).ToArray(),
            geometry.Layout.Select(SceneBox.FromRectangle).ToArray(), hiddenLayers, Background: SceneBox.FromRectangle(background),
            BackgroundRegion: backgroundRegion is Rectangle crop ? SceneBox.FromRectangle(crop) : null,
            Captions: captions.Select(StoreCaption).ToArray(),
            Logo: logoPath is null ? null : new SavedLogo(logoPath, SceneBox.FromRectangle(logoPosition)),
            SubtitleX: subtitlePosition.X, SubtitleY: subtitlePosition.Y, Frames: layerFrames);
        var items = sceneStore.Save(scene);
        activeScene = scene;
        PopulateScenes(items);
        status.Text = $"Сцена сохранена · {name}";
        SavePreferences(preferences with { LastScene = name });
    }

    private string? AskSceneName()
    {
        using var dialog = new Form { Text = "Сохранить сцену", StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            ShowInTaskbar = false, ClientSize = new Size(360, 104), Font = Font };
        var name = new TextBox { Dock = DockStyle.Top, MaxLength = 80, AccessibleName = "Название сцены",
            PlaceholderText = "Название сцены" };
        var save = new Button { Text = "Сохранить", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Отмена", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = Row();
        buttons.Dock = DockStyle.Bottom;
        buttons.Controls.AddRange([save, cancel]);
        dialog.Padding = new Padding(12);
        dialog.Controls.Add(name);
        dialog.Controls.Add(buttons);
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        save.Enabled = false;
        name.TextChanged += (_, _) => save.Enabled = !string.IsNullOrWhiteSpace(name.Text);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return null;
        string result = name.Text.Trim();
        if (savedScenes.Any(item => string.Equals(item.Name, result, StringComparison.OrdinalIgnoreCase))
            && MessageBox.Show(this, $"Заменить сцену «{result}»?", "Сохранить сцену",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return null;
        return result;
    }

    private CaptionGeometry[] CaptionStyles() => captions.Select(item => new CaptionGeometry(item.Position, item.Frame)).ToArray();

    private Geometry CurrentGeometry(SourceVideo input) => new(ReadRegions(input), layout, CaptionStyles(), background, backgroundRegion, logoPosition, subtitlePosition, layerFrames);

    private void EditZone(int index, Rectangle box, Rectangle? crop)
    {
        if (source is null || busy)
            return;
        var current = CurrentGeometry(source);
        if (index == VideoTools.BackgroundLayer)
        {
            if (box == background && (crop is null || crop == backgroundRegion))
                return;
            undo.Push(current);
            redo.Clear();
            ApplyGeometry(current with { Background = box, BackgroundRegion = crop ?? backgroundRegion });
            return;
        }
        if (index == VideoTools.LogoLayer)
        {
            if (box == logoPosition)
                return;
            undo.Push(current);
            redo.Clear();
            ApplyGeometry(current with { LogoPosition = box });
            return;
        }
        if (index == VideoTools.SubtitlesLayer)
        {
            if (box.Location == subtitlePosition)
                return;
            undo.Push(current);
            redo.Clear();
            ApplyGeometry(current with { SubtitlePosition = box.Location });
            return;
        }
        if (index >= VideoTools.FirstCaptionLayer)
        {
            if (LayerPlacement(index).Location == box.Location)
                return;
            undo.Push(current);
            redo.Clear();
            var styles = current.CaptionStyles.ToArray();
            int slot = index - VideoTools.FirstCaptionLayer;
            styles[slot] = styles[slot] with { Position = box.Location };
            ApplyGeometry(current with { CaptionStyles = styles });
            return;
        }
        if (current.Layout[index] == box && (crop is null || crop == current.Crops[index]))
            return;

        var nextLayout = current.Layout.ToArray();
        var nextCrops = current.Crops.ToArray();
        nextLayout[index] = box;
        if (crop is Rectangle trimmed)
            nextCrops[index] = trimmed;
        undo.Push(current);
        redo.Clear();
        ApplyGeometry(new Geometry(nextCrops, nextLayout, CaptionStyles(), background, backgroundRegion, logoPosition, subtitlePosition, layerFrames));
    }

    private void MoveOrSeek(int x, int y)
    {
        int index = preview.SelectedZone;
        if (index < 0)
        {
            Seek(position + x * 5);
            return;
        }
        var box = preview.Zones[index];
        box.Location = VideoTools.ClampLayerPosition(new Point(box.X + x, box.Y + y), box.Size,
            keepInside: index >= VideoTools.SubtitlesLayer);
        EditZone(index, box, null);
    }

    private void RestoreEdit(Stack<Geometry> from, Stack<Geometry> to)
    {
        if (source is null || busy || from.Count == 0)
            return;
        to.Push(CurrentGeometry(source));
        ApplyGeometry(from.Pop());
    }

    private void ClearEditHistory()
    {
        undo.Clear();
        redo.Clear();
    }

    private void ApplyGeometry(Geometry geometry)
    {
        layout = geometry.Layout;
        WriteCrops(geometry.Crops);
        for (int i = 0; i < captions.Count; i++)
            captions[i] = captions[i] with { Position = geometry.CaptionStyles[i].Position, Frame = geometry.CaptionStyles[i].Frame };
        background = geometry.Background;
        logoPosition = geometry.LogoPosition;
        subtitlePosition = geometry.SubtitlePosition;
        layerFrames = geometry.Frames;
        backgroundRegion = geometry.BackgroundRegion;
        preview.Regions = geometry.Crops;
        RefreshCropProperties();
        RefreshFrameProperties();
        RefreshLayerPlacement();
        SchedulePreviewRefresh();
    }

    private void SchedulePreviewRefresh()
    {
        if (preview.Image is null || source is null)
            return;
        try { preview.Regions = ReadRegions(source); }
        catch (FormatException) { }
        SetPreviewLayers();
        RefreshSpeechPreview();
    }
}
