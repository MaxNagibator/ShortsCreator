namespace ShortsEditor;

internal sealed partial class EditorForm
{
    private readonly CheckedListBox layerList = new() { Dock = DockStyle.Top, CheckOnClick = false,
        Height = 133, IntegralHeight = false, AccessibleName = "Видимые слои" };
    private int hiddenLayers = 1 << VideoTools.BackgroundLayer;
    private Rectangle background = VideoTools.DefaultBackground(new Size(1920, 1080));
    private Rectangle? backgroundRegion;
    private bool syncingLayers;

    private void AddLayerSettings(TableLayoutPanel settings)
    {
        layerList.Items.Add("Основная сцена · игра", true);
        foreach (var item in VideoTools.Preset.Skip(1))
            layerList.Items.Add(item.Name, true);
        layerList.Items.Add("Фон · весь исходник", false);
        layerList.Items.Add("Логотип", true);
        layerList.Items.Add("Субтитры", true);
        settings.Controls.Add(layerList);
        var shortsGuide = new CheckBox { Text = "Маска YouTube Shorts", AutoSize = true };
        shortsGuide.CheckedChanged += (_, _) =>
        {
            preview.ShowShortsGuide = shortsGuide.Checked;
            preview.Invalidate();
        };
        settings.Controls.Add(shortsGuide);
        AddLayerMenu();
        RebuildCaptionRows(-1);
        layerList.ItemCheck += (_, e) =>
        {
            if (syncingLayers)
                return;
            bool visible = e.NewValue == CheckState.Checked;
            if (e.Index >= VideoTools.FirstCaptionLayer)
            {
                int slot = e.Index - VideoTools.FirstCaptionLayer;
                captions[slot] = captions[slot] with { Visible = visible };
            }
            else
            {
                int bit = 1 << e.Index;
                hiddenLayers = visible ? hiddenLayers & ~bit : hiddenLayers | bit;
            }
            SchedulePreviewRefresh();
        };
        layerList.SelectedIndexChanged += (_, _) =>
        {
            int slot = layerList.SelectedIndex - VideoTools.FirstCaptionLayer;
            if (syncingLayers)
                return;
            if (slot >= 0 && slot < captions.Count)
                LoadCaptionEditor(slot);
            UpdateLayerProperties();
        };
        preview.ZoneSelected += index =>
        {
            if (index >= -1 && index < layerList.Items.Count)
                layerList.SelectedIndex = index;
        };
    }

    private void RebuildCaptionRows(int slot)
    {
        syncingLayers = true;
        try
        {
            while (layerList.Items.Count > VideoTools.FirstCaptionLayer)
                layerList.Items.RemoveAt(layerList.Items.Count - 1);
            for (int i = 0; i < captions.Count; i++)
                layerList.Items.Add($"Текст {i + 1}", captions[i].Visible);
            layerList.SelectedIndex = slot < 0 ? -1 : VideoTools.FirstCaptionLayer + slot;
        }
        finally { syncingLayers = false; }
        if (captionFont.Items.Count > 0)
            LoadCaptionEditor(slot);
        UpdateLayerProperties();
    }

    private Rectangle DefaultBackground() => VideoTools.DefaultBackground(
        source is null ? new Size(1920, 1080) : SizeOf(source));

