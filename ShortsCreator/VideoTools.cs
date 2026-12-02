using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace ShortsEditor;

internal record SourceVideo(string Path, double Duration, int Width, int Height);
internal record Clip(SourceVideo Source, double Start, double End, Rectangle[] Regions,
    Rectangle[] Layout, ClipCaption[] Captions, int HiddenLayers, Rectangle Background, Rectangle? BackgroundRegion, SpeechTrack? Speech = null, SavedLogo? Logo = null, Point? SubtitlePosition = null)
{
    public override string ToString() =>
        $"{Path.GetFileName(Source.Path)} · {VideoTools.Stamp(Start)} → {VideoTools.Stamp(End)}";
}

internal static class VideoTools
{
    private const string FfmpegDirectory = @"C:\Services\utils\ffmpeg";
    public const string DefaultSource = @"M:\записи\2.mkv";
    public const int BackgroundLayer = 4;
    public const int LogoLayer = 5;
    public const int SubtitlesLayer = 6;
    public const int FirstCaptionLayer = 7;

    public static Rectangle DefaultBackground(Size source)
    {
        double scale = Math.Min((double)OutputSize.Width / source.Width, (double)OutputSize.Height / source.Height);
        int width = (int)Math.Round(source.Width * scale);
        int height = (int)Math.Round(source.Height * scale);
        return new Rectangle((OutputSize.Width - width) / 2, (OutputSize.Height - height) / 2, width, height);
    }

    public static readonly Size OutputSize = new(1080, 1920);
    public static readonly Size MaximumLayerSize = new(OutputSize.Width * 4, OutputSize.Height * 4);

    public static Point ClampLayerPosition(Point position, Size size, bool keepInside)
    {
        if (keepInside)
            return new Point(Math.Clamp(position.X, 0, OutputSize.Width - size.Width),
                Math.Clamp(position.Y, 0, OutputSize.Height - size.Height));
        int visibleWidth = Math.Min(24, size.Width);
        int visibleHeight = Math.Min(24, size.Height);
        return new Point(Math.Clamp(position.X, visibleWidth - size.Width, OutputSize.Width - visibleWidth),
            Math.Clamp(position.Y, visibleHeight - size.Height, OutputSize.Height - visibleHeight));
    }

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

    public static async Task<Bitmap> ReadFrameAsync(SourceVideo source, double time, CancellationToken token, bool fast = false)
    {
        using var result = new MemoryStream();
        List<string> args = ["-v", "error", "-ss", FormatSeconds(time), "-i", source.Path,
            "-map", "0:v:0", "-an", "-frames:v", "1", "-threads", "1", "-c:v", fast ? "mjpeg" : "png"];
        if (fast)
            args.AddRange(["-q:v", "5"]);
        args.AddRange(["-f", "image2pipe", "-"]);
        await RunAsync("ffmpeg", args, result, null, token);
        if (result.Length == 0)
            throw new InvalidDataException("В этой точке нет кадра");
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
            var captionBounds = new List<Rectangle>();
            foreach (var caption in clip.Captions.Where(item => item.HasText))
            {
                string overlay = Path.Combine(temp, $"caption-{captionBounds.Count}.png");
                captionBounds.Add(caption.WriteOverlay(overlay));
                args.AddRange(["-i", overlay]);
            }
            if (clip.Logo is { } logo)
                args.AddRange(["-i", logo.Path]);
            bool subtitles = clip.Speech?.WriteAss(Path.Combine(temp, "speech.ass"), clip.Start, clip.End, clip.SubtitlePosition) == true;
            args.AddRange(["-filter_complex", BuildGraph(clip, preview, captionBounds, subtitles), "-map", "[out]"]);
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

    private static string BuildGraph(Clip clip, bool preview, IReadOnlyList<Rectangle> captionBounds, bool subtitles)
    {
        int[] visible = Enumerable.Range(0, clip.Layout.Length)
            .Where(i => (clip.HiddenLayers & (1 << i)) == 0).ToArray();
        bool showBackground = (clip.HiddenLayers & (1 << BackgroundLayer)) == 0;
        string inputs = (showBackground ? "[backgroundInput]" : "") + string.Concat(visible.Select(i => $"[layerInput{i}]"));
        int inputCount = 1 + visible.Length + (showBackground ? 1 : 0);
        string source = inputCount == 1 ? "[0:v]format=yuv444p[base]"
            : $"[0:v]format=yuv444p,split={inputCount}[base]{inputs}";
        List<string> parts = [source,
            $"[base]scale={OutputSize.Width}:{OutputSize.Height},setsar=1,drawbox=c=black:t=fill[canvas]"];
        string previous = "canvas";
        if (showBackground)
        {
            var box = clip.Background;
            string crop = clip.BackgroundRegion is Rectangle region
                ? $"crop={region.Width}:{region.Height}:{region.X}:{region.Y}," : "";
            parts.Add($"[backgroundInput]{crop}scale={box.Width}:{box.Height}:force_original_aspect_ratio=decrease," +
                "setsar=1,drawbox=c=black@0.35:t=fill[background]");
            parts.Add($"[canvas][background]overlay={box.X}+({box.Width}-overlay_w)/2:{box.Y}+({box.Height}-overlay_h)/2:format=yuv444[backdrop]");
            previous = "backdrop";
        }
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

        for (int i = 0; i < captionBounds.Count; i++)
        {
            var box = captionBounds[i];
            string next = $"captioned{i}";
            parts.Add($"[{previous}][{i + 1}:v]overlay={box.X}:{box.Y}:format=yuv444:repeatlast=1[{next}]");
            previous = next;
        }

        if (clip.Logo is { } logo)
        {
            var box = logo.Position;
            int input = captionBounds.Count + 1;
            parts.Add($"[{input}:v]format=rgba,scale={box.Width}:{box.Height}:force_original_aspect_ratio=decrease[logo]");
            parts.Add($"[{previous}][logo]overlay={box.X}+({box.Width}-overlay_w)/2:{box.Y}+({box.Height}-overlay_h)/2:" +
                "format=yuv444:repeatlast=1[withLogo]");
            previous = "withLogo";
        }
        if (subtitles)
        {
            parts.Add($"[{previous}]ass=filename=speech.ass[speech]");
            previous = "speech";
        }

        string format = preview ? "scale=216:384,format=rgb24" : "fps=60,format=yuv420p";
        parts.Add($"[{previous}]{format}[out]");
        return string.Join(';', parts);
    }

    internal static async Task RunAsync(string executable, IEnumerable<string> args, Stream stdout,
        string? directory, CancellationToken token)
    {
        var info = new ProcessStartInfo(Path.IsPathFullyQualified(executable)
            ? executable : Path.Combine(FfmpegDirectory, executable + ".exe"))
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
