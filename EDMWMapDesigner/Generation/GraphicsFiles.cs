using System.Security.Cryptography;

namespace EDMWMapDesigner.Generation;

/// <summary>
/// Places the bundled DXVK or the downloaded dgVoodoo2 in the game folder, or removes them again. The game loads them
/// instead of the Direct3D 8 of Windows. Only files that Mod Studio placed and that are unchanged are replaced or deleted.
/// </summary>
internal static class GraphicsFiles
{
    private const string ResourcePrefix = "EDMWMapDesigner.Native.DXVK.";
    private static readonly string[] DxvkNames = ["d3d8.dll", "d3d9.dll"];

    /// <summary>
    /// Makes the game folder match the preference and saves what was placed there. When the graphics card does not
    /// support DXVK, the files are removed and the game uses the Direct3D 8 of Windows.
    /// </summary>
    public static void Apply(GameCameraPreferences preferences, string? gamePath)
    {
        if (!preferences.ReplacesDirect3D && preferences.Placed.Count == 0) return;
        Dictionary<string, byte[]> files = [];
        if (preferences.DgVoodoo)
            files = DgVoodooPackage.CreateFiles(preferences.WindowMode) ??
                throw new InvalidOperationException("The downloaded dgVoodoo2 files are missing. Turn dgVoodoo2 off and on again in Settings to download them.");
        else if (preferences.UsesDxvk) files = DxvkNames.ToDictionary(name => name, ReadResource);
        // A copied game folder can contain the bundled DXVK without a record of it. dgVoodoo2 may replace that file.
        var known = preferences.DgVoodoo ? DxvkNames.Select(name => Hash(ReadResource(name))).ToArray() : [];
        try { Synchronize(files.Count > 0 ? gamePath : null, preferences.Placed, files, known, preferences.Save); }
        catch (UnauthorizedAccessException error)
        {
            throw new InvalidOperationException("The graphics files in the game folder could not be changed. Close the game, or start Mod Studio as administrator.", error);
        }
        catch (IOException error)
        {
            throw new InvalidOperationException("The graphics files in the game folder could not be changed. Close the game and try again.", error);
        }
    }

    /// <param name="folder">The folder that should contain the files, or null to only remove them.</param>
    /// <param name="placed">Full path and SHA-256 of every file Mod Studio placed.</param>
    /// <param name="known">SHA-256 of files that may be replaced although they were not recorded.</param>
    private static void Synchronize(string? folder, Dictionary<string, string> placed, Dictionary<string, byte[]> files, string[] known, Action save)
    {
        var wanted = folder is null ? [] : files.ToDictionary(file => Path.GetFullPath(Path.Combine(folder, file.Key)), file => file.Value,
            StringComparer.OrdinalIgnoreCase);
        // Check everything first, so that a conflict never leaves only one of the files behind.
        var missing = new List<string>();
        foreach (var (path, content) in wanted)
        {
            var current = HashFile(path);
            if (current == Hash(content)) continue;
            if (current is not null && current != placed.GetValueOrDefault(path) && !known.Contains(current))
                throw new InvalidOperationException($"The game folder already contains another {Path.GetFileName(path)}. " +
                    "Remove it first, or turn off DXVK and dgVoodoo2 in Settings.");
            missing.Add(path);
        }
        foreach (var path in placed.Keys.Where(path => !wanted.ContainsKey(path)).ToArray())
        {
            if (HashFile(path) == placed[path]) File.Delete(path);
            placed.Remove(path);
            save();
        }
        foreach (var path in missing)
        {
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, wanted[path]);
                File.Move(temporary, path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            placed[path] = Hash(wanted[path]);
            save();
        }
    }

    private static byte[] ReadResource(string name)
    {
        using var source = typeof(GraphicsFiles).Assembly.GetManifestResourceStream(ResourcePrefix + name)
            ?? throw new InvalidOperationException("DXVK was not bundled in this build.");
        using var content = new MemoryStream();
        source.CopyTo(content);
        return content.ToArray();
    }

