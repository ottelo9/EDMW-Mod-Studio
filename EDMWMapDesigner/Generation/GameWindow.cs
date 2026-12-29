using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace EDMWMapDesigner.Generation;

/// <summary>
/// Supports the window mode of the game, which it has but does not offer. The game neither centers its window after
/// changing the size nor keeps the mouse inside, so that the map would not scroll at the edges.
/// </summary>
internal static class GameWindow
{
    private const int IntervalMilliseconds = 50;
    private static readonly TimeSpan SearchLimit = TimeSpan.FromSeconds(60);
    private const string CompatibilityVariable = "__COMPAT_LAYER";
    private const string DpiAware = "HighDpiAware";
    private static int _running;

    /// <summary>The window sizes that fit on the main screen, largest first. The game only accepts sizes that are also screen modes.</summary>
    public static IReadOnlyList<Size> ReadSizes(GameCameraPreferences preferences)
    {
        var area = Screen.PrimaryScreen?.WorkingArea.Size ?? Size.Empty;
        var border = SystemInformation.FrameBorderSize;
        return ChooseSizes(GameCameraPatch.ReadScreenModes(),
            new(area.Width - 2 * border.Width, area.Height - 2 * border.Height - SystemInformation.CaptionHeight),
            preferences.ReplacesDirect3D, preferences.Widescreen);
    }

    private static Size[] ChooseSizes(IEnumerable<(int Width, int Height)> modes, Size available, bool replacesDirect3D, bool widescreen) =>
        [.. modes.Where(mode => mode.Width >= 800 && mode.Height >= 600 && mode.Width <= available.Width && mode.Height <= available.Height &&
                GameResolution.Loads(mode, replacesDirect3D) && (widescreen || mode.Width * 3 == mode.Height * 4))
            .OrderByDescending(mode => mode.Width * mode.Height).ThenByDescending(mode => mode.Width).Select(mode => new Size(mode.Width, mode.Height))];

    /// <summary>The chosen size. Without a usable choice 1920x1080, or the largest one that fits. Null when no size fits.</summary>
    public static Size? Choose(IReadOnlyList<Size> sizes, GameCameraPreferences preferences)
    {
        var chosen = new Size(preferences.WindowWidth, preferences.WindowHeight);
        var standard = new Size(1920, 1080);
        return sizes.Contains(chosen) ? chosen : sizes.Contains(standard) ? standard : sizes.Count > 0 ? sizes[0] : null;
    }

