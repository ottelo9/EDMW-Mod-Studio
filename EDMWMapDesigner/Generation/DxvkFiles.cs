using System.Security.Cryptography;

namespace EDMWMapDesigner.Generation;

/// <summary>
/// Places the bundled DXVK libraries in the game folder, or removes them again. The game loads them
/// instead of the Direct3D 8 of Windows. Only files that Mod Studio placed and that are unchanged are replaced or deleted.
/// </summary>
internal static class DxvkFiles
{
    private const string ResourcePrefix = "EDMWMapDesigner.Native.DXVK.";
    private static readonly string[] Names = ["d3d8.dll", "d3d9.dll"];

    /// <summary>Makes the game folder match the preference and saves what was placed there.</summary>
    public static void Apply(GameCameraPreferences preferences, string? gamePath)
    {
        if (!preferences.Dxvk && preferences.DxvkPlaced.Count == 0) return;
        if (preferences.Dxvk && !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "vulkan-1.dll")))
            throw new InvalidOperationException("DXVK needs a graphics driver with 32-bit Vulkan support. Update the driver or turn off DXVK in Settings.");
        try { Synchronize(preferences.Dxvk ? gamePath : null, preferences.DxvkPlaced, Names.ToDictionary(name => name, ReadResource), preferences.Save); }
        catch (UnauthorizedAccessException error)
        {
            throw new InvalidOperationException("The DXVK files in the game folder could not be changed. Close the game, or start Mod Studio as administrator.", error);
        }
        catch (IOException error)
        {
            throw new InvalidOperationException("The DXVK files in the game folder could not be changed. Close the game and try again.", error);
        }
    }

    /// <param name="folder">The folder that should contain the files, or null to only remove them.</param>
    /// <param name="placed">Full path and SHA-256 of every file Mod Studio placed.</param>
    private static void Synchronize(string? folder, Dictionary<string, string> placed, Dictionary<string, byte[]> files, Action save)
    {
        var wanted = folder is null ? [] : files.ToDictionary(file => Path.GetFullPath(Path.Combine(folder, file.Key)), file => file.Value,
            StringComparer.OrdinalIgnoreCase);
        // Check everything first, so that a conflict never leaves only one of the files behind.
        var missing = new List<string>();
        foreach (var (path, content) in wanted)
        {
            var current = HashFile(path);
            if (current == Hash(content)) continue;
            if (current is not null && current != placed.GetValueOrDefault(path))
                throw new InvalidOperationException($"The game folder already contains another {Path.GetFileName(path)}. " +
                    "Remove it first, or turn off DXVK in Settings.");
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
        using var source = typeof(DxvkFiles).Assembly.GetManifestResourceStream(ResourcePrefix + name)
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
        foreach (var name in Names)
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
            void Run(string? folder, Dictionary<string, byte[]> content) => Synchronize(folder, placed, content, () => { });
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
            var refused = false;
            try { Run(second, newer); }
            catch (InvalidOperationException) { refused = true; }
            Require(refused && Read(second, "d3d8.dll") is null && Read(second, "d3d9.dll") is [9], "A foreign file must block the installation completely.");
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