    private static string Hash(byte[] content) => Convert.ToHexString(SHA256.HashData(content));

    private static string? HashFile(string path)
    {
        if (!File.Exists(path)) return null;
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    internal static void Verify()
    {
        foreach (var name in DxvkNames)
        {
            var library = ReadResource(name);
            var header = library.Length > 0x40 ? BitConverter.ToInt32(library, 0x3C) : 0;
            Require(library.Length > header + 6 && library[0] == 'M' && library[1] == 'Z' && BitConverter.ToUInt16(library, header + 4) == 0x14C,
                $"The bundled {name} is not a 32-bit Windows library.");
        }

        var root = Path.Combine(Path.GetTempPath(), "edmw-dxvk-" + Guid.NewGuid().ToString("N"));
        var first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
        try
        {
            var files = new Dictionary<string, byte[]> { ["d3d8.dll"] = [1], ["d3d9.dll"] = [2] };
            var newer = new Dictionary<string, byte[]> { ["d3d8.dll"] = [3], ["d3d9.dll"] = [4] };
            var placed = new Dictionary<string, string>();
            void Run(string? folder, Dictionary<string, byte[]> content) => Synchronize(folder, placed, content, [], () => { });
            byte[]? Read(string folder, string name) => File.Exists(Path.Combine(folder, name)) ? File.ReadAllBytes(Path.Combine(folder, name)) : null;

            Run(first, files);
            Require(Read(first, "d3d8.dll") is [1] && Read(first, "d3d9.dll") is [2] && placed.Count == 2, "DXVK was not placed.");
            Run(first, newer);
            Require(Read(first, "d3d8.dll") is [3] && Read(first, "d3d9.dll") is [4], "An older bundled DXVK was not updated.");
            Run(second, newer);
            Require(Read(first, "d3d8.dll") is null && Read(second, "d3d8.dll") is [3] && placed.Count == 2, "DXVK did not follow the game folder.");
            File.WriteAllBytes(Path.Combine(second, "d3d9.dll"), [9]);
            Run(null, newer);
            Require(Read(second, "d3d8.dll") is null && Read(second, "d3d9.dll") is [9] && placed.Count == 0, "A changed file must be kept.");
            // Changing between DXVK and dgVoodoo2 leaves nothing of the other one behind.
            Run(first, files);
            Run(first, new() { ["d3d8.dll"] = [5], ["dgVoodoo.conf"] = [6] });
            Require(Read(first, "d3d8.dll") is [5] && Read(first, "dgVoodoo.conf") is [6] && Read(first, "d3d9.dll") is null && placed.Count == 2,
                "dgVoodoo2 did not replace DXVK.");
            Run(null, []);
            Require(Directory.GetFiles(first).Length == 0 && placed.Count == 0, "dgVoodoo2 was not removed.");
            var refused = false;
            try { Run(second, newer); }
            catch (InvalidOperationException) { refused = true; }
            Require(refused && Read(second, "d3d8.dll") is null && Read(second, "d3d9.dll") is [9], "A foreign file must block the installation completely.");
            File.WriteAllBytes(Path.Combine(first, "d3d8.dll"), [3]);
            Synchronize(first, placed, new() { ["d3d8.dll"] = [5] }, [Hash([3])], () => { });
            Require(Read(first, "d3d8.dll") is [5], "An unrecorded bundled DXVK must not block dgVoodoo2.");
            Run(null, []);
            // An identical DXVK that the user installed is used, but never removed.
            File.WriteAllBytes(Path.Combine(first, "d3d8.dll"), [3]);
            File.WriteAllBytes(Path.Combine(first, "d3d9.dll"), [4]);
            Run(first, newer);
            Run(null, newer);
            Require(Read(first, "d3d8.dll") is [3] && Read(first, "d3d9.dll") is [4], "The user's own DXVK must be kept.");
        }
        finally { Directory.Delete(root, true); }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
