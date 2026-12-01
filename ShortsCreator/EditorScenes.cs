namespace ShortsEditor;

internal sealed partial class EditorForm
{
    private record Geometry(Rectangle[] Crops, Rectangle[] Layout, Point? CaptionPosition);

    private readonly ComboBox scenes = new() { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly SceneStore sceneStore;
    private readonly System.Windows.Forms.Timer geometryTimer = new() { Interval = 160 };
    private readonly Stack<Geometry> undo = new();
    private readonly Stack<Geometry> redo = new();
    private SavedScene[] savedScenes = [];
    private SavedScene? activeScene;
    private bool renderingGeometry;
    private int geometryVersion;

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
            case Keys.F5: _ = Guard(PreviewAsync); return true;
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
        if (busy && !renderingGeometry)
        {
            scenes.SelectedIndex = ActiveSceneIndex();
            throw new InvalidOperationException("Дождитесь текущей операции");
        }

        activeScene = index == 0 ? null : savedScenes[index - 1];
        scenes.SelectedIndex = index;
        var nextLayout = activeScene?.Layout.Select(box => box.ToRectangle()).ToArray() ?? VideoTools.DefaultLayout();
        SetHiddenLayers(activeScene?.HiddenLayers ?? 0);
        captionPosition = activeScene is { CaptionX: int x, CaptionY: int y } ? new Point(x, y) : null;
        if (source is null)
            layout = nextLayout;
        else
        {
            var size = SizeOf(source);
            ApplyGeometry(new Geometry(activeScene?.CropsFor(size) ?? DefaultCrops(size), nextLayout, captionPosition));
        }
        ClearEditHistory();
        status.Text = $"Сцена · {activeScene?.Name ?? "Стандартная"}";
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
            geometry.Layout.Select(SceneBox.FromRectangle).ToArray(), hiddenLayers, captionPosition?.X, captionPosition?.Y);
        var items = sceneStore.Save(scene);
        activeScene = scene;
        PopulateScenes(items);
        status.Text = $"Сцена сохранена · {name}";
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

    private Geometry CurrentGeometry(SourceVideo input) => new(ReadRegions(input), layout, captionPosition);

    private void EditZone(int index, Rectangle box, Rectangle? crop)
    {
        if (source is null || busy && !renderingGeometry)
            return;
        var current = CurrentGeometry(source);
        if (index == current.Layout.Length)
        {
            if (preview.Zones[index].Location == box.Location)
                return;
            undo.Push(current);
            redo.Clear();
            ApplyGeometry(current with { CaptionPosition = box.Location });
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
        ApplyGeometry(new Geometry(nextCrops, nextLayout, captionPosition));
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
        box.X = Math.Clamp(box.X + x, 0, VideoTools.OutputSize.Width - box.Width);
        box.Y = Math.Clamp(box.Y + y, 0, VideoTools.OutputSize.Height - box.Height);
        EditZone(index, box, null);
    }

    private void RestoreEdit(Stack<Geometry> from, Stack<Geometry> to)
    {
        if (source is null || busy && !renderingGeometry || from.Count == 0)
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
        captionPosition = geometry.CaptionPosition;
        SetPreviewLayers(ReadCaption());
        preview.Regions = geometry.Crops;
        preview.Invalidate();
        SchedulePreviewRefresh();
    }

    private void SchedulePreviewRefresh()
    {
        geometryVersion++;
        if (previewedClip is not null)
        {
            geometryTimer.Stop();
            geometryTimer.Start();
        }
    }

    private async Task RenderGeometryAsync()
    {
        if (busy)
            return;
        geometryTimer.Stop();
        if (previewedClip is not { } previous || source is null)
            return;
        int version = geometryVersion;
        var geometry = CurrentGeometry(source);
        renderingGeometry = true;
        try
        {
            await WorkAsync("Обновляю кадр…", token => ShowPreviewAsync(previous with
            {
                Layout = geometry.Layout, Regions = geometry.Crops, Caption = ReadCaption(), HiddenLayers = hiddenLayers
            }, token, version));
        }
        finally { renderingGeometry = false; }
    }
}
