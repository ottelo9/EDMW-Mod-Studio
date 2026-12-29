using System.IO.Compression;
using System.Text.Json;
using EDMWMapDesigner.Civilizations;

namespace EDMWMapDesigner.Generation;

/// <summary>A mod on its way to another PC: a ZIP file with only the files of the mod, not the game.</summary>
internal sealed record ModSharePackage(string Name, string Version, string CheckNumber, byte[] Archive);

/// <summary>Sends mods to other PCs, and replaces the files of an installed mod with those of another version.</summary>
internal sealed partial class ModLibrary
{
    internal const int MaximumShareBytes = 256 * 1024 * 1024;
    private const string FileListName = ".edmw-mod-files.json";
    private const string ShareInfoName = "edmw-share.json";
    private const string DefinitionName = "Data/edmw-mod.json";
    private int _changing;

    private sealed record ShareInfo(string? CheckNumber);

    /// <summary>Packs the files of a mod. They are found by comparing its folder with the original game.</summary>
    public ModSharePackage CreateShare(string folder)
    {
        RequireNoCivilizationEdits(folder, "the copy of the mod");
        var game = RequireOriginal();
        var info = GameMod.ReadInfo(folder);
        var number = Identify(folder).CheckNumber;
        using var content = new MemoryStream();
        using (var archive = new ZipArchive(content, ZipArchiveMode.Create, true))
        {
            using (var writer = new StreamWriter(archive.CreateEntry(ShareInfoName).Open())) writer.Write(JsonSerializer.Serialize(new ShareInfo(number)));
            foreach (var name in FilesOfMod(folder, game))
            {
                using (var source = new FileStream(PathOf(folder, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var target = archive.CreateEntry(name, CompressionLevel.Fastest).Open()) source.CopyTo(target);
                if (content.Length > MaximumShareBytes)
                    throw new InvalidDataException($"The mod is larger than {FormatSize(MaximumShareBytes)} and cannot be shared over LAN. Use a ZIP file instead.");
            }
        }
        // The same checks as on the other PC, so that a problem shows up here.
        return DecodeShare(content.ToArray());
    }

    public static ModSharePackage DecodeShare(byte[] bytes)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read);
        var info = GameMod.Describe(ReadText(ReadContent(archive)[DefinitionName]));
        ShareInfo? share = null;
        try { if (archive.GetEntry(ShareInfoName) is { } entry) share = JsonSerializer.Deserialize<ShareInfo>(ReadText(entry)); }
        catch (JsonException) { }
        if (string.IsNullOrEmpty(share?.CheckNumber)) throw new InvalidDataException("The shared mod has no check number.");
        return new(info.Name, info.Version, Clean(share.CheckNumber, 16), bytes);
    }

