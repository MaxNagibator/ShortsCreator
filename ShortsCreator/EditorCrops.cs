namespace ShortsEditor;

internal sealed partial class EditorForm
{
    private readonly TextBox cropField = new() { Width = 165, AccessibleName = "Координаты обрезки" };
    private Control? cropProperties;

    private Control CreateCropProperties()
    {
        var body = Column();
        body.AutoSize = true;
        body.Dock = DockStyle.Top;
        body.Controls.Add(new Label { Text = "Обрезка · x, y, ширина, высота", AutoSize = true });
        var row = Row();
        row.Controls.Add(cropField);
        row.Controls.Add(Button("Применить", ApplyCropProperties));
        body.Controls.Add(row);
        return body;
    }

    private void RefreshCropProperties()
    {
        int index = layerList.SelectedIndex;
        if (source is not { } input || index < 0 || index > VideoTools.BackgroundLayer)
            return;
        cropField.Text = index == VideoTools.BackgroundLayer
            ? VideoTools.FormatRegion(backgroundRegion ?? new Rectangle(Point.Empty, SizeOf(input)))
            : regions[index].Text;
    }

    private void ApplyCropProperties()
    {
        if (source is not { } input || busy)
            return;
        int index = layerList.SelectedIndex;
        if (index < 0 || index > VideoTools.BackgroundLayer)
            return;
        bool isBackground = index == VideoTools.BackgroundLayer;
        var current = CurrentGeometry(input);
        var original = isBackground ? current.BackgroundRegion ?? new Rectangle(Point.Empty, SizeOf(input))
            : current.Crops[index];
        var next = VideoTools.ParseRegion(cropField.Text, input, isBackground ? "Фон" : VideoTools.Preset[index].Name);
        if (next == original)
            return;
        undo.Push(current);
        redo.Clear();
        if (isBackground)
            ApplyGeometry(current with { BackgroundRegion = next });
        else
        {
            var crops = current.Crops.ToArray();
            crops[index] = next;
            ApplyGeometry(current with { Crops = crops });
        }
    }
}