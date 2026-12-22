using System.Text.Json;
using System.Text.Json.Serialization;

namespace EDMWMapDesigner.Generation;

/// <summary>The optional camera, resolution and intro changes applied to games started from Mod Studio.</summary>
internal sealed class GameCameraPreferences
{
    public const int MinimumZoom = 11;
    public const int MaximumZoom = 45;
    public const int DefaultZoom = 30;
    public const float StockZoom = 10.54f;
    private const float StockView = 26.29f;
    private const float DefaultView = 50;

    public bool Enabled { get; set; }
    /// <summary>Largest camera distance; the unmodified game uses about 10.5.</summary>
    public int Zoom { get; set; } = DefaultZoom;
    /// <summary>
    /// Rear clipping distance, derived from the zoom: a line through the original values and the tested pair 30 and 50,
    /// then in proportion. At 16:9 and the flattest camera angle, the top of the screen needs 1.54 times the zoom.
    /// </summary>
    [JsonIgnore]
    public float View => MathF.Round(Math.Max(
        StockView + (Zoom - StockZoom) * (DefaultView - StockView) / (DefaultZoom - StockZoom),
        Zoom * DefaultView / DefaultZoom), 1);
    /// <summary>Lists resolutions other than 4:3 in the game's video options.</summary>
    public bool Widescreen { get; set; }
    /// <summary>Starts the game without the company videos.</summary>
    public bool SkipIntros { get; set; }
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
