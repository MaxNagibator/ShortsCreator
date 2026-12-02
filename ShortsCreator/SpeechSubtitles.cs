using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShortsEditor;

internal sealed record SpeechWord(string Text, double Start, double End);
internal sealed record SpeechPhrase(SpeechWord[] Words, double End, double? LeadIn = null)
{
    public double Start => LeadIn ?? Words[0].Start;
    public double WordStart(int index) => index == 0 ? Start : Words[index].Start;
    public double WordBoundary(int index) => index + 1 < Words.Length ? Words[index + 1].Start : End;

    public double AccentEnd(int index) => Math.Min(WordBoundary(index),
        index == 0 ? Math.Max(Words[0].End, Start + .16) : Words[index].End);

    public int ActiveWord(double time)
    {
        for (int i = 0; i < Words.Length; i++)
            if (time >= WordStart(i) && time < AccentEnd(i))
                return i;
        return -1;
    }
}

internal sealed record SpeechTrack(string Path, SpeechPhrase[] Phrases)
{
    private static readonly Dictionary<string, string> Censorship = new()
    {
        ["блядь"] = "бл*дь",
        ["хуйня"] = "ху*ня"
    };

    private static string Censor(string text)
    {
        foreach (var (word, replacement) in Censorship)
            text = text.Replace(word, replacement, StringComparison.OrdinalIgnoreCase);
        return text;
    }

    public SpeechTrack WithCensorship() => this with
    {
        Phrases = Phrases.Select(phrase => phrase with
        {
            Words = phrase.Words.Select(word => word with { Text = Censor(word.Text) }).ToArray()
        }).ToArray()
    };

    public static readonly Rectangle DefaultPosition = new(40, 1450, 1000, 120);
    private const int FontSize = 62;

    public SpeechPhrase? At(double time) =>
        Phrases.FirstOrDefault(phrase => time >= phrase.Start && time < phrase.End);

    public bool WriteAss(string path, double start, double end, Point? location = null)
    {
        var ass = new StringBuilder("""
            [Script Info]
            ScriptType: v4.00+
            PlayResX: 1080
            PlayResY: 1920
            WrapStyle: 2
            ScaledBorderAndShadow: yes

            [V4+ Styles]
            Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
            Style: Shorts,Arial,62,&H00FFFFFF,&H0000D7FF,&H00000000,&H00000000,-1,0,0,0,100,100,0,0,1,6,0,5,45,45,0,1

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            """);
        ass.AppendLine();
        var anchor = location ?? DefaultPosition.Location;
        int centerX = anchor.X + DefaultPosition.Width / 2;
        int centerY = anchor.Y + DefaultPosition.Height / 2;
        bool found = false;
        foreach (var phrase in Phrases)
        {
            for (int i = 0; i < phrase.Words.Length; i++)
            {
                double from = Math.Max(start, phrase.WordStart(i));
                double to = Math.Min(end, phrase.WordBoundary(i));
                if (to - from < .01)
                    continue;
                double accentEnd = Math.Min(to, phrase.AccentEnd(i));
                AppendEvent(from, accentEnd, i);
                AppendEvent(Math.Max(from, accentEnd), to, -1);

                void AppendEvent(double eventStart, double eventEnd, int active)
                {
                    if (eventEnd - eventStart < .01)
                        return;
                    string words = string.Join(" ", phrase.Words.Select((word, index) =>
                        index == active ? @"{\1c&H00D7FF&}" + Escape(word.Text) + @"{\1c&HFFFFFF&}" : Escape(word.Text)));
                    ass.AppendLine($"Dialogue: 0,{AssTime(eventStart - start)},{AssTime(eventEnd - start)},Shorts,,0,0,0,,{{\\pos({centerX},{centerY})\\fs{SizeFor(phrase)}}}{words}");
                    found = true;
                }
            }
        }
        if (found)
            File.WriteAllText(path, ass.ToString(), Encoding.UTF8);
        return found;
    }

