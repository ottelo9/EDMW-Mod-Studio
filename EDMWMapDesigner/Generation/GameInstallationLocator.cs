using System.Text;
using Microsoft.Win32;

namespace EDMWMapDesigner.Generation;

public static class GameInstallationLocator
{
    public const string GameExecutableName = "Empires_DMW.exe";

    public static bool IsValid(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            return File.Exists(Path.Combine(Path.GetFullPath(path), GameExecutableName));
        }
        catch
        {
            return false;
        }
    }

    public static string? Locate(string? selectedPath)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(selectedPath)) candidates.Add(selectedPath);
        var gamePath = ReadRegistry(@"HKEY_CURRENT_USER\Software\SSSI\Empires", "Install Directory");
        if (gamePath is not null && Path.IsPathFullyQualified(gamePath)) candidates.Add(gamePath);
        if (ReadRegistry(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\GOG.com\Games\1669042393", "path") is { } gogPath)
            candidates.Add(gogPath);
        if (gamePath is not null) candidates.AddRange(OnFixedDrives(gamePath));
        candidates.AddRange([
            @"C:\GAMES\EMPIRES DAWN OF THE MODERN WORLD",
            @"C:\GOG Games\Empires - Dawn of the Modern World",
            @"C:\Program Files (x86)\Steam\steamapps\common\Empires Dawn of the Modern World"
        ]);

        foreach (var candidate in candidates)
        {
            try
            {
                var resolved = Path.GetFullPath(candidate);
                if (IsValid(resolved)) return resolved;
            }
            catch
            {
                // Ignore malformed discovery candidates and continue.
            }
        }
        return null;
    }

    /// <summary>
    /// The game stores its folder without a drive letter. Windows would resolve that against the
    /// drive Mod Studio was started from, so every local drive is tried instead.
    /// </summary>
    internal static IEnumerable<string> OnFixedDrives(string path)
    {
        if (Path.IsPathFullyQualified(path) || !Path.IsPathRooted(path) || path.Contains(':')) return [];
        try
        {
            return DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed)
                .Select(drive => Path.Combine(drive.Name, path.TrimStart('\\', '/'))).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string? ReadRegistry(string key, string name)
    {
        try { return Registry.GetValue(key, name, null) is string value && !string.IsNullOrWhiteSpace(value) ? value : null; }
        // Registry discovery is optional because the user can select a folder.
        catch { return null; }
    }

    public static string? LoadSelectedPath()
    {
        try
        {
            var settingsPath = SettingsPath();
            if (!File.Exists(settingsPath)) return null;
            var selectedPath = File.ReadAllText(settingsPath, Encoding.UTF8).Trim();
            return string.IsNullOrWhiteSpace(selectedPath)
                ? null
                : Path.GetFullPath(selectedPath);
        }
        catch
        {
            return null;
        }
    }

    public static void SaveSelectedPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var resolved = Path.GetFullPath(path);
        if (!IsValid(resolved))
            throw new InvalidDataException(
                $"The selected folder does not contain {GameExecutableName}.");
        var settingsPath = SettingsPath();
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        File.WriteAllText(settingsPath, resolved, new UTF8Encoding(false));
    }

    private static string SettingsPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EDMW Map Designer", "game-install-path.txt");
}
