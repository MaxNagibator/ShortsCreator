namespace ShortsEditor;

internal sealed partial class EditorForm
{
    private Control? placementProperties;
    private readonly TextBox[] placementFields =
        Enumerable.Range(0, 4).Select(_ => new TextBox { Width = 48 }).ToArray();

    private Control CreatePlacementProperties()
    {
        var panel = Column();
        panel.AutoSize = true;
        panel.Dock = DockStyle.Top;
        panel.Controls.Add(new Label { Text = "Положение · x, y, ширина, высота", AutoSize = true });
        var row = Row();
        string[] names = ["X", "Y", "Ширина", "Высота"];
        for (int i = 0; i < placementFields.Length; i++)
        {
            placementFields[i].AccessibleName = names[i];
            placementFields[i].KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter)
                    return;
                e.SuppressKeyPress = true;
                Guard(ApplyLayerPlacement);
            };
            row.Controls.Add(placementFields[i]);
        }
        panel.Controls.Add(row);
        panel.Controls.Add(Button("Применить положение", ApplyLayerPlacement));
        return panel;
    }

    private Rectangle LayerPlacement(int index)
    {
        if (index >= VideoTools.FirstCaptionLayer && index - VideoTools.FirstCaptionLayer < captions.Count)
            return (captions[index - VideoTools.FirstCaptionLayer] with { Visible = true }).Bounds();
        return index switch
        {
            VideoTools.BackgroundLayer => background,
            VideoTools.LogoLayer when logoImage is not null => logoPosition,
            VideoTools.SubtitlesLayer => new Rectangle(subtitlePosition, SpeechTrack.DefaultPosition.Size),
            >= 0 and < VideoTools.BackgroundLayer => layout[index],
            _ => Rectangle.Empty
        };
    }

    private void RefreshLayerPlacement()
    {
        if (placementProperties is null)
            return;
        int index = layerList.SelectedIndex;
        var box = LayerPlacement(index);
        placementProperties.Visible = source is not null && !box.IsEmpty;
        if (box.IsEmpty)
            return;
        int[] values = [box.X, box.Y, box.Width, box.Height];
        for (int i = 0; i < placementFields.Length; i++)
        {
            placementFields[i].Text = values[i].ToString();
            placementFields[i].ReadOnly = index >= VideoTools.SubtitlesLayer && i >= 2;
        }
    }

    private void ApplyLayerPlacement()
    {
        if (source is null || busy)
            return;
        int index = layerList.SelectedIndex;
        var previous = LayerPlacement(index);
        if (previous.IsEmpty)
            return;
        int[] values = new int[4];
        for (int i = 0; i < values.Length; i++)
            if (!int.TryParse(placementFields[i].Text, out values[i]))
                throw new FormatException("Введите целые значения в пикселях кадра 9:16");
        var size = new Size(values[2], values[3]);
        if (size.Width < 2 || size.Height < 2 || size.Width > VideoTools.MaximumLayerSize.Width
            || size.Height > VideoTools.MaximumLayerSize.Height)
            throw new FormatException("Проверьте ширину и высоту слоя");
        var at = new Point(values[0], values[1]);
        if (VideoTools.ClampLayerPosition(at, size, keepInside: index >= VideoTools.SubtitlesLayer) != at)
            throw new FormatException("Слой должен оставаться видимым в кадре 9:16");
        EditZone(index, new Rectangle(at, size), null);
    }
}