    private static int SizeFor(SpeechPhrase phrase)
    {
        int length = phrase.Words.Sum(word => word.Text.Length) + phrase.Words.Length - 1;
        return Math.Min(FontSize, 1720 / Math.Max(1, length));
    }

    private static string Escape(string text) => text.Replace("\\", "＼").Replace("{", "｛").Replace("}", "｝")
        .Replace("\r", "").Replace("\n", " ");

    private static string AssTime(double time)
    {
        long ticks = (long)Math.Round(time * 100);
        return FormattableString.Invariant($"{ticks / 360000}:{ticks / 6000 % 60:00}:{ticks / 100 % 60:00}.{ticks % 100:00}");
    }

    public static Bitmap DrawPreview(SpeechPhrase phrase, int active)
    {
        int size = SizeFor(phrase);
        var image = new Bitmap(DefaultPosition.Width, DefaultPosition.Height);
        using var graphics = Graphics.FromImage(image);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var font = new Font("Arial", size, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat(StringFormat.GenericTypographic);
        float[] widths = phrase.Words.Select(word =>
            graphics.MeasureString(word.Text, font, PointF.Empty, format).Width).ToArray();
        float space = size * .29f;
        float x = (image.Width - widths.Sum() - space * (widths.Length - 1)) / 2;
        using var outline = new Pen(Color.Black, 12) { LineJoin = LineJoin.Round };
        for (int i = 0; i < phrase.Words.Length; i++)
        {
            using var letters = new GraphicsPath();
            letters.AddString(phrase.Words[i].Text, font.FontFamily, (int)FontStyle.Bold, size,
                new PointF(x, (image.Height - font.GetHeight(graphics)) / 2), format);
            graphics.DrawPath(outline, letters);
            graphics.FillPath(i == active ? Brushes.Gold : Brushes.White, letters);
            x += widths[i] + space;
        }
        return image;
    }
}

internal static class SpeechRecognizer
{
    private const string DefaultWhisper = @"D:\maksim\Documents\мои документы\ChatGPT\obs\whisper_cpp";

