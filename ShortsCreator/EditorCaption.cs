namespace ShortsEditor;

internal sealed partial class EditorForm
{
    private static readonly CaptionTheme[] CaptionThemes =
    [
        new("Белый на тёмном", Color.White, Color.FromArgb(32, 36, 44)),
        new("Чёрный на белом", Color.Black, Color.White),
        new("Белый без фона", Color.White, Color.Transparent),
        new("Чёрный без фона", Color.Black, Color.Transparent),
        new("Чёрный с белой обводкой", Color.Black, Color.Transparent, Color.White)
    ];

    private readonly List<ClipCaption> captions = [NewCaption()];
    private int activeCaption;
    private bool syncingCaption;

    private static ClipCaption NewCaption() => new("", "Arial", 42, CaptionThemes[0], StringAlignment.Center);

    private readonly TextBox caption = new() { Dock = DockStyle.Top, Multiline = true, AcceptsReturn = true, Height = 48,
        ScrollBars = ScrollBars.Vertical, MaxLength = 500, AccessibleName = "Текст подписи" };
    private readonly ComboBox captionTheme = CaptionPicker("Цвет и фон", 205);
    private readonly ComboBox captionFont = CaptionPicker("Шрифт", 145);
    private readonly ComboBox captionAlign = CaptionPicker("Выравнивание", 108);
    private readonly NumericUpDown captionSize = new() { Minimum = 16, Maximum = 120,
        Value = 42, Width = 60, AccessibleName = "Размер подписи в пикселях" };

    private static ComboBox CaptionPicker(string label, int width) => new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = width, AccessibleName = label
    };

    private void AddCaptionSettings(TableLayoutPanel settings)
    {
        captionTheme.Items.AddRange(CaptionThemes);
        captionFont.Items.AddRange(["Arial", "Segoe UI", "Georgia", "Verdana", "Consolas", "Tahoma", "Impact"]);
        captionAlign.Items.AddRange(["Слева", "По центру", "Справа"]);
        LoadCaptionEditor(0);
        settings.Controls.Add(Button("+ Добавить текст", AddCaption));
        AddLayerPropertyPanels(settings);
        caption.TextChanged += (_, _) => SaveCaptionEditor();
        captionTheme.SelectedIndexChanged += (_, _) => SaveCaptionEditor();
        captionFont.SelectedIndexChanged += (_, _) => SaveCaptionEditor();
        captionAlign.SelectedIndexChanged += (_, _) => SaveCaptionEditor();
        captionSize.ValueChanged += (_, _) => SaveCaptionEditor();
    }

    private Control CreateCaptionProperties()
    {
        var body = Column();
        body.AutoSize = true;
        body.Dock = DockStyle.Top;
        body.Controls.Add(new Label { Text = "Текст выбранного слоя", AutoSize = true });
        body.Controls.Add(caption);
        body.Controls.Add(CaptionRow("Цвет и фон", captionTheme));
        body.Controls.Add(CaptionRow("Шрифт", captionFont));
        var alignmentRow = CaptionRow("Размер", captionSize);
        alignmentRow.Controls.Add(captionAlign);
        body.Controls.Add(alignmentRow);
        return body;
    }

    private static FlowLayoutPanel CaptionRow(string label, Control setting)
    {
        var row = Row();
        row.Controls.Add(new Label { Text = label, Width = 73, TextAlign = ContentAlignment.MiddleLeft });
        row.Controls.Add(setting);
        return row;
    }

    private void AddCaption()
    {
        if (busy)
            return;
        var item = NewCaption() with
        {
            Position = captions.Count == 0 ? null : new Point(40, 350 + 76 * (captions.Count % 12))
        };
        captions.Add(item);
        ClearEditHistory();
        int slot = captions.Count - 1;
        RebuildCaptionRows(slot);
        SchedulePreviewRefresh();
        caption.Focus();
    }

    private void DeleteCaption(int slot)
    {
        if (busy || slot < 0 || slot >= captions.Count)
            return;
        captions.RemoveAt(slot);
        preview.ClearSelection();
        ClearEditHistory();
        RebuildCaptionRows(Math.Min(slot, captions.Count - 1));
        SchedulePreviewRefresh();
    }

    private void LoadCaptionEditor(int slot)
    {
        activeCaption = slot;
        syncingCaption = true;
        try
        {
            bool exists = slot >= 0 && slot < captions.Count;
            var item = exists ? captions[slot] : NewCaption();
            caption.Enabled = captionFont.Enabled = captionSize.Enabled = captionTheme.Enabled = captionAlign.Enabled = exists;
            caption.Text = item.Text;
            captionFont.SelectedItem = item.FontName;
            if (captionFont.SelectedIndex < 0)
                captionFont.SelectedIndex = 0;
            captionSize.Value = item.PixelSize;
            captionTheme.SelectedItem = item.Theme;
            captionAlign.SelectedIndex = (int)item.Alignment;
        }
        finally { syncingCaption = false; }
    }

    private void SaveCaptionEditor()
    {
        if (syncingCaption || activeCaption < 0 || activeCaption >= captions.Count)
            return;
        captions[activeCaption] = captions[activeCaption] with
        {
            Text = caption.Text,
            FontName = (string)captionFont.SelectedItem!,
            PixelSize = (int)captionSize.Value,
            Theme = (CaptionTheme)captionTheme.SelectedItem!,
            Alignment = (StringAlignment)captionAlign.SelectedIndex
        };
        SchedulePreviewRefresh();
    }

    private static SavedCaption StoreCaption(ClipCaption item) => new(item.Text, item.FontName,
        item.PixelSize, item.Theme.Name, (int)item.Alignment, item.Position?.X, item.Position?.Y, item.Visible, item.Frame);

    private static ClipCaption RestoreCaption(SavedCaption item) => new(item.Text ?? "", item.FontName ?? "Arial",
        Math.Clamp(item.PixelSize, 16, 120), CaptionThemes.FirstOrDefault(theme => theme.Name == item.Theme) ?? CaptionThemes[0],
        (StringAlignment)Math.Clamp(item.Alignment, 0, 2),
        item.X is int x && item.Y is int y ? new Point(x, y) : null, item.Visible, item.Frame?.Clamp());

    private void LoadSceneCaptions(SavedScene? scene)
    {
        if (scene?.Captions is { } saved)
        {
            captions.Clear();
            captions.AddRange(saved.Where(item => item is not null).Select(RestoreCaption));
        }
        else if (scene is not null)
        {
            var previous = captions.Count == 0 ? NewCaption() : captions[0];
            captions.Clear();
            captions.Add(previous with
            {
                Position = scene is { CaptionX: int x, CaptionY: int y } ? new Point(x, y) : null,
                Visible = (scene.HiddenLayers & (1 << 4)) == 0
            });
        }
        else
        {
            captions.Clear();
            captions.Add(NewCaption());
        }
        preview.ClearSelection();
        RebuildCaptionRows(captions.Count == 0 ? -1 : 0);
    }
}