    /// <summary>
    /// Checks a mod from another PC, saved as a ZIP file, without changing anything. A mod with the same name is updated,
    /// preferably the one in use; otherwise the mod is added with a new copy of the game.
    /// </summary>
    public ModInstallPlan PrepareShare(string archivePath, string checkNumber, string? selectedFolder)
    {
        var mods = Load(selectedFolder);
        var game = RequireOriginal();
        RequireNoCivilizationEdits(game, "the original game");
        using var archive = ZipFile.OpenRead(archivePath);
        var files = ReadContent(archive);
        var text = ReadText(files[DefinitionName]);
        var name = GameMod.Describe(text).Name;
        var installed = mods.Where(mod => mod.Usable && mod.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(mod => Same(mod.Folder, selectedFolder)).FirstOrDefault();
        if (installed is null) return PrepareNew(archivePath, game, files) with { CheckNumber = checkNumber };
        RequireNoCivilizationEdits(installed.Folder, "the copy of the mod");
        var info = GameMod.Check(text, File.ReadAllBytes(Path.Combine(installed.Folder, GameInstallationLocator.GameExecutableName)));
        return new(archivePath, game, installed.Folder, info.Name, info.Version, info.Description, files.Values.Sum(entry => entry.Length))
        {
            CheckNumber = checkNumber, Update = true, InstalledVersion = installed.Version, InstalledCheckNumber = Identify(installed.Folder).CheckNumber
        };
    }

    /// <summary>
    /// Replaces the files of an installed mod. Files that the new version no longer has are removed, or taken from the
    /// original game. Saved games and maps of the user stay. After an error, the previous files are put back.
    /// </summary>
    public void Update(ModInstallPlan plan) => Exclusive(() =>
    {
        if (!plan.Update || plan.CheckNumber is null) throw new ArgumentException("The plan is not an update.", nameof(plan));
        var folder = Path.GetFullPath(plan.Target);
        if (new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace < plan.Bytes + 64L * 1024 * 1024)
            throw new IOException($"There is not enough free space for the update. It needs {FormatSize(plan.Bytes)}.");
        var work = Path.Combine(folder, ".edmw-update-" + Guid.NewGuid().ToString("N"));
        var (fresh, previous) = (Path.Combine(work, "new"), Path.Combine(work, "old"));
        var saved = new List<string>();
        var placed = new List<string>();
        var restored = true;
        try
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var archive = ZipFile.OpenRead(plan.Archive))
                foreach (var (name, entry) in ReadContent(archive))
                {
                    using var source = entry.Open();
                    Extract(source, PathOf(fresh, name), entry.Length);
                    names.Add(name);
                }
            var obsolete = FilesOfMod(folder, plan.GameFolder, onlyKnown: true).Where(name => !names.Contains(name)).ToArray();
            foreach (var name in obsolete)
                if (File.Exists(PathOf(plan.GameFolder, name)))
                {
                    using var source = new FileStream(PathOf(plan.GameFolder, name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    Extract(source, PathOf(fresh, name), source.Length);
                }
            WriteFileList(fresh, names);
            foreach (var name in names.Concat(obsolete).Append(FileListName))
            {
                if (File.Exists(PathOf(folder, name)))
                {
                    MoveFile(PathOf(folder, name), PathOf(previous, name));
                    saved.Add(name);
                }
                if (!File.Exists(PathOf(fresh, name))) continue;
                MoveFile(PathOf(fresh, name), PathOf(folder, name));
                placed.Add(name);
            }
            CheckResult(folder, plan.CheckNumber);
        }
        catch
        {
            // Without this, a file that cannot be put back would be deleted together with the work folder.
            restored = false;
            foreach (var name in placed) DeleteFile(PathOf(folder, name));
            foreach (var name in saved) MoveFile(PathOf(previous, name), PathOf(folder, name));
            restored = true;
            throw;
        }
        finally
        {
            if (restored) try { DeleteFolder(work); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return true;
    });

    /// <summary>
    /// The paths of the files that belong to a mod. Mod Studio keeps a list for the mods that it added. Without a list, all
    /// files that differ from the original game belong to the mod.
    /// </summary>
    /// <param name="onlyKnown">Leaves out files that may be from the user, such as maps, when there is no list.</param>
    private static List<string> FilesOfMod(string folder, string game, bool onlyKnown = false)
    {
        var known = ReadFileList(folder);
        var data = Path.Combine(folder, "Data");
        var result = new List<string>();
        foreach (var path in Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories))
        {
            var name = "Data/" + Path.GetRelativePath(data, path).Replace('\\', '/');
            if (name.StartsWith("Data/Saved Games/", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.Equals(DefinitionName, StringComparison.OrdinalIgnoreCase) || known?.Contains(name) == true ||
                ((known is null && !onlyKnown) || DecidesMatch(name)) && Differs(path, PathOf(game, name))) result.Add(name);
        }
        return result;
    }

    // The files that Identify looks at.
    private static bool DecidesMatch(string name) => (name.StartsWith("Data/db/", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Data/units/", StringComparison.OrdinalIgnoreCase)) && !IsPresentation(Path.GetFileName(name));

    private static bool Differs(string first, string second)
    {
        if (!File.Exists(second) || new FileInfo(first).Length != new FileInfo(second).Length) return true;
        using var left = new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var right = new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var (one, two) = (new byte[256 * 1024], new byte[256 * 1024]);
        while (true)
        {
            var count = left.ReadAtLeast(one, one.Length, false);
            if (count != right.ReadAtLeast(two, two.Length, false) || !one.AsSpan(0, count).SequenceEqual(two.AsSpan(0, count))) return true;
            if (count < one.Length) return false;
        }
    }

    private static HashSet<string>? ReadFileList(string folder)
    {
        var path = Path.Combine(folder, FileListName);
        try
        {
            return File.Exists(path) && JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)) is { } names
                ? new(names.Where(name => name is not null), StringComparer.OrdinalIgnoreCase) : null;
        }
        catch (JsonException) { return null; }
    }

    private static void WriteFileList(string folder, IEnumerable<string> names) =>
        File.WriteAllText(Path.Combine(folder, FileListName), JsonSerializer.Serialize(names.ToArray()));

    /// <summary>Makes sure that the mod can start and equals the one on the other PC.</summary>
    private static void CheckResult(string folder, string? checkNumber)
    {
        GameMod.Load(folder, File.ReadAllBytes(Path.Combine(folder, GameInstallationLocator.GameExecutableName)));
        if (checkNumber is null) return;
        var number = Identify(folder).CheckNumber;
        if (number != checkNumber)
            throw new InvalidDataException($"The mod would have the check number {number} here instead of {checkNumber}. The game on this PC is probably another version. Nothing was changed.");
    }

    private string RequireOriginal() => IsOriginal(GameFolder) ? GameFolder!
        : throw new InvalidOperationException("Choose the folder of the original game in Settings first. Mod Studio needs it for mods.");

    private static void RequireNoCivilizationEdits(string folder, string place)
    {
        if (CivilizationPackageManager.ReadInstalled(folder).Count > 0)
            throw new InvalidOperationException($"Civilization edits are installed in {place}. They change the same tables as a mod.\n\n" +
                "Uninstall them first, and install them again afterwards.");
    }

    // Two changes at the same time could lose an entry of the list.
    private T Exclusive<T>(Func<T> change)
    {
        if (Interlocked.Exchange(ref _changing, 1) != 0) throw new InvalidOperationException("Mod Studio is already adding or updating a mod. Try again when it has finished.");
        try { return change(); }
        finally { Volatile.Write(ref _changing, 0); }
    }

    private static string PathOf(string folder, string name) => Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar));

    private static void Extract(Stream source, string path, long limit)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[256 * 1024];
        for (int count; (count = source.Read(buffer)) > 0;)
        {
            if ((limit -= count) < 0) throw new InvalidDataException("The shared mod is damaged.");
            output.Write(buffer, 0, count);
        }
    }

