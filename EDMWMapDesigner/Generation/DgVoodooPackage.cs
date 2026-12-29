using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using EDMWMapDesigner.Networking;

namespace EDMWMapDesigner.Generation;

/// <summary>
/// Downloads the official dgVoodoo2 package and prepares its files for the game. It is not bundled: its license allows
/// unmodified files in a game or mod, but not in launchers for general use.
/// </summary>
internal static class DgVoodooPackage
{
    public const string LibraryName = "d3d8.dll";
    public const string ConfigurationName = "dgVoodoo.conf";
    // For an update, change the version and size here and all three checksums.
    private static readonly AppRelease Release = new(new Version(2, 87, 8),
        new Uri("https://github.com/dege-diosg/dgVoodoo2/releases/download/v2.87.8/dgVoodoo2_87_8.zip"), 9492099,
        "8F711A0CADD8D9B74A5092C2CC2805A07C5ACE9940D5ACD5E2EAF8007C979B9F");
    private static readonly (string Entry, string Name, string Sha256)[] Parts =
    [
        ("MS/x86/D3D8.dll", LibraryName, "B146E52AB045CE870174CA888A14C3E40B43CF3C7F3C4321737066B63DB5FF93"),
        ("dgVoodoo.conf", ConfigurationName, "45CC0EB8E6ED4F067ACA1B2E4AC1268DFBD164BBBD06D264C53E8A60642C4DBF")
    ];

    public static string Description => $"dgVoodoo2 {Release.Version} ({Release.Size / 1e6:0} MB)";

    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EDMW Mod Studio", "dgVoodoo2", Release.Version.ToString());

    public static bool IsDownloaded => Parts.All(part => Read(part.Name, part.Sha256) is not null);

    public static async Task DownloadAsync(IProgress<int> progress, CancellationToken cancellationToken)
    {
        using var client = AppUpdater.CreateClient();
        client.Timeout = Timeout.InfiniteTimeSpan;
        using var response = await client.GetAsync(Release.Download, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var package = new MemoryStream();
        await AppUpdater.CopyVerifiedAsync(source, package, Release, progress, cancellationToken).ConfigureAwait(false);
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        Directory.CreateDirectory(Folder);
        foreach (var part in Parts)
        {
            var entry = archive.GetEntry(part.Entry) ?? throw new InvalidDataException("The dgVoodoo2 package is incomplete.");
            await using var content = entry.Open();
            await using var target = new FileStream(Path.Combine(Folder, part.Name), FileMode.Create, FileAccess.Write, FileShare.None);
            await content.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
        }
        if (!IsDownloaded) throw new InvalidDataException("The dgVoodoo2 files do not match their checksums.");
    }

    /// <summary>The files for the game folder, or null when the package has not been downloaded.</summary>
    public static Dictionary<string, byte[]>? CreateFiles(bool windowMode)
    {
        var contents = Parts.Select(part => Read(part.Name, part.Sha256)).ToArray();
        if (contents is not [{ } library, { } configuration]) return null;
        return new() { [LibraryName] = library, [ConfigurationName] = Encoding.Latin1.GetBytes(Configure(Encoding.Latin1.GetString(configuration), windowMode)) };
    }

    private static string Configure(string configuration, bool windowMode)
    {
        (string Name, string Value)[] settings =
        [
            // Tested on a laptop with Intel and NVIDIA graphics, where the first adapter is the faster one.
            ("Adapters", "1"),
            ("FullScreenMode", windowMode ? "false" : "true"),
            // In full screen, the game would otherwise choose a small window. In window mode, it decides on its own.
            ("AppControlledScreenMode", windowMode ? "true" : "false"),
            // A borderless window. Real full screen was unreliable on that laptop: the picture was missing until Alt+Tab.
            ("FullscreenAttributes", "fake"),
            ("WindowedAttributes", windowMode ? "" : "borderless, fullscreensize"),
            ("CenterAppWindow", "true"),
            // In window mode, Mod Studio keeps the mouse inside, but lets it reach the title bar.
            ("CaptureMouse", windowMode ? "false" : "true"),
            ("VRAM", "512"),
            ("dgVoodooWatermark", "false")
        ];
        foreach (var (name, value) in settings)
        {
            var line = new Regex($@"^({name}[ \t]*=)[^\r\n]*", RegexOptions.Multiline | RegexOptions.CultureInvariant);
            if (line.Count(configuration) != 1) throw new InvalidDataException($"The dgVoodoo2 configuration has no single {name} setting.");
            configuration = line.Replace(configuration, match => $"{match.Groups[1].Value} {value}");
        }
        return configuration;
    }

    private static byte[]? Read(string name, string sha256)
    {
        try
        {
            var content = File.ReadAllBytes(Path.Combine(Folder, name));
            return Convert.ToHexString(SHA256.HashData(content)) == sha256 ? content : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static void Verify()
    {
        const string stock = "Adapters = all\r\nFullScreenMode = true\r\nCaptureMouse = true\r\nCenterAppWindow = false\r\nWindowedAttributes = \r\nFullscreenAttributes = \r\n" +
            "OnboardRAM = 8\r\nVRAM = 256\r\nAppControlledScreenMode = true\r\ndgVoodooWatermark = true\r\n";
        const string common = "OnboardRAM = 8\r\nVRAM = 512\r\nAppControlledScreenMode = false\r\ndgVoodooWatermark = false\r\n";
        if (Configure(stock, false) != "Adapters = 1\r\nFullScreenMode = true\r\nCaptureMouse = true\r\nCenterAppWindow = true\r\nWindowedAttributes = borderless, fullscreensize\r\nFullscreenAttributes = fake\r\n" + common ||
            Configure(stock, true) != "Adapters = 1\r\nFullScreenMode = false\r\nCaptureMouse = false\r\nCenterAppWindow = true\r\nWindowedAttributes = \r\nFullscreenAttributes = fake\r\n" +
            common.Replace("AppControlledScreenMode = false", "AppControlledScreenMode = true"))
            throw new InvalidOperationException("The dgVoodoo2 configuration was not prepared for the game.");
    }
}
