using System.Diagnostics;
using System.Text.Json;

namespace ShortsEditor;

internal sealed partial class EditorForm
{
    private sealed record ExportEntry(string Path, DateTimeOffset SavedAt)
    {
        public override string ToString() => $"{SavedAt.ToLocalTime():dd.MM HH:mm}  {System.IO.Path.GetFileName(Path)}";
    }

    private static string ExportHistoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShortsStudio", "exports.json");
    private readonly ListBox exported = new() { Dock = DockStyle.Top, Height = 84,
        IntegralHeight = false, HorizontalScrollbar = true, AccessibleName = "История экспорта" };

    private void AddExportHistory(TableLayoutPanel settings)
    {
        settings.Controls.Add(new Label { Text = "Экспортированное", AutoSize = true });
        settings.Controls.Add(exported);
        var open = new Button { Text = "Открыть", AutoSize = true, Enabled = false };
        settings.Controls.Add(open);
        open.Click += (_, _) => Guard(OpenExport);
        exported.DoubleClick += (_, _) => Guard(OpenExport);
        exported.SelectedIndexChanged += (_, _) => open.Enabled = exported.SelectedItem is ExportEntry;
        if (!File.Exists(ExportHistoryPath))
            return;
        try
        {
            var entries = JsonSerializer.Deserialize<ExportEntry[]>(File.ReadAllText(ExportHistoryPath)) ?? [];
            exported.Items.AddRange(entries.Where(item => item is not null && Path.IsPathFullyQualified(item.Path)).Take(50).ToArray());
            if (exported.Items.Count > 0)
                exported.SelectedIndex = 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            status.Text = "История экспорта недоступна";
        }
    }

    private void RecordExport(string path)
    {
        for (int i = exported.Items.Count - 1; i >= 0; i--)
            if (exported.Items[i] is ExportEntry item && string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase))
                exported.Items.RemoveAt(i);

        exported.Items.Insert(0, new ExportEntry(path, DateTimeOffset.Now));
        if (exported.Items.Count > 50)
            exported.Items.RemoveAt(50);
        exported.SelectedIndex = 0;
        string temporary = ExportHistoryPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ExportHistoryPath)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(exported.Items.Cast<ExportEntry>().ToArray()));
            File.Move(temporary, ExportHistoryPath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Text = $"MP4 сохранён · историю записать не удалось · {path}";
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private void OpenExport()
    {
        if (exported.SelectedItem is not ExportEntry entry)
            return;
        if (!File.Exists(entry.Path))
            throw new FileNotFoundException($"Файл перемещён или удалён: {entry.Path}");
        Process.Start(new ProcessStartInfo(entry.Path) { UseShellExecute = true })?.Dispose();
    }
}