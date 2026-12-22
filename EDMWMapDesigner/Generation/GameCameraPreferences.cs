using System.Text.Json;

namespace EDMWMapDesigner.Generation;

/// <summary>The optional camera and resolution changes applied to games started from Mod Studio.</summary>
internal sealed class GameCameraPreferences
{
    public const int MinimumZoom = 11;
    public const int MaximumZoom = 45;
    public const int DefaultZoom = 30;
    public const int MinimumView = 27;
    public const int MaximumView = 90;
    public const int DefaultView = 50;

    public bool Enabled { get; set; }
    /// <summary>Camera distance; the unmodified game uses about 10.5.</summary>
    public int Zoom { get; set; } = DefaultZoom;
    /// <summary>Rear clipping distance; the unmodified game uses about 26.3.</summary>
    public int View { get; set; } = DefaultView;
    /// <summary>Lists resolutions other than 4:3 in the game's video options.</summary>
    public bool Widescreen { get; set; }
    /// <summary>Runs the game through the bundled DXVK, see <see cref="DxvkFiles"/>.</summary>
    public bool Dxvk { get; set; }
    /// <summary>Full path and SHA-256 of the DXVK files that Mod Studio placed.</summary>
    public Dictionary<string, string> DxvkPlaced { get; set; } = [];

    public static GameCameraPreferences Load()
    {
        try
        {
            if (!File.Exists(PreferencePath)) return new();
            var data = File.ReadAllText(PreferencePath);
            if (data.Length > 4096) return new();
            var settings = JsonSerializer.Deserialize<GameCameraPreferences>(data) ?? new();
            settings.DxvkPlaced ??= [];
            settings.Zoom = Math.Clamp(settings.Zoom, MinimumZoom, MaximumZoom);
            settings.View = Math.Clamp(settings.View, MinimumView, MaximumView);
            return settings;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save()
    {
        var path = PreferencePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string PreferencePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EDMW Map Designer", "game-camera.json");
}
