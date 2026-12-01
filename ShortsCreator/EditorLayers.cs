namespace ShortsEditor;

internal sealed partial class EditorForm
{
    private readonly CheckedListBox layerList = new() { Dock = DockStyle.Top, CheckOnClick = true,
        Height = 90, IntegralHeight = false, AccessibleName = "Видимые слои" };
    private int hiddenLayers;
    private Point? captionPosition;
    private bool syncingLayers;

    private void AddLayerSettings(TableLayoutPanel settings)
    {
        settings.Controls.Add(new Label { Text = "Видимые слои", AutoSize = true });
        foreach (var item in VideoTools.Preset)
            layerList.Items.Add(item.Name, true);
        layerList.Items.Add("Текст", true);
        settings.Controls.Add(layerList);
        layerList.ItemCheck += (_, e) =>
        {
            if (syncingLayers)
                return;
            int bit = 1 << e.Index;
            hiddenLayers = e.NewValue == CheckState.Checked ? hiddenLayers & ~bit : hiddenLayers | bit;
            SetPreviewLayers(ReadCaption());
            SchedulePreviewRefresh();
        };
    }

    private void SetHiddenLayers(int mask)
    {
        hiddenLayers = mask;
        syncingLayers = true;
        try
        {
            for (int i = 0; i < layerList.Items.Count; i++)
                layerList.SetItemChecked(i, (mask & (1 << i)) == 0);
        }
        finally { syncingLayers = false; }
    }

    private void SetPreviewLayers(ClipCaption text)
    {
        var visible = layout.Select((box, i) => (hiddenLayers & (1 << i)) == 0 ? box : Rectangle.Empty);
        preview.SetZones([.. visible, text.Bounds()]);
    }
}
