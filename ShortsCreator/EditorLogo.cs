namespace ShortsEditor;

internal sealed record SavedLogo(string Path, SceneBox Position);

internal sealed partial class EditorForm
{
    private string? logoPath;
    private Bitmap? logoImage;
    private Rectangle logoPosition;

    private static Bitmap ReadLogo(string path)
    {
        using var image = Image.FromFile(path);
        return new Bitmap(image);
    }

    private Rectangle DefaultLogoPosition()
    {
        if (logoImage is null)
            return Rectangle.Empty;
        double scale = 200d / Math.Max(logoImage.Width, logoImage.Height);
        int width = Math.Max(2, (int)Math.Round(logoImage.Width * scale));
        int height = Math.Max(2, (int)Math.Round(logoImage.Height * scale));
        return new Rectangle(VideoTools.OutputSize.Width - width - 32, 32, width, height);
    }

    private void ChooseLogo()
    {
        if (busy)
            return;
        using var dialog = new OpenFileDialog { Filter = "Картинки|*.png;*.jpg;*.jpeg" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        var image = ReadLogo(dialog.FileName);
        SetLogo(dialog.FileName, image, null);
        SetHiddenLayers(hiddenLayers & ~(1 << VideoTools.LogoLayer));
        ClearEditHistory();
        SchedulePreviewRefresh();
        preview.SelectZone(VideoTools.LogoLayer);
    }

    private void LoadLogo(SavedLogo? saved)
    {
        if (saved is not null && File.Exists(saved.Path))
        {
            SetLogo(saved.Path, ReadLogo(saved.Path), saved.Position.ToRectangle());
            return;
        }
        SetLogo(null, null, null);
    }

    private void SetLogo(string? path, Bitmap? image, Rectangle? position)
    {
        logoImage?.Dispose();
        logoImage = image;
        logoPath = path;
        logoPosition = position ?? DefaultLogoPosition();
        preview.Logo = logoImage;
        RefreshFrameProperties();
        RefreshLayerPlacement();
    }

    private void RemoveLogo()
    {
        if (busy)
            return;
        SetLogo(null, null, null);
        ClearEditHistory();
        SchedulePreviewRefresh();
    }
}