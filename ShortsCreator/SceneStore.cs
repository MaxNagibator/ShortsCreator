using System.Text.Json;

namespace ShortsEditor;

internal sealed record SceneBox(int X, int Y, int Width, int Height)
{
    public static SceneBox FromRectangle(Rectangle box) => new(box.X, box.Y, box.Width, box.Height);
    public Rectangle ToRectangle() => new(X, Y, Width, Height);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsOutputLayer => Width >= 2 && Height >= 2
        && Width <= VideoTools.MaximumLayerSize.Width && Height <= VideoTools.MaximumLayerSize.Height
        && X > -Width && Y > -Height && X < VideoTools.OutputSize.Width && Y < VideoTools.OutputSize.Height;
    public bool Fits(Size frame) => X >= 0 && Y >= 0 && Width >= 2 && Height >= 2
        && X <= frame.Width - Width && Y <= frame.Height - Height;
}

internal sealed record SavedCaption(string Text, string FontName, int PixelSize, string Theme, int Alignment,
    int? X, int? Y, bool Visible, LayerFrame? Frame = null);

internal sealed record SavedScene(string Name, int SourceWidth, int SourceHeight,
    SceneBox[] Crops, SceneBox[] Layout, int HiddenLayers = 0, int? CaptionX = null, int? CaptionY = null, SceneBox? Background = null, SceneBox? BackgroundRegion = null, SavedCaption[]? Captions = null, SavedLogo? Logo = null, int? SubtitleX = null, int? SubtitleY = null, LayerFrame[]? Frames = null)
{
    public Rectangle[] CropsFor(Size size) => Crops.Select(c => Scale(c.ToRectangle(),
        new Size(SourceWidth, SourceHeight), size)).ToArray();

    public static Rectangle Scale(Rectangle rect, Size from, Size to)
    {
        int x = Math.Clamp((int)Math.Round(rect.Left * (double)to.Width / from.Width), 0, to.Width - 2);
        int y = Math.Clamp((int)Math.Round(rect.Top * (double)to.Height / from.Height), 0, to.Height - 2);
        int right = Math.Clamp((int)Math.Round(rect.Right * (double)to.Width / from.Width), x + 2, to.Width);
        int bottom = Math.Clamp((int)Math.Round(rect.Bottom * (double)to.Height / from.Height), y + 2, to.Height);
        return Rectangle.FromLTRB(x, y, right, bottom);
    }
}

internal sealed class SceneStore(string path)
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShortsStudio", "scenes.json");

    public string PreferencesPath => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "preferences.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public SavedScene[] Read()
    {
        if (!File.Exists(path))
            return [];
        var scenes = JsonSerializer.Deserialize<SavedScene[]>(File.ReadAllText(path), Options);
        if (scenes is null || scenes.Any(scene => !Valid(scene))
            || scenes.Select(scene => scene.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != scenes.Length)
            throw new InvalidDataException($"Не удалось прочитать список сцен: {path}");
        return scenes.OrderBy(scene => scene.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static bool Valid(SavedScene? scene) => scene is not null
        && !string.IsNullOrWhiteSpace(scene.Name) && scene.SourceWidth >= 2 && scene.SourceHeight >= 2
        && scene.Crops?.Length == VideoTools.Preset.Length && scene.Layout?.Length == VideoTools.Preset.Length
        && scene.Crops.All(box => box is not null && box.Fits(new Size(scene.SourceWidth, scene.SourceHeight)))
        && scene.Layout.All(box => box is not null && box.IsOutputLayer)
        && (scene.Background is null || scene.Background.IsOutputLayer)
        && (scene.BackgroundRegion is null || scene.BackgroundRegion.Fits(new Size(scene.SourceWidth, scene.SourceHeight)))
        && (scene.Logo is null || (Path.IsPathFullyQualified(scene.Logo.Path) && scene.Logo.Position is { IsOutputLayer: true }));

    public SavedScene[] Save(SavedScene scene)
    {
        if (!Valid(scene))
            throw new InvalidDataException("Проверьте название, размеры и обрезку зон");
        var scenes = Read().Where(current => !string.Equals(current.Name, scene.Name, StringComparison.OrdinalIgnoreCase))
            .Append(scene).OrderBy(current => current.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(scenes, Options));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
        return scenes;
    }
}