    private void AddLayerMenu()
    {
        var menu = new ContextMenuStrip();
        var properties = menu.Items.Add("Свойства слоя…", null, (_, _) => Guard(EditLayerProperties));
        var select = menu.Items.Add("Выделить на предпросмотре", null,
            (_, _) => preview.SelectZone(layerList.SelectedIndex));
        var toggle = menu.Items.Add("Скрыть", null, (_, _) =>
        {
            int index = layerList.SelectedIndex;
            layerList.SetItemChecked(index, !layerList.GetItemChecked(index));
        });
        var reset = menu.Items.Add("Вернуть исходное положение и размер", null,
            (_, _) => Guard(() => ResetLayer(layerList.SelectedIndex)));
        var delete = menu.Items.Add("Удалить текст", null,
            (_, _) => DeleteCaption(layerList.SelectedIndex - VideoTools.FirstCaptionLayer));
        var removeLogo = menu.Items.Add("Убрать логотип", null, (_, _) => RemoveLogo());
        menu.Opening += (_, e) =>
        {
            int index = layerList.SelectedIndex;
            e.Cancel = index < 0;
            if (e.Cancel)
                return;
            bool visible = layerList.GetItemChecked(index);
            toggle.Text = visible ? "Скрыть" : "Показать";
            select.Enabled = visible && preview.Image is not null;
            reset.Enabled = source is not null && !busy;
            properties.Visible = !LayerPlacement(index).IsEmpty || index == VideoTools.LogoLayer || index >= VideoTools.FirstCaptionLayer;
            properties.Enabled = !busy && (index >= VideoTools.LogoLayer || source is not null);
            delete.Visible = index >= VideoTools.FirstCaptionLayer;
            removeLogo.Visible = index == VideoTools.LogoLayer && logoImage is not null;
        };
        layerList.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
                layerList.SelectedIndex = layerList.IndexFromPoint(e.Location);
        };
        layerList.ContextMenuStrip = menu;
        Disposed += (_, _) => menu.Dispose();
    }

    private Control? layerPropertiesGroup;
    private Control? captionProperties;
    private Control? logoProperties;

    private void AddLayerPropertyPanels(TableLayoutPanel settings)
    {
        captionProperties = CreateCaptionProperties();
        cropProperties = CreateCropProperties();
        logoProperties = Button("Выбрать логотип…", ChooseLogo);
        settings.Controls.Add(captionProperties);
        settings.Controls.Add(cropProperties);
        settings.Controls.Add(logoProperties);
        placementProperties = CreatePlacementProperties();
        settings.Controls.Add(placementProperties);
        frameProperties = CreateFrameProperties();
        settings.Controls.Add(frameProperties);
        UpdateLayerProperties();
    }

    private void UpdateLayerProperties()
    {
        if (captionProperties is null || cropProperties is null || logoProperties is null)
            return;
        int index = layerList.SelectedIndex;
        captionProperties.Visible = index >= VideoTools.FirstCaptionLayer;
        cropProperties.Visible = source is not null && index >= 0 && index <= VideoTools.BackgroundLayer;
        logoProperties.Visible = index == VideoTools.LogoLayer;
        if (layerPropertiesGroup is not null)
            layerPropertiesGroup.Visible = index >= VideoTools.FirstCaptionLayer || index == VideoTools.LogoLayer
                || (source is not null && index >= 0);
        RefreshCropProperties();
        RefreshFrameProperties();
        RefreshLayerPlacement();
    }

    private void EditLayerProperties()
    {
        int index = layerList.SelectedIndex;
        if (index >= VideoTools.FirstCaptionLayer)
            caption.Focus();
        else if (index == VideoTools.LogoLayer)
            logoProperties?.Focus();
        else if (!LayerPlacement(index).IsEmpty)
            placementFields[0].Focus();
    }

    private void ResetLayer(int index)
    {
        if (source is not { } input || busy || index < 0)
            return;
        var current = CurrentGeometry(input);
        Geometry next;
        if (index == VideoTools.BackgroundLayer)
            next = current with { Background = DefaultBackground(), BackgroundRegion = null };
        else if (index == VideoTools.LogoLayer)
            next = current with { LogoPosition = DefaultLogoPosition() };
        else if (index == VideoTools.SubtitlesLayer)
            next = current with { SubtitlePosition = SpeechTrack.DefaultPosition.Location };
        else if (index >= VideoTools.FirstCaptionLayer)
        {
            var styles = current.CaptionStyles.ToArray();
            int slot = index - VideoTools.FirstCaptionLayer;
            styles[slot] = styles[slot] with { Position = null };
            next = current with { CaptionStyles = styles };
        }
        else
        {
            var nextLayout = current.Layout.ToArray();
            var nextCrops = current.Crops.ToArray();
            nextLayout[index] = VideoTools.DefaultLayout()[index];
            nextCrops[index] = DefaultCrops(SizeOf(input))[index];
            next = current with { Layout = nextLayout, Crops = nextCrops };
        }
        undo.Push(current);
        redo.Clear();
        ApplyGeometry(next);
    }

    private void SetHiddenLayers(int mask)
    {
        hiddenLayers = mask;
        syncingLayers = true;
        try
        {
            for (int i = 0; i < VideoTools.FirstCaptionLayer; i++)
                layerList.SetItemChecked(i, (mask & (1 << i)) == 0);
        }
        finally { syncingLayers = false; }
    }

    private void SetPreviewLayers()
    {
        preview.Frames = layerFrames;
        preview.BackgroundRegion = backgroundRegion;
        preview.UpdateCaptions(captions);
        var visible = layout.Select((box, i) => (hiddenLayers & (1 << i)) == 0 ? box : Rectangle.Empty);
        preview.SetZones([.. visible, (hiddenLayers & (1 << VideoTools.BackgroundLayer)) == 0 ? background : Rectangle.Empty,
            logoImage is not null && (hiddenLayers & (1 << VideoTools.LogoLayer)) == 0 ? logoPosition : Rectangle.Empty,
            source is { } input && CurrentSpeech(input) is { Phrases.Length: > 0 }
                ? new Rectangle(subtitlePosition, SpeechTrack.DefaultPosition.Size) : Rectangle.Empty,
            .. captions.Select(text => text.Bounds())]);
    }
}
