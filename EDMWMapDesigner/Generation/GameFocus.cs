using System.Diagnostics;
using System.Runtime.InteropServices;

namespace EDMWMapDesigner.Generation;

/// <summary>
/// Hands the focus to a newly started game. EDMW takes exclusive mouse and keyboard access when its menu opens, which
/// Windows only grants to the foreground window. If that fails, the game tries again only after a window switch, so its
/// menu does not react until Alt+Tab is pressed twice.
/// </summary>
internal static class GameFocus
{
    private const int IntervalMilliseconds = 200;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(40);
    // The menu opens within this time after the game window has come to the front.
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(15);

    /// <summary>Watches the running game while it loads. Never throws, because the game itself has already started.</summary>
    public static async Task WatchAsync()
    {
        var name = Path.GetFileNameWithoutExtension(GameInstallationLocator.GameExecutableName);
        var elapsed = Stopwatch.StartNew();
        var focused = new Stopwatch();
        nint used = 0;
        while (elapsed.Elapsed < Limit && focused.Elapsed < Settled)
        {
            try
            {
                var processes = Process.GetProcessesByName(name);
                try
                {
                    if (processes.FirstOrDefault() is { } game)
                    {
                        var (foreground, front) = Foreground();
                        // The game may replace its window while it loads. While the window that was in front still exists,
                        // only the player can have switched away from it.
                        var left = used != 0 && IsWindowVisible(used);
                        if (foreground == game.Id)
                        {
                            used = front;
                            focused.Start();
                        }
                        else if (HasLeft(foreground, left)) return;
                        else
                        {
                            focused.Reset();
                            var window = game.MainWindowHandle;
                            if (window != 0 && IsWindowVisible(window) && !left && MayActivate(foreground, game.Id, Environment.ProcessId))
                            {
                                _ = AllowSetForegroundWindow((uint)game.Id);
                                _ = SetForegroundWindow(window);
                            }
                        }
                    }
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            await Task.Delay(IntervalMilliseconds).ConfigureAwait(false);
        }
    }

    /// <summary>Takes the focus only from Mod Studio or from no window at all, never from another program.</summary>
    private static bool MayActivate(int foreground, int game, int own) => foreground != game && (foreground == 0 || foreground == own);

    /// <summary>The player uses another window, Mod Studio included. No window at all is only a moment during the change.</summary>
    private static bool HasLeft(int foreground, bool left) => left && foreground != 0;

    internal static void Verify()
    {
        if (!HasLeft(1, true) || HasLeft(1, false) || HasLeft(0, true))
            throw new InvalidOperationException("The game must stay in the background after the player has switched away from it.");
        if (!MayActivate(1, 2, 1) || !MayActivate(0, 2, 1) || MayActivate(2, 2, 1) || MayActivate(3, 2, 1))
            throw new InvalidOperationException("The game may take the focus only from Mod Studio.");
    }

    private static (int Process, nint Window) Foreground()
    {
        var window = GetForegroundWindow();
        if (window == 0) return (0, 0);
        _ = GetWindowThreadProcessId(window, out var process);
        return ((int)process, window);
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint process);
}
