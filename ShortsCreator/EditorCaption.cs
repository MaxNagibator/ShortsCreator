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
        captionTheme.SelectedIndex = captionFont.SelectedIndex = 0;
        captionAlign.SelectedIndex = 1;
        settings.Controls.Add(new Label { Text = "Текст", AutoSize = true });
        settings.Controls.Add(caption);
        settings.Controls.Add(CaptionRow("Цвет и фон", captionTheme));
        var fontRow = CaptionRow("Шрифт", captionFont);
        settings.Controls.Add(fontRow);
        var alignmentRow = CaptionRow("Размер", captionSize);
        alignmentRow.Controls.Add(captionAlign);
        settings.Controls.Add(alignmentRow);
        caption.TextChanged += (_, _) => SchedulePreviewRefresh();
        captionTheme.SelectedIndexChanged += (_, _) => SchedulePreviewRefresh();
        captionFont.SelectedIndexChanged += (_, _) => SchedulePreviewRefresh();
        captionAlign.SelectedIndexChanged += (_, _) => SchedulePreviewRefresh();
        captionSize.ValueChanged += (_, _) => SchedulePreviewRefresh();
    }

    private static FlowLayoutPanel CaptionRow(string label, Control setting)
    {
        var row = Row();
        row.Controls.Add(new Label { Text = label, Width = 73, TextAlign = ContentAlignment.MiddleLeft });
        row.Controls.Add(setting);
        return row;
    }

    private ClipCaption ReadCaption() => new(caption.Text.Trim(), (string)captionFont.SelectedItem!,
        (int)captionSize.Value, (CaptionTheme)captionTheme.SelectedItem!, (StringAlignment)captionAlign.SelectedIndex,
        captionPosition, (hiddenLayers & (1 << VideoTools.Preset.Length)) == 0);
}
