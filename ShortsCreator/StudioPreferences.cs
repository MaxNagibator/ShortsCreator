using System.Text.Json;

namespace ShortsEditor;

internal sealed record StudioPreferences(string? LastScene = null, int PreviewFps = 20)
{
    public static StudioPreferences Load(string path)
    {
        if (!File.Exists(path))
            return new();
        try
        {
            var stored = JsonSerializer.Deserialize<StudioPreferences>(File.ReadAllText(path)) ?? new();
            return stored with { PreviewFps = Math.Clamp(stored.PreviewFps, 5, 60) / 5 * 5 };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save(string path)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}

internal sealed partial class EditorForm
{
    private readonly string preferencesPath;
    private StudioPreferences preferences;

    private void SavePreferences(StudioPreferences next)
    {
        if (next == preferences)
            return;
        try
        {
            next.Save(preferencesPath);
            preferences = next;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Text = "Не удалось сохранить настройки Студии";
        }
    }
}