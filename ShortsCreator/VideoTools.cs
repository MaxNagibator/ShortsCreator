using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace ShortsEditor;

internal record SourceVideo(string Path, double Duration, int Width, int Height);
internal record Clip(SourceVideo Source, double Start, double End, Rectangle[] Regions,
    Rectangle[] Layout, ClipCaption[] Captions, int HiddenLayers, Rectangle Background, Rectangle? BackgroundRegion, SpeechTrack? Speech = null, SavedLogo? Logo = null, Point? SubtitlePosition = null, double Speed = 1, LayerFrame[]? Frames = null)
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

    public static async Task ExportMontageAsync(Clip template, IReadOnlyList<MontagePart> parts, string output,
        CancellationToken token, Action<int, int> progress)
    {
        string directory = Directory.CreateTempSubdirectory("shorts-montage-").FullName;
        string partial = Path.Combine(Path.GetDirectoryName(output)!, $".short-{Guid.NewGuid():N}.mp4");
        try
        {
            var manifest = new List<string>();
            for (int i = 0; i < parts.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                progress(i + 1, parts.Count);
                var part = parts[i];
                string file = $"part-{i}.mp4";
                await ExportAsync(template with { Start = part.Range.Start, End = part.Range.End, Speed = part.Speed },
                    Path.Combine(directory, file), token);
                manifest.Add($"file '{file}'");
            }
            await File.WriteAllLinesAsync(Path.Combine(directory, "parts.txt"), manifest, token);
            await RunAsync("ffmpeg", ["-v", "error", "-f", "concat", "-safe", "1", "-i", "parts.txt",
                "-c", "copy", "-movflags", "+faststart", "-n", partial], Stream.Null, directory, token);
            token.ThrowIfCancellationRequested();
            File.Move(partial, output, overwrite: true);
        }
        finally
        {
            File.Delete(partial);
            Directory.Delete(directory, recursive: true);
        }
    }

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
            var frames = LayerFrame.Normalize(clip.Frames);
            int nextInput = captionBounds.Count + 1;
            var rounded = new Dictionary<int, FrameInput>();
            for (int i = 0; i <= BackgroundLayer; i++)
            {
                if ((clip.HiddenLayers & (1 << i)) != 0 || !frames[i].Enabled || frames[i].Radius == 0)
                    continue;
                var area = i == BackgroundLayer ? clip.Background : clip.Layout[i];
                var region = i == BackgroundLayer ? clip.BackgroundRegion?.Size ?? new Size(clip.Source.Width, clip.Source.Height)
                    : clip.Regions[i].Size;
                var fitted = LayerFrame.Fit(area, region);
                string mask = Path.Combine(temp, $"frame-mask-{i}.png");
                string edge = Path.Combine(temp, $"frame-edge-{i}.png");
                WriteFrameImages(frames[i], fitted.Size, mask, edge);
                args.AddRange(["-i", mask, "-i", edge]);
                rounded.Add(i, new FrameInput(fitted, nextInput, nextInput + 1));
                nextInput += 2;
            }
            int logoInput = -1;
            Rectangle? fittedLogo = null;
            if (clip.Logo is { } logo)
            {
                string path = logo.Path;
                var frame = frames[LogoLayer];
                if (frame.Enabled && (frame.Radius != 0 || frame.Width != 0))
                {
                    using var original = Image.FromFile(path);
                    var box = LayerFrame.Fit(logo.Position.ToRectangle(), original.Size);
                    fittedLogo = box;
                    using var rendered = new Bitmap(box.Width, box.Height);
                    using var graphics = Graphics.FromImage(rendered);
                    graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    var bounds = new Rectangle(Point.Empty, box.Size);
                    frame.Paint(graphics, bounds, 1, () => graphics.DrawImage(original, bounds));
                    path = Path.Combine(temp, "framed-logo.png");
                    rendered.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                logoInput = nextInput;
                args.AddRange(["-i", path]);
            }
            bool subtitles = clip.Speech?.WriteAss(Path.Combine(temp, "speech.ass"), clip.Start, clip.End, clip.SubtitlePosition) == true;
            args.AddRange(["-filter_complex", BuildGraph(clip, preview, captionBounds, subtitles, frames, rounded, logoInput, fittedLogo), "-map", "[out]"]);
            if (preview)
                args.AddRange(["-frames:v", "1", "-threads", "1", "-c:v", "png", "-f", "image2pipe", "-"]);
            else
            {
                partial = Path.Combine(Path.GetDirectoryName(output!)!, $".short-{Guid.NewGuid():N}.mp4");
                if (clip.Speed != 1)
                    args.AddRange(["-af", $"atrim=duration={FormatSeconds(clip.End - clip.Start)},{AudioTempo(clip.Speed)},apad"]);
                args.AddRange(["-map", "0:a:0?", "-t", FormatSeconds((clip.End - clip.Start) / clip.Speed),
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

    private static string AudioTempo(double speed)
    {
        var filters = new List<string>();
        while (speed > 2)
        {
            filters.Add("atempo=2");
            speed /= 2;
        }
        while (speed < .5)
        {
            filters.Add("atempo=0.5");
            speed *= 2;
        }
        filters.Add($"atempo={speed.ToString("0.######", CultureInfo.InvariantCulture)}");
        return string.Join(',', filters);
    }

    private static string FormatSeconds(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);

    private sealed record FrameInput(Rectangle Box, int Mask, int Edge);

    private static string SquareBorder(LayerFrame frame)
    {
        if (!frame.Enabled || frame.Width == 0 || frame.Radius > 0)
            return "";
        var color = Color.FromArgb(frame.Argb);
        return $",drawbox=c=0x{color.R:X2}{color.G:X2}{color.B:X2}:t={frame.Width}";
    }

    private static void WriteFrameImages(LayerFrame frame, Size size, string maskPath, string edgePath)
    {
        var bounds = new Rectangle(Point.Empty, size);
        using var mask = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(mask))
        using (var path = LayerFrame.Outline(bounds, frame.Radius))
        {
            graphics.Clear(Color.Black);
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.FillPath(Brushes.White, path);
        }
        mask.Save(maskPath, System.Drawing.Imaging.ImageFormat.Png);
        using var edge = new Bitmap(size.Width, size.Height);
        using (var graphics = Graphics.FromImage(edge))
        {
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            frame.PaintBorder(graphics, bounds, 1);
        }
        edge.Save(edgePath, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static string BuildGraph(Clip clip, bool preview, IReadOnlyList<Rectangle> captionBounds, bool subtitles,
        LayerFrame[] frames, IReadOnlyDictionary<int, FrameInput> rounded, int logoInput, Rectangle? fittedLogo)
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

        void AddLayer(int index, Rectangle placement, string filters)
        {
            bool hasRound = rounded.TryGetValue(index, out var round);
            var box = hasRound ? round!.Box : placement;
            string scale = $"scale={box.Width}:{box.Height}" + (hasRound ? "" : ":force_original_aspect_ratio=decrease");
            string input = index == BackgroundLayer ? "backgroundInput" : $"layerInput{index}";
            string layer = $"layer{index}";
            string stage = $"stage{index}";
            parts.Add($"[{input}]{filters}{scale},setsar=1" +
                (index == BackgroundLayer ? ",drawbox=c=black@0.35:t=fill" : index == 0 ? ",vignette=angle=PI/5:mode=forward" : "") +
                $"{SquareBorder(frames[index])}[{layer}]");
            if (hasRound)
            {
                parts.Add($"[{round!.Mask}:v]format=gray[mask{index}]");
                parts.Add($"[{layer}][mask{index}]alphamerge[rounded{index}]");
                parts.Add($"[{previous}][rounded{index}]overlay={box.X}:{box.Y}:format=yuv444[filled{index}]");
                parts.Add($"[filled{index}][{round.Edge}:v]overlay={box.X}:{box.Y}:format=yuv444[{stage}]");
            }
            else
                parts.Add($"[{previous}][{layer}]overlay={box.X}+({box.Width}-overlay_w)/2:" +
                    $"{box.Y}+({box.Height}-overlay_h)/2:format=yuv444[{stage}]");
            previous = stage;
        }

        if (showBackground)
        {
            var box = clip.Background;
            string crop = clip.BackgroundRegion is Rectangle region
                ? $"crop={region.Width}:{region.Height}:{region.X}:{region.Y}," : "";
            AddLayer(BackgroundLayer, box, crop);
        }
        foreach (int i in visible)
        {
            var r = clip.Regions[i];
            AddLayer(i, clip.Layout[i], $"crop={r.Width}:{r.Height}:{r.X}:{r.Y},");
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
            var box = fittedLogo ?? logo.Position.ToRectangle();
            string scale = fittedLogo is null ? $",scale={box.Width}:{box.Height}:force_original_aspect_ratio=decrease" : "";
            parts.Add($"[{logoInput}:v]format=rgba{scale}[logo]");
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
        string speed = clip.Speed == 1 ? "" :
            $"trim=duration={FormatSeconds(clip.End - clip.Start)},setpts=PTS/{FormatSeconds(clip.Speed)},tpad=stop_mode=clone:stop_duration=0.5,";
        parts.Add($"[{previous}]{speed}{format}[out]");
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
