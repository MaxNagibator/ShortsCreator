namespace ShortsEditor;

internal sealed partial class EditorForm
{
    private LayerFrame[] layerFrames = LayerFrame.Defaults();
    private Control? frameProperties;
    private readonly CheckBox frameEnabled = new() { Text = "Рамка", AutoSize = true };
    private readonly NumericUpDown frameWidth = new() { Minimum = 0, Maximum = 40, Width = 55,
        AccessibleName = "Толщина рамки в пикселях" };
    private readonly NumericUpDown frameRadius = new() { Minimum = 0, Maximum = 160, Width = 58,
        AccessibleName = "Радиус скругления в пикселях" };
    private Button? frameColor;
    private Color selectedFrameColor;
    private bool syncingFrame;

    private Control CreateFrameProperties()
    {
        var body = Column();
        body.AutoSize = true;
        body.Dock = DockStyle.Top;
        body.Controls.Add(frameEnabled);
        var row = Row();
        row.Controls.AddRange([Center(new Label { Text = "Толщина", AutoSize = true }), frameWidth,
            Center(new Label { Text = "Радиус", AutoSize = true }), frameRadius]);
        body.Controls.Add(row);
        frameColor = Button("Цвет рамки…", ChooseFrameColor);
        frameColor.UseVisualStyleBackColor = false;
        body.Controls.Add(frameColor);
        frameEnabled.CheckedChanged += (_, _) => SaveFrameProperties();
        frameWidth.ValueChanged += (_, _) => SaveFrameProperties();
        frameRadius.ValueChanged += (_, _) => SaveFrameProperties();
        return body;
    }

    private void RefreshFrameProperties()
    {
        if (frameProperties is null)
            return;
        int index = layerList.SelectedIndex;
        var frame = FrameFor(index);
        frameProperties.Visible = frame is not null;
        if (frame is null)
            return;
        syncingFrame = true;
        try
        {
            frameEnabled.Checked = frame.Enabled;
            frameWidth.Value = frame.Width;
            frameRadius.Value = frame.Radius;
            selectedFrameColor = Color.FromArgb(frame.Argb);
            frameColor!.BackColor = selectedFrameColor;
            frameColor.ForeColor = selectedFrameColor.GetBrightness() < .5f ? Color.White : Color.Black;
            frameWidth.Enabled = frameRadius.Enabled = frameColor.Enabled = frame.Enabled;
        }
        finally { syncingFrame = false; }
    }

    private LayerFrame? FrameFor(int index)
    {
        int captionIndex = index - VideoTools.FirstCaptionLayer;
        if (captionIndex >= 0 && captionIndex < captions.Count)
            return captions[captionIndex].Frame ?? LayerFrame.CaptionDefault;
        if (source is not null && index >= 0 && index < layerFrames.Length
            && (index != VideoTools.LogoLayer || logoImage is not null))
            return layerFrames[index];
        return null;
    }

    private void ChooseFrameColor()
    {
        using var dialog = new ColorDialog { Color = selectedFrameColor, FullOpen = true };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        selectedFrameColor = dialog.Color;
        SaveFrameProperties();
    }

    private void SaveFrameProperties()
    {
        int index = layerList.SelectedIndex;
        if (syncingFrame || busy || FrameFor(index) is not { } original)
            return;
        var frame = new LayerFrame(frameEnabled.Checked, (int)frameWidth.Value, (int)frameRadius.Value,
            selectedFrameColor.ToArgb());
        if (frame == original)
            return;
        int slot = index - VideoTools.FirstCaptionLayer;
        if (source is not { } input)
        {
            if (slot >= 0)
                captions[slot] = captions[slot] with { Frame = frame };
            RefreshFrameProperties();
            return;
        }

        var previous = CurrentGeometry(input);
        undo.Push(previous);
        redo.Clear();
        if (slot >= 0)
        {
            var styles = previous.CaptionStyles.ToArray();
            styles[slot] = styles[slot] with { Frame = frame };
            ApplyGeometry(previous with { CaptionStyles = styles });
            return;
        }
        var next = layerFrames.ToArray();
        next[index] = frame;
        ApplyGeometry(previous with { Frames = next });
    }
}