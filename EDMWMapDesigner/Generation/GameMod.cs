using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace EDMWMapDesigner.Generation;

/// <summary>
/// Reads the code changes of a mod from its file in the game folder. They are made only in the memory of the game, at
/// every start from Mod Studio. The content belongs to the mod; Mod Studio only checks that it fits the game.
/// All players of a match need the same mod, because the game runs in step on all PCs.
/// </summary>
internal static class GameMod
{
    /// <summary>
    /// Mod Studio adds this to the StringTableID of the original map. The game has no text for the result, so the lobby
    /// shows the name of the map, and a mod can still tell the template.
    /// </summary>
    public const int MapTypeOffset = 100;
    private const int FormatVersion = 1;
    internal const int MaximumFileSize = 1024 * 1024;
    // The native launchers read up to 9600 changes; see LaunchPatches.h. Mod Studio needs some of them itself.
    private const int MaximumPatches = 8000;

    // File offset and address relative to the image are the same in the supported executable.
    private sealed record Change(string? Offset, string? Bytes);
    private sealed record Definition(int Version, string? Name, string? Executable, Change[]? Patches, string? ModVersion = null, string? Description = null);

    /// <summary>What the mod says about itself. Version and description are optional.</summary>
    internal sealed record Info(string Name, string Version, string Description);

    private static string FileOf(string gameFolder) => Path.Combine(gameFolder, "Data", "edmw-mod.json");

    public static bool IsInstalled(string gameFolder) => File.Exists(FileOf(gameFolder));

    /// <summary>The changes of the installed mod, or none. A mod that cannot be used is an error: starting without its
    /// changes would put this PC out of sync with the others.</summary>
    public static IReadOnlyList<GameMemoryPatch> Load(string gameFolder, byte[] executable)
    {
        var file = new FileInfo(FileOf(gameFolder));
        if (!file.Exists) return [];
        if (file.Length > MaximumFileSize) throw new InvalidDataException("The file of the installed mod is too large.");
        return Read(File.ReadAllText(file.FullName), executable);
    }

    public static Info ReadInfo(string gameFolder)
    {
        var file = new FileInfo(FileOf(gameFolder));
        if (file.Length > MaximumFileSize) throw new InvalidDataException("The file of the installed mod is too large.");
        return InfoOf(Parse(File.ReadAllText(file.FullName)));
    }

    /// <summary>What a mod says about itself, without checking its changes.</summary>
    public static Info Describe(string text) => InfoOf(Parse(text));

    /// <summary>Checks that the mod can be used with this executable.</summary>
    public static Info Check(string text, byte[] executable)
    {
        Read(text, executable);
        return InfoOf(Parse(text));
    }

    private static Info InfoOf(Definition mod) =>
        new(ModLibrary.Clean(mod.Name, 64), ModLibrary.Clean(mod.ModVersion, 24), ModLibrary.Clean(mod.Description, 400));

    private static Definition Parse(string text)
    {
        Definition? mod;
        try { mod = JsonSerializer.Deserialize<Definition>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException exception) { throw new InvalidDataException("The file of the installed mod is damaged.", exception); }
        if (mod?.Patches is null || string.IsNullOrWhiteSpace(mod.Name)) throw new InvalidDataException("The file of the installed mod is damaged.");
        return mod;
    }

    private static IReadOnlyList<GameMemoryPatch> Read(string text, byte[] executable)
    {
        var mod = Parse(text);
        if (mod.Version != FormatVersion) throw new InvalidDataException($"The mod \"{mod.Name}\" needs another version of Mod Studio.");
        if (!string.Equals(mod.Executable, Convert.ToHexString(SHA256.HashData(executable)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The mod \"{mod.Name}\" does not support this EDMW executable.");
        var patches = new SortedDictionary<int, GameMemoryPatch>();
        foreach (var change in mod.Patches!)
        {
            byte[] bytes;
            try { bytes = Convert.FromHexString(change?.Bytes ?? ""); }
            catch (FormatException) { bytes = []; }
            if (bytes.Length == 0 || !int.TryParse(change!.Offset, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var offset) ||
                offset < 0 || offset > executable.Length - bytes.Length - sizeof(uint))
                throw new InvalidDataException($"The mod \"{mod.Name}\" contains an invalid change.");
            // The game is changed in steps of four bytes; the last one is filled up with the original code.
            for (var index = 0; index < bytes.Length; index += sizeof(uint))
            {
                var original = executable.AsSpan(offset + index, sizeof(uint));
                var value = original.ToArray();
                bytes.AsSpan(index, Math.Min(sizeof(uint), bytes.Length - index)).CopyTo(value);
                if (Enumerable.Range(offset + index - 3, 7).Any(patches.ContainsKey))
                    throw new InvalidDataException($"The mod \"{mod.Name}\" changes the same place twice.");
                patches.Add(offset + index, new((uint)(offset + index), BinaryPrimitives.ReadUInt32BigEndian(original), BinaryPrimitives.ReadUInt32BigEndian(value)));
            }
        }
        if (patches.Count > MaximumPatches) throw new InvalidDataException($"The mod \"{mod.Name}\" contains too many changes.");
        return [.. patches.Values];
    }

    internal static void Verify()
    {
        var executable = Enumerable.Range(0, 64).Select(value => (byte)value).ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(executable));
        string Text(string patches, int version = 1, string? file = null) =>
            $$"""{"version":{{version}},"name":"Test","executable":"{{file ?? hash}}","patches":[{{patches}}]}""";
        const string valid = """{"offset":"000010","bytes":"AABBCCDDEE"}""";
        if (!Read(Text(valid), executable).SequenceEqual([new(0x10, 0x10111213, 0xAABBCCDD), new(0x14, 0x14151617, 0xEE151617)]))
            throw new InvalidOperationException("The changes of a mod were not read correctly.");
        var large = new byte[(MaximumPatches + 2) * sizeof(uint)];
        string Long(int patches) => Text($$"""{"offset":"0","bytes":"{{new string('A', patches * 8)}}"}""", 1, Convert.ToHexString(SHA256.HashData(large)));
        if (Read(Long(MaximumPatches), large).Count != MaximumPatches) throw new InvalidOperationException("A large mod was not read completely.");
        try { Read(Long(MaximumPatches + 1), large); throw new InvalidOperationException("A mod with too many changes was accepted."); }
        catch (InvalidDataException) { }
        foreach (var text in new[]
        {
            "{", "{}", "null", Text(valid, 2), Text(valid, 1, new string('0', 64)), Text("null"),
            Text("""{"offset":"10","bytes":"A"}"""), Text("""{"offset":"10","bytes":""}"""), Text("""{"offset":"-1","bytes":"AA"}"""),
            Text("""{"offset":"3D","bytes":"AABBCC"}"""), Text("""{"offset":"FFFFFFFF","bytes":"AA"}"""), Text(valid + "," + """{"offset":"16","bytes":"AA"}""")
        })
        {
            try { Read(text, executable); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException("An invalid mod was accepted: " + text);
        }
    }
}
