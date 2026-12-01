using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace ShortsEditor;

internal record SourceVideo(string Path, double Duration, int Width, int Height);
internal record Clip(SourceVideo Source, double Start, double End, Rectangle[] Regions,
    Rectangle[] Layout, ClipCaption Caption, int HiddenLayers)
{
    public override string ToString() =>
        $"{Path.GetFileName(Source.Path)} · {VideoTools.Stamp(Start)} → {VideoTools.Stamp(End)}";
}

internal static class VideoTools
{
    private const string FfmpegDirectory = @"C:\Services\utils\ffmpeg";
    public const string DefaultSource = @"M:\записи\19.mkv";
    public static readonly Size OutputSize = new(1080, 1920);

    public static Rectangle[] DefaultLayout() =>
        [new(0, 620, 1080, 1300), new(148, 28, 480, 300),
         new(712, 28, 216, 300), new(0, 506, 1080, 124)];

    public static readonly (string Name, Rectangle Region)[] Preset =
    [
        ("Игра", new(558, 112, 804, 968)),
        ("Камера", new(48, 628, 220, 180)),
        ("Здоровье", new(12, 0, 164, 244)),
        ("Инвентарь", new(570, 0, 898, 112))
    ];

    public static string Stamp(double seconds)
    {
        var time = TimeSpan.FromMilliseconds(Math.Round(Math.Max(seconds, 0) * 1000));
        return $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}";
    }

    public static double ParseTime(string value)
    {
        string[] fields = value.Trim().Replace(',', '.').Split(':');
        double seconds = 0;
        if (fields.Length <= 3)
        {
            foreach (string field in fields)
            {
                if (!double.TryParse(field, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double part))
                    throw new FormatException("Введите секунды или время ЧЧ:ММ:СС.мс");
                seconds = 60 * seconds + part;
            }
            if (double.IsFinite(seconds))
                return seconds;
        }
        throw new FormatException("Введите секунды или время ЧЧ:ММ:СС.мс");
    }

    public static string FormatRegion(Rectangle r) => $"{r.X},{r.Y},{r.Width},{r.Height}";

    public static Rectangle ParseRegion(string value, SourceVideo source, string name)
    {
        string[] fields = value.Split(',');
        if (fields.Length == 4 && int.TryParse(fields[0], out int x) && int.TryParse(fields[1], out int y)
            && int.TryParse(fields[2], out int width) && int.TryParse(fields[3], out int height)
            && x >= 0 && y >= 0 && width >= 2 && height >= 2
            && x <= source.Width - width && y <= source.Height - height)
            return new Rectangle(x, y, width, height);
        throw new FormatException($"{name}: нужны x,y,ширина,высота внутри кадра {source.Width}×{source.Height}");
    }

    public static async Task<SourceVideo> ProbeAsync(string path, CancellationToken token)
    {
        using var result = new MemoryStream();
        await RunAsync("ffprobe", ["-v", "error", "-select_streams", "v:0", "-show_entries",
            "stream=width,height:format=duration", "-of", "json", path], result, null, token);
        result.Position = 0;
        using var doc = await JsonDocument.ParseAsync(result, cancellationToken: token);
        var streams = doc.RootElement.GetProperty("streams");
        if (streams.GetArrayLength() == 0)
            throw new InvalidDataException("В файле нет видео");
        var stream = streams[0];
        double duration = double.Parse(doc.RootElement.GetProperty("format").GetProperty("duration").GetString()!,
            CultureInfo.InvariantCulture);
        if (!double.IsFinite(duration) || duration <= 0)
            throw new InvalidDataException("Не удалось определить длительность видео");
        return new SourceVideo(path, duration, stream.GetProperty("width").GetInt32(), stream.GetProperty("height").GetInt32());
    }

    public static async Task<Bitmap> PreviewAsync(Clip clip, CancellationToken token)
    {
        using var result = new MemoryStream();
        await RenderAsync(clip, null, result, token);
        result.Position = 0;
        using var image = Image.FromStream(result);
        return new Bitmap(image);
    }

    public static Task ExportAsync(Clip clip, string output, CancellationToken token) =>
        RenderAsync(clip, output, Stream.Null, token);

    private static async Task RenderAsync(Clip clip, string? output, Stream result, CancellationToken token)
    {
        bool preview = output is null;
        string temp = Directory.CreateTempSubdirectory("shorts-").FullName;
        string? partial = null;
        try
        {
            List<string> args = ["-hide_banner", "-loglevel", "error", "-nostdin", "-filter_complex_threads", "2",
                "-ss", FormatSeconds(clip.Start), "-i", clip.Source.Path];
            Rectangle captionBounds = Rectangle.Empty;
            if (clip.Caption.HasText)
            {
                string overlay = Path.Combine(temp, "caption.png");
                captionBounds = clip.Caption.WriteOverlay(overlay);
                args.AddRange(["-i", overlay]);
            }
            args.AddRange(["-filter_complex", BuildGraph(clip, preview, captionBounds), "-map", "[out]"]);
            if (preview)
                args.AddRange(["-frames:v", "1", "-threads", "1", "-c:v", "png", "-f", "image2pipe", "-"]);
            else
            {
                partial = Path.Combine(Path.GetDirectoryName(output!)!, $".short-{Guid.NewGuid():N}.mp4");
                args.AddRange(["-map", "0:a:0?", "-t", FormatSeconds(clip.End - clip.Start),
                    "-c:v", "libx264", "-preset", "veryfast", "-crf", "19", "-threads", "6",
                    "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", "-n", partial]);
            }
            await RunAsync("ffmpeg", args, result, temp, token);
            token.ThrowIfCancellationRequested();
            if (partial is not null)
                File.Move(partial, output!, overwrite: true);
        }
        finally
        {
            if (partial is not null)
                File.Delete(partial);
            Directory.Delete(temp, recursive: true);
        }
    }

    private static string FormatSeconds(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);

    private static string BuildGraph(Clip clip, bool preview, Rectangle captionBounds)
    {
        int[] visible = Enumerable.Range(0, clip.Layout.Length)
            .Where(i => (clip.HiddenLayers & (1 << i)) == 0).ToArray();
        string inputs = string.Concat(visible.Select(i => $"[layerInput{i}]"));
        string source = visible.Length == 0 ? "[0:v]format=yuv444p[base]"
            : $"[0:v]format=yuv444p,split={visible.Length + 1}[base]{inputs}";
        List<string> parts = [source,
            $"[base]scale={OutputSize.Width}:{OutputSize.Height},setsar=1,drawbox=c=black:t=fill[canvas]"];
        string previous = "canvas";
        foreach (int i in visible)
        {
            var r = clip.Regions[i];
            var d = clip.Layout[i];
            string style = i switch
            {
                0 => ",vignette=angle=PI/5:mode=forward",
                1 or 2 => ",drawbox=c=white@0.6:t=3",
                _ => ""
            };
            parts.Add($"[layerInput{i}]crop={r.Width}:{r.Height}:{r.X}:{r.Y}," +
                $"scale={d.Width}:{d.Height}:force_original_aspect_ratio=decrease,setsar=1{style}[layer{i}]");
            parts.Add($"[{previous}][layer{i}]overlay={d.X}+({d.Width}-overlay_w)/2:" +
                $"{d.Y}+({d.Height}-overlay_h)/2:format=yuv444[stage{i}]");
            previous = $"stage{i}";
        }

        if (clip.Caption.HasText)
        {
            parts.Add($"[{previous}][1:v]overlay={captionBounds.X}:{captionBounds.Y}:format=yuv444:repeatlast=1[captioned]");
            previous = "captioned";
        }

        string format = preview ? "scale=216:384,format=rgb24" : "fps=60,format=yuv420p";
        parts.Add($"[{previous}]{format}[out]");
        return string.Join(';', parts);
    }

    private static async Task RunAsync(string executable, IEnumerable<string> args, Stream stdout,
        string? directory, CancellationToken token)
    {
        var info = new ProcessStartInfo(Path.Combine(FfmpegDirectory, executable + ".exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            WorkingDirectory = directory ?? ""
        };
        foreach (string arg in args)
            info.ArgumentList.Add(arg);
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Не удалось запустить {executable}");
        using var registration = token.Register(() =>
        {
            try { process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        var error = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(stdout), process.WaitForExitAsync(), error);
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new InvalidOperationException((await error).Trim());
    }
}