    /// <summary>
    /// The value of __COMPAT_LAYER that stops Windows from enlarging the game at a display scaling above 100 %. This blurs a
    /// window, and in full screen the mouse pointer can be away from the place where the game registers a click.
    /// Null when compatibility settings for this file already do it, because the variable would replace them.
    /// </summary>
    private static string? CompatibilityLayer(string executable)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            try
            {
                using var layers = root.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers");
                if (layers?.GetValue(Path.GetFullPath(executable)) is string value && value.Contains(DpiAware, StringComparison.OrdinalIgnoreCase)) return null;
            }
            catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        return DpiAware;
    }

    public static void AddCompatibility(ProcessStartInfo launcher, string executable)
    {
        if (CompatibilityLayer(executable) is { } layer) launcher.Environment[CompatibilityVariable] = layer;
    }

    /// <summary>Starts the game directly. Windows only reads the variable from the environment of the starting process.</summary>
    public static T WithCompatibility<T>(string executable, Func<T> start)
    {
        if (CompatibilityLayer(executable) is not { } layer) return start();
        var previous = Environment.GetEnvironmentVariable(CompatibilityVariable);
        Environment.SetEnvironmentVariable(CompatibilityVariable, layer);
        try { return start(); }
        finally { Environment.SetEnvironmentVariable(CompatibilityVariable, previous); }
    }

    /// <summary>Centers the game window and keeps the mouse inside until the game ends. Never throws.</summary>
    public static async Task WatchAsync()
    {
        if (!GameCameraPreferences.Load().WindowMode || Interlocked.Exchange(ref _running, 1) != 0) return;
        var name = Path.GetFileNameWithoutExtension(GameInstallationLocator.GameExecutableName);
        var clipped = false;
        try
        {
            // Continues for a while without a game, so that a restarted game is found again.
            for (var search = Stopwatch.StartNew(); search.Elapsed < SearchLimit; await Task.Delay(500).ConfigureAwait(false))
            {
                var processes = Process.GetProcessesByName(name);
                try
                {
                    if (processes.FirstOrDefault() is not { } game) continue;
                    var size = Size.Empty;
                    while (!game.HasExited)
                    {
                        clipped = Update(game.Id, ref size, clipped);
                        await Task.Delay(IntervalMilliseconds).ConfigureAwait(false);
                    }
                    if (clipped) _ = ClipCursor(0);
                    clipped = false;
                    search.Restart();
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                finally { foreach (var process in processes) process.Dispose(); }
            }
        }
        finally
        {
            if (clipped) _ = ClipCursor(0);
            Interlocked.Exchange(ref _running, 0);
        }
    }

    /// <summary>Returns whether the mouse is kept inside the game.</summary>
    private static bool Update(int game, ref Size size, bool clipped)
    {
        var window = GetForegroundWindow();
        var thread = GetWindowThreadProcessId(window, out var process);
        var origin = new Point();
        // Message boxes of the game are smaller than its smallest window.
        if (window == 0 || process != game || IsIconic(window) || !GetClientRect(window, out var client) || client.Right < 640 || client.Bottom < 480 ||
            !GetWindowRect(window, out var outer) || !ClientToScreen(window, ref origin))
        {
            if (clipped) _ = ClipCursor(0);
            return false;
        }
        KeepSize(window);
        var current = new Size(client.Right, client.Bottom);
        if (current != size)
        {
            size = current;
            var target = Center(Rectangle.FromLTRB(outer.Left, outer.Top, outer.Right, outer.Bottom).Size, Screen.FromHandle(window).WorkingArea);
            _ = SetWindowPos(window, 0, target.X, target.Y, 0, 0, NoSize | NoZOrder | NoActivate | Asynchronous);
            if (clipped) _ = ClipCursor(0);
            return false;
        }
        // While the player moves the window or uses its menu, the mouse is free.
        var state = new ThreadState { Size = Marshal.SizeOf<ThreadState>() };
        if (GetGUIThreadInfo(thread, ref state) && (state.Flags & (InMoveOrSize | InMenu)) != 0)
        {
            if (clipped) _ = ClipCursor(0);
            return false;
        }
        // The title bar stays within reach, but not the border above it, which would change the size of the window.
        var title = (origin.Y - outer.Top) * 3 / 4;
        var inside = new Rectangle(origin.X, origin.Y - title, current.Width, current.Height + title);
        if (!clipped && (!GetCursorPos(out var mouse) || !inside.Contains(mouse))) return false;
        var limit = new NativeRectangle { Left = inside.Left, Top = inside.Top, Right = inside.Right, Bottom = inside.Bottom };
        // Repeated every time, because Windows ends it on many occasions.
        return ClipCursor(ref limit);
    }

    /// <summary>
    /// The game only stretches its picture when the window gets another size. Without these menu entries, Windows does not
    /// let the borders be dragged, and without the maximize button it does not dock the window at the edges of the screen.
    /// The style of the border stays, because the game calculates its window size with it.
    /// </summary>
    private static void KeepSize(nint window)
    {
        var style = GetWindowLong(window, WindowStyle);
        if ((style & MaximizeButton) != 0)
        {
            _ = SetWindowLong(window, WindowStyle, style & ~MaximizeButton);
            _ = SetWindowPos(window, 0, 0, 0, 0, 0, NoSize | NoMove | NoZOrder | NoActivate | FrameChanged | Asynchronous);
        }
        var menu = GetSystemMenu(window, false);
        if (menu == 0) return;
        _ = DeleteMenu(menu, SizeCommand, 0);
        _ = DeleteMenu(menu, MaximizeCommand, 0);
    }

    /// <summary>A window that is too large keeps its title bar on the screen.</summary>
    private static Point Center(Size window, Rectangle area) =>
        new(area.Left + (area.Width - window.Width) / 2, area.Top + Math.Max(0, (area.Height - window.Height) / 2));

    internal static void Verify()
    {
        (int, int)[] modes = [(640, 480), (1024, 768), (1600, 900), (1920, 1080), (1920, 1200), (2560, 1440)];
        var available = new Size(2540, 1340);
        if (!ChooseSizes(modes, available, true, true).SequenceEqual([new(1920, 1200), new(1920, 1080), new(1600, 900), new(1024, 768)]) ||
            !ChooseSizes(modes, available, false, true).SequenceEqual([new(1920, 1080), new(1600, 900), new(1024, 768)]) ||
            !ChooseSizes(modes, available, true, false).SequenceEqual([new(1024, 768)]))
            throw new InvalidOperationException("Only window sizes that fit and that the game can use may be offered.");
        Size[] sizes = [new(1920, 1200), new(1920, 1080), new(1600, 900)];
        if (Choose(sizes, new() { WindowWidth = 1600, WindowHeight = 900 }) != sizes[2] || Choose(sizes, new()) != sizes[1] ||
            Choose(sizes[2..], new()) != sizes[2] || Choose([], new()) is not null)
            throw new InvalidOperationException("A window size that is not available must be replaced.");
        if (Center(new(1000, 600), new(100, 50, 2000, 1000)) != new Point(600, 250) || Center(new(1000, 1100), new(0, 0, 2000, 1000)) != new Point(500, 0))
            throw new InvalidOperationException("The game window must be centered with a visible title bar.");
    }

    private const int WindowStyle = -16;
    private const int MaximizeButton = 0x00010000;
    private const uint SizeCommand = 0xF000;
    private const uint MaximizeCommand = 0xF030;
    private const int InMoveOrSize = 0x02;
    private const int InMenu = 0x04 | 0x08 | 0x10;
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoZOrder = 0x0004;
    private const uint NoActivate = 0x0010;
    private const uint FrameChanged = 0x0020;
    private const uint Asynchronous = 0x4000;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRectangle { public int Left, Top, Right, Bottom; }

    // GUITHREADINFO; only the fields used here are named.
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct ThreadState
    {
        [FieldOffset(0)] public int Size;
        [FieldOffset(4)] public int Flags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint thread, ref ThreadState state);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint window, int index, int value);

    [DllImport("user32.dll")]
    private static extern nint GetSystemMenu(nint window, [MarshalAs(UnmanagedType.Bool)] bool reset);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteMenu(nint menu, uint item, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out NativeRectangle rectangle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRectangle rectangle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref Point point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClipCursor(ref NativeRectangle rectangle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClipCursor(nint none);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
