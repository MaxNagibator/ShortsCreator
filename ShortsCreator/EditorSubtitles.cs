namespace ShortsEditor;

internal sealed partial class EditorForm
{
    private SpeechTrack? speechTrack;
    private SpeechTrack? cachedOriginal;
    private SpeechTrack? censoredTrack;
    private readonly CheckBox censorSubtitles = new() { Text = "Цензура", AutoSize = true, Margin = new Padding(3, 7, 3, 0) };
    private Point subtitlePosition = SpeechTrack.DefaultPosition.Location;
    private double? previewFrameTime;

    private SpeechTrack? CurrentSpeech(SourceVideo input)
    {
        if ((hiddenLayers & (1 << VideoTools.SubtitlesLayer)) != 0 || speechTrack is not { } track
            || !string.Equals(track.Path, input.Path, StringComparison.OrdinalIgnoreCase))
            return null;
        if (!censorSubtitles.Checked)
            return track;
        if (!ReferenceEquals(cachedOriginal, track))
        {
            censoredTrack = track.WithCensorship();
            cachedOriginal = track;
        }
        return censoredTrack;
    }

    private void AddSubtitleSettings(TableLayoutPanel settings)
    {
        var controls = Row();
        controls.Controls.Add(Button("Распознать речь", RecognizeSpeechAsync));
        controls.Controls.Add(censorSubtitles);
        settings.Controls.Add(controls);
        var options = Row();
        options.Controls.Add(Button("Правка слов…", EditSubtitleWords));
        settings.Controls.Add(options);
        censorSubtitles.CheckedChanged += (_, _) => RefreshSpeechPreview();
    }

    private Task RecognizeSpeechAsync()
    {
        var (input, start, end) = ReadBounds();
        return WorkAsync("Распознаю речь в выделенном фрагменте…", async token =>
        {
            speechTrack = await SpeechRecognizer.RecognizeAsync(input, start, end, token);
            SetHiddenLayers(hiddenLayers & ~(1 << VideoTools.SubtitlesLayer));
            SchedulePreviewRefresh();
            RefreshSpeechPreview();
            status.Text = speechTrack.Phrases.Length == 0 ? "Речь в фрагменте не найдена" :
                $"Субтитры · фраз: {speechTrack.Phrases.Length}";
        });
    }

    private void EditSubtitleWords()
    {
        if (source is null || speechTrack is not { } track || !string.Equals(track.Path, source.Path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Сначала распознайте речь в выделенном фрагменте.");
        using var dialog = new Form { Text = "Слова субтитров", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(420, 470), MinimizeBox = false, ShowInTaskbar = false };
        var grid = new DataGridView { Dock = DockStyle.Fill, AllowUserToAddRows = false,
            AllowUserToDeleteRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
        grid.Columns.Add("time", "Время в записи");
        grid.Columns[0].ReadOnly = true;
        grid.Columns[0].SortMode = DataGridViewColumnSortMode.NotSortable;
        grid.Columns.Add("word", "Слово");
        grid.Columns[1].SortMode = DataGridViewColumnSortMode.NotSortable;
        foreach (var word in track.Phrases.SelectMany(phrase => phrase.Words))
            grid.Rows.Add(VideoTools.Stamp(word.Start), word.Text);
        var save = new Button { Text = "Сохранить", Dock = DockStyle.Bottom, DialogResult = DialogResult.OK };
        dialog.Controls.Add(grid);
        dialog.Controls.Add(save);
        dialog.AcceptButton = save;
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;
        grid.EndEdit();
        int index = 0;
        var phrases = track.Phrases.Select(phrase => new SpeechPhrase(phrase.Words.Select(word =>
        {
            string? value = grid.Rows[index++].Cells[1].Value?.ToString()?.Trim();
            return string.IsNullOrEmpty(value) ? word : word with { Text = value[..Math.Min(value.Length, 60)] };
        }).ToArray(), phrase.End, phrase.LeadIn)).ToArray();
        speechTrack = track with { Phrases = phrases };
        RefreshSpeechPreview();
    }

    private void RefreshSpeechPreview()
    {
        if (source is { } input && previewFrameTime is double time && CurrentSpeech(input)?.At(time) is { } phrase)
            preview.UpdateSpeech(phrase, phrase.ActiveWord(time));
        else
            preview.UpdateSpeech(null, -1);
    }
}