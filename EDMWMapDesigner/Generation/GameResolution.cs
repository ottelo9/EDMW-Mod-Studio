using Microsoft.Win32;

namespace EDMWMapDesigner.Generation;

/// <summary>
/// Corrects a saved game resolution that would end the game. EDMW opens it without any check: it aborts when the main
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

    public static void Apply(GameCameraPreferences preferences)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
            if (key?.GetValue(WidthName) is not int width || key.GetValue(HeightName) is not int height || key.GetValue("Game Bit Depth") is not 32) return;
            if (Choose((width, height), GameCameraPatch.ReadScreenModes(), preferences.ReplacesDirect3D) is not { } mode) return;
            key.SetValue(WidthName, mode.Width, RegistryValueKind.DWord);
            key.SetValue(HeightName, mode.Height, RegistryValueKind.DWord);
        }
        // The game then starts with its own setting, as before.
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }

    /// <summary>Returns the largest usable replacement, or null when the saved resolution can stay.</summary>
    private static (int Width, int Height)? Choose((int Width, int Height) saved, IReadOnlyCollection<(int Width, int Height)> modes, bool replacesDirect3D)
    {
        bool Loads((int Width, int Height) mode) => replacesDirect3D || mode.Width * mode.Height <= LargestWidth * LargestHeight;
        if (modes.Count == 0 || Loads(saved) && modes.Contains(saved)) return null;
        return modes.Where(mode => Loads(mode) && mode.Width >= 800 && mode.Height >= 600 && mode.Width <= saved.Width && mode.Height <= saved.Height)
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