    public static async Task<SpeechTrack> RecognizeAsync(SourceVideo source, double start, double end,
        CancellationToken token)
    {
        string root = Environment.GetEnvironmentVariable("SHORTS_WHISPER_DIR") ?? DefaultWhisper;
        string cli = Path.GetFullPath(Path.Combine(root, "bin", "Release", "whisper-cli.exe"));
        string model = Path.GetFullPath(Path.Combine(root, "ggml-large-v3-turbo-q5_0.bin"));
        string vad = Path.GetFullPath(Path.Combine(root, "bin", "Release", "whisper-vad-speech-segments.exe"));
        const string vadModel = "ggml-silero-v6.2.0.bin";
        if (!File.Exists(cli) || !File.Exists(model) || !File.Exists(vad) || !File.Exists(Path.Combine(root, vadModel)))
            throw new FileNotFoundException("Не найден локальный Whisper. Укажите его папку в SHORTS_WHISPER_DIR.");
        string directory = Directory.CreateTempSubdirectory("shorts-speech-").FullName;
        try
        {
            string audio = Path.Combine(directory, "speech.wav");
            await VideoTools.RunAsync("ffmpeg", ["-v", "error", "-ss", Number(start), "-i", source.Path,
                "-t", Number(end - start), "-map", "0:a:0", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", audio],
                Stream.Null, directory, token);
            using var vadOutput = new MemoryStream();
            await VideoTools.RunAsync(vad, ["-vm", vadModel, "-vt", "0.45", "-vsd", "250", "-np", "-f", audio],
                vadOutput, root, token);
            var phrases = new List<SpeechPhrase>();
            foreach (Match match in Regex.Matches(Encoding.UTF8.GetString(vadOutput.ToArray()),
                @"Speech segment \d+: start = ([\d.]+), end = ([\d.]+)", RegexOptions.CultureInvariant))
            {
                double from = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) / 100;
                double to = Math.Min(end - start, double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) / 100);
                if (to - from < .04)
                    continue;
                string speech = Path.Combine(directory, "speech-part.wav");
                string output = Path.Combine(directory, "words");
                await VideoTools.RunAsync("ffmpeg", ["-v", "error", "-ss", Number(from), "-i", audio, "-t",
                    Number(to - from), "-c:a", "pcm_s16le", "-y", speech], Stream.Null, directory, token);
                await VideoTools.RunAsync(cli, ["-m", Path.GetFileName(model), "-f", speech, "-l", "ru", "-t", "8",
                    "-ml", "40", "-sow", "-ojf", "-of", output], Stream.Null, root, token);
                phrases.AddRange(Parse(await File.ReadAllTextAsync(output + ".json", token), start + from, start + to));
                File.Delete(output + ".json");
            }
            double previousEnd = start;
            for (int i = 0; i < phrases.Count; i++)
            {
                var phrase = phrases[i];
                phrases[i] = phrase with { LeadIn = Math.Max(previousEnd, phrase.Start - .08) };
                previousEnd = phrase.End;
            }
            return new SpeechTrack(source.Path, phrases.ToArray());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static string Number(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);

    internal static SpeechPhrase[] Parse(string json, double clipStart, double clipEnd)
    {
        using var document = JsonDocument.Parse(json);
        var phrases = new List<SpeechPhrase>();
        double previousEnd = clipStart;
        foreach (var segment in document.RootElement.GetProperty("transcription").EnumerateArray())
        {
            var offsets = segment.GetProperty("offsets");
            double segmentStart = Math.Max(previousEnd, clipStart + offsets.GetProperty("from").GetDouble() / 1000);
            double segmentEnd = Math.Min(clipEnd, clipStart + offsets.GetProperty("to").GetDouble() / 1000);
            if (segmentEnd - segmentStart < .04)
                continue;
            var raw = new List<(string Text, double Start, double End)>();
            foreach (var token in segment.GetProperty("tokens").EnumerateArray())
            {
                string text = token.GetProperty("text").GetString() ?? "";
                if (string.IsNullOrWhiteSpace(text) || text.StartsWith("[_", StringComparison.Ordinal))
                    continue;
                var timing = token.GetProperty("offsets");
                double from = timing.GetProperty("from").GetDouble() / 1000 + clipStart;
                double to = timing.GetProperty("to").GetDouble() / 1000 + clipStart;
                if (raw.Count == 0 || char.IsWhiteSpace(text[0]))
                    raw.Add((text.Trim(), from, to));
                else
                    raw[^1] = (raw[^1].Text + text.Trim(), raw[^1].Start, Math.Max(raw[^1].End, to));
            }
            if (raw.Count == 0)
                continue;
            double cursor = segmentStart;
            var words = new List<SpeechWord>();
            for (int i = 0; i < raw.Count; i++)
            {
                double lower = i == 0 ? segmentStart : cursor + .015;
                double upper = segmentEnd - .015 * (raw.Count - i);
                double from = lower <= upper ? Math.Clamp(raw[i].Start, lower, upper) :
                    segmentStart + (segmentEnd - segmentStart) * i / raw.Count;
                cursor = from;
                words.Add(new SpeechWord(raw[i].Text, from, Math.Clamp(raw[i].End + .07, Math.Min(from + .01, segmentEnd), segmentEnd)));
            }
            var group = new List<SpeechWord>();
            foreach (var word in words)
            {
                if (group.Count == 5 || (group.Count > 0 && word.Start - group[^1].End > .22))
                {
                    phrases.Add(new SpeechPhrase(group.ToArray(), Math.Min(word.Start, group[^1].End)));
                    group.Clear();
                }
                group.Add(word);
            }
            if (group.Count > 0)
                phrases.Add(new SpeechPhrase(group.ToArray(), group[^1].End));
            previousEnd = segmentEnd;
        }
        return phrases.ToArray();
    }
}