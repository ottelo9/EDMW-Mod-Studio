using Microsoft.Win32;

namespace EDMWMapDesigner.Generation;

/// <summary>
/// Selects the window mode or full screen, and corrects a saved game resolution that would end the game. EDMW opens it without any check: it aborts when the main
/// screen does not offer it, and larger ones crash in the Direct3D 8 drivers while a match loads.
/// </summary>
internal static class GameResolution
{
    /// <summary>Crashes were seen at 1920x1200 (Intel) and 2560x1440 (NVIDIA), but not at 1920x1080. DXVK and dgVoodoo2 replace Direct3D 8.</summary>
    public const int LargestWidth = 1920;
    public const int LargestHeight = 1080;
    private const string KeyPath = @"Software\SSSI\Empires";
    private const string WidthName = "Game Window Width";
    private const string HeightName = "Game Window Height";
    private const string DepthName = "Game Bit Depth";
    /// <summary>The game reads this value but has no option for it. Without it, the game uses the full screen.</summary>
    private const string FullScreenName = "Full Screen Mode";
    /// <summary>
    /// With this value, the game moves the pointer itself in window mode. It must be off, because the pointer could then not
    /// reach the title bar. The mouse is shared with Windows instead (GameCameraPatch.CreateTitleBar).
    /// </summary>
    private const string DirectInputMouseName = "Use Direct Input To Update Mouse";

    public static void Apply(GameCameraPreferences preferences)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
            if (key is null) return;
            // Without the saved mode, the game saves 800x600 with 16 bits and aborts, because current screens only offer 32 bits.
            if (key.GetValue(DepthName) is int and not 32) key.SetValue(DepthName, 32, RegistryValueKind.DWord);
            if (preferences.WindowMode)
            {
                if (GameWindow.Choose(GameWindow.ReadSizes(preferences), preferences) is { } size)
                {
                    if (preferences.FullScreenWidth == 0 && key.GetValue(WidthName) is int fullWidth && key.GetValue(HeightName) is int fullHeight)
                    {
                        (preferences.FullScreenWidth, preferences.FullScreenHeight) = (fullWidth, fullHeight);
                        preferences.Save();
                    }
                    key.SetValue(WidthName, size.Width, RegistryValueKind.DWord);
                    key.SetValue(HeightName, size.Height, RegistryValueKind.DWord);
                }
                key.SetValue(DirectInputMouseName, 0, RegistryValueKind.DWord);
                key.SetValue(FullScreenName, 0, RegistryValueKind.DWord);
                return;
            }
            if (key.GetValue(FullScreenName) is 0) key.SetValue(FullScreenName, 1, RegistryValueKind.DWord);
            if (preferences.FullScreenWidth > 0 && preferences.FullScreenHeight > 0)
            {
                key.SetValue(WidthName, preferences.FullScreenWidth, RegistryValueKind.DWord);
                key.SetValue(HeightName, preferences.FullScreenHeight, RegistryValueKind.DWord);
                (preferences.FullScreenWidth, preferences.FullScreenHeight) = (0, 0);
                preferences.Save();
            }
            if (key.GetValue(WidthName) is not int width || key.GetValue(HeightName) is not int height) return;
            if (Choose((width, height), GameCameraPatch.ReadScreenModes(), preferences.ReplacesDirect3D) is not { } mode) return;
            key.SetValue(WidthName, mode.Width, RegistryValueKind.DWord);
            key.SetValue(HeightName, mode.Height, RegistryValueKind.DWord);
        }
        // The game then starts with its own setting, as before.
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }

    /// <summary>Whether the game has a saved resolution that can stay. It has none before its first start.</summary>
    public static bool IsSaved()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
            return key?.GetValue(WidthName) is int && key.GetValue(HeightName) is int && key.GetValue(DepthName) is 32;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException) { return false; }
    }

    /// <summary>Whether a match loads at this resolution.</summary>
    internal static bool Loads((int Width, int Height) mode, bool replacesDirect3D) =>
        replacesDirect3D || mode.Width * mode.Height <= LargestWidth * LargestHeight;

    /// <summary>Returns the largest usable replacement, or null when the saved resolution can stay.</summary>
    private static (int Width, int Height)? Choose((int Width, int Height) saved, IReadOnlyCollection<(int Width, int Height)> modes, bool replacesDirect3D)
    {
        if (modes.Count == 0 || Loads(saved, replacesDirect3D) && modes.Contains(saved)) return null;
        return modes.Where(mode => Loads(mode, replacesDirect3D) && mode.Width >= 800 && mode.Height >= 600 && mode.Width <= saved.Width && mode.Height <= saved.Height)
            .OrderByDescending(mode => mode.Width * mode.Height).Select(mode => ((int, int)?)mode).FirstOrDefault();
    }

    internal static void Verify()
    {
        (int, int)[] modes = [(800, 600), (1600, 1200), (1920, 1080), (1920, 1200), (2560, 1440)];
        if (Choose((1920, 1200), modes, false) != (1920, 1080) || Choose((2560, 1440), modes, false) != (1920, 1080) ||
            Choose((2560, 1440), modes, true) is not null || Choose((1600, 1200), modes, false) is not null ||
            Choose((1920, 1080), [(800, 600), (1600, 900)], true) != (1600, 900) || Choose((1920, 1200), [], false) is not null)
            throw new InvalidOperationException("Only a resolution that would end the game may be replaced.");
    }
}
