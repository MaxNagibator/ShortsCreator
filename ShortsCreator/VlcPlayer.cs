using System.Runtime.InteropServices;

namespace ShortsEditor;

internal sealed class VlcPlayer : IDisposable
{
    private const string VlcDirectory = @"C:\Program Files\VideoLAN\VLC";
    private const string Library = "libvlc";
    private nint instance;
    private nint player;

    static VlcPlayer()
    {
        NativeLibrary.SetDllImportResolver(typeof(VlcPlayer).Assembly, (name, _, _) =>
        {
            if (name != Library)
                return 0;
            // libvlc depends on libvlccore from the same installation.
            NativeLibrary.Load(Path.Combine(VlcDirectory, "libvlccore.dll"));
            return NativeLibrary.Load(Path.Combine(VlcDirectory, "libvlc.dll"));
        });
    }

    public VlcPlayer(nint window)
    {
        string[] options = ["--ignore-config", "--no-video-title-show", "--no-osd", "--no-snapshot-preview",
            "--avcodec-hw=none", "--vout=wingdi,none"];
        nint[] nativeOptions = options.Select(Marshal.StringToCoTaskMemUTF8).ToArray();
        try
        {
            instance = libvlc_new(nativeOptions.Length, nativeOptions);
        }
        finally
        {
            foreach (nint option in nativeOptions)
                Marshal.FreeCoTaskMem(option);
        }

        if (instance == 0)
            throw new InvalidOperationException("Не удалось запустить VLC");
        player = libvlc_media_player_new(instance);
        if (player == 0)
        {
            Dispose();
            throw new InvalidOperationException("Не удалось создать плеер VLC");
        }
        libvlc_media_player_set_hwnd(player, window);
    }

    public double Time => libvlc_media_player_get_time(player) / 1000d;
    public void Seek(double seconds) => libvlc_media_player_set_time(player, (long)Math.Round(seconds * 1000));
    public void Pause(bool paused) => libvlc_media_player_set_pause(player, paused ? 1 : 0);
    public bool IsPlaying => libvlc_media_player_is_playing(player) != 0;

    public Bitmap? CaptureFrame()
    {
        string path = Path.Combine(Path.GetTempPath(), $"shorts-vlc-{Guid.NewGuid():N}.png");
        try
        {
            if (libvlc_video_take_snapshot(player, 0, path, 800, 0) != 0 || !File.Exists(path))
                return null;
            using var image = Image.FromFile(path);
            return new Bitmap(image);
        }
        finally { File.Delete(path); }
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int libvlc_video_take_snapshot(nint player, uint index,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint width, uint height);

    public bool SetRate(double rate) => libvlc_media_player_set_rate(player, (float)rate) == 0;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int libvlc_media_player_set_rate(nint player, float rate);

    public void Play()
    {
        if (libvlc_media_player_play(player) != 0)
            throw new InvalidOperationException("VLC не смог запустить воспроизведение");
    }

    public void Open(string path)
    {
        nint media = libvlc_media_new_path(instance, path);
        if (media == 0)
            throw new InvalidOperationException("VLC не открыл файл");
        libvlc_media_player_stop(player);
        try
        {
            libvlc_media_add_option(media, ":avcodec-hw=none");
            libvlc_media_player_set_media(player, media);
            Play();
        }
        finally
        {
            libvlc_media_release(media);
        }
    }

    public void Dispose()
    {
        if (player != 0)
        {
            libvlc_media_player_stop(player);
            libvlc_media_player_release(player);
            player = 0;
        }
        if (instance != 0)
        {
            libvlc_release(instance);
            instance = 0;
        }
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern nint libvlc_new(int argc, nint[] argv);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void libvlc_release(nint instance);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern nint libvlc_media_player_new(nint instance);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern nint libvlc_media_new_path(nint instance, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void libvlc_media_add_option(nint media, [MarshalAs(UnmanagedType.LPUTF8Str)] string option);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void libvlc_media_release(nint media);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void libvlc_media_player_set_media(nint player, nint media);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void libvlc_media_player_set_hwnd(nint player, nint window);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int libvlc_media_player_play(nint player);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void libvlc_media_player_stop(nint player);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void libvlc_media_player_set_pause(nint player, int paused);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int libvlc_media_player_is_playing(nint player);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern long libvlc_media_player_get_time(nint player);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void libvlc_media_player_set_time(nint player, long time);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void libvlc_media_player_release(nint player);
}