    private static void MoveFile(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(source, target);
    }

    private static void DeleteFile(string path)
    {
        if (!File.Exists(path)) return;
        File.SetAttributes(path, FileAttributes.Normal);
        File.Delete(path);
    }

    private static void DeleteFolder(string folder)
    {
        if (!Directory.Exists(folder)) return;
        // Files of the original installation can be write-protected.
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, true);
    }

    internal static void VerifySharing()
    {
        var root = Path.Combine(Path.GetTempPath(), "edmw-share-" + Guid.NewGuid().ToString("N"));
        var executable = Enumerable.Range(0, 64).Select(value => (byte)value).ToArray();
        void Put(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
            File.WriteAllText(Path.Combine(root, path), text);
        }
        string Text(string path) => File.ReadAllText(Path.Combine(root, path));
        string Definition(string version) => JsonSerializer.Serialize(new
        {
            version = 1, name = "Shared", modVersion = version, executable = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(executable)),
            patches = new[] { new { offset = "10", bytes = "AA" } }
        });
        void Game(string folder)
        {
            Put(folder + "/Data/db/dbobjects.dat", "original");
            Put(folder + "/Data/db/dbfamily.dat", "family");
            Put(folder + "/Data/textures/a.sst", "picture");
            File.WriteAllBytes(Path.Combine(root, folder, GameInstallationLocator.GameExecutableName), executable);
        }
        try
        {
            // The PC that sends has a folder made by hand, without a list of files.
            Game("a/Game");
            Game("a/Mod");
            Put("a/Mod/Data/edmw-mod.json", Definition("1.0"));
            Put("a/Mod/Data/db/dbobjects.dat", "modded 1");
            Put("a/Mod/Data/units/old.udf", "unit");
            Put("a/Mod/Data/textures/a.sst", "PICTURE");
            Put("a/Mod/Data/Saved Games/a.ees", "save");
            var sender = new ModLibrary(Path.Combine(root, "a", "mods.json"), Path.Combine(root, "a"));
            sender.Load(Path.Combine(root, "a", "Game"));
            ModSharePackage Share() => DecodeShare(sender.CreateShare(Path.Combine(root, "a", "Mod")).Archive);
            var first = Share();
            using (var archive = new ZipArchive(new MemoryStream(first.Archive)))
                Require(archive.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal).SequenceEqual(
                    ["Data/db/dbobjects.dat", "Data/edmw-mod.json", "Data/textures/a.sst", "Data/units/old.udf", ShareInfoName]), "Only the files of the mod must be shared.");

            Game("b/Game");
            var game = Path.Combine(root, "b", "Game");
            var receiver = new ModLibrary(Path.Combine(root, "b", "mods.json"), Path.Combine(root, "b"));
            ModInstallPlan Plan(ModSharePackage package, string? selected = null)
            {
                var path = Path.Combine(root, "received.zip");
                File.WriteAllBytes(path, package.Archive);
                return receiver.PrepareShare(path, package.CheckNumber, selected ?? game);
            }
            var plan = Plan(first);
            Require(!plan.Update && plan.Version == "1.0", "A new mod must be added.");
            var folder = receiver.Install(plan);
            Require(Identify(folder).CheckNumber == first.CheckNumber && Plan(first) is { Update: true } same && same.InstalledCheckNumber == first.CheckNumber, "The shared mod differs.");

            Put("b/Game - Shared/Data/Saved Games/mine.ees", "mine");
            Put("b/Game - Shared/Data/maps/mine.map", "mine");
            Put("a/Mod/Data/edmw-mod.json", Definition("1.1"));
            Put("a/Mod/Data/db/dbobjects.dat", "original");
            Put("a/Mod/Data/db/dbfamily.dat", "changed family");
            Put("a/Mod/Data/units/new.udf", "new unit");
            Put("a/Mod/Data/textures/a.sst", "picture");
            File.Delete(Path.Combine(root, "a/Mod/Data/units/old.udf"));
            File.SetAttributes(Path.Combine(folder, "Data", "db", "dbobjects.dat"), FileAttributes.ReadOnly);
            var second = Share();

            string[] State() => [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(path => path + "=" + File.ReadAllText(path))];
            var before = State();
            var update = Plan(second);
            Require(update is { Update: true, InstalledVersion: "1.0", Version: "1.1" } && Same(update.Target, folder), "The installed mod was not found.");
            try { receiver.Update(update with { CheckNumber = "0000-0000" }); throw new InvalidOperationException("A wrong check number was accepted."); }
            catch (InvalidDataException) { }
            Require(State().SequenceEqual(before), "The previous files were not restored.");
            receiver.Update(update);
            Require(Identify(folder).CheckNumber == second.CheckNumber && !Directory.EnumerateDirectories(folder, ".edmw-update-*").Any(), "The update is not complete.");
            Require(Text("b/Game - Shared/Data/db/dbobjects.dat") == "original" && Text("b/Game - Shared/Data/textures/a.sst") == "picture" &&
                !File.Exists(Path.Combine(folder, "Data", "units", "old.udf")), "Files of the previous version were left behind.");
            Require(Text("b/Game - Shared/Data/Saved Games/mine.ees") == "mine" && Text("b/Game - Shared/Data/maps/mine.map") == "mine" &&
                Text("b/Game/Data/db/dbfamily.dat") == "family", "Files of the user were changed.");
            Require(receiver.Load(game).Single().Version == "1.1", "The list shows the previous version.");

            // A mod that was received can be passed on, without the maps of the user.
            using (var archive = new ZipArchive(new MemoryStream(receiver.CreateShare(folder).Archive)))
                Require(archive.GetEntry("Data/maps/mine.map") is null && archive.GetEntry("Data/units/new.udf") is not null, "The wrong files are passed on.");

            // A folder made by hand is updated as well.
            File.Delete(Path.Combine(folder, FileListName));
            Put("b/Game - Shared/Data/units/left.udf", "left");
            receiver.Update(Plan(second, folder));
            Require(!File.Exists(Path.Combine(folder, "Data", "units", "left.udf")) && Text("b/Game - Shared/Data/maps/mine.map") == "mine", "A folder without a list was not updated correctly.");

            VerifyTransfer(second);
        }
        finally { DeleteFolder(root); }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        static void VerifyTransfer(ModSharePackage package)
        {
            ModLanOffer? received = null;
            using var receiver = new ModLanTransfer((offer, _) =>
            {
                received = offer;
                return Task.FromResult(new CivilizationLanDecision(CivilizationLanStatus.Installed));
            }, "Receiver", 0, 0, System.Net.IPAddress.Loopback);
            receiver.Start();
            using var sender = new ModLanTransfer((_, _) => Task.FromResult(new CivilizationLanDecision(CivilizationLanStatus.Denied)), "Sender");
            var result = Task.Run(() => sender.SendAsync(package, new("Receiver", "127.0.0.1", receiver.Port))).GetAwaiter().GetResult();
            Require(result.Status == CivilizationLanStatus.Installed && received is not null && received.Package.CheckNumber == package.CheckNumber &&
                received.Package.Archive.AsSpan().SequenceEqual(package.Archive), "The mod was not transferred: " + result.Message);
        }
    }
}
