using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EDMWMapDesigner.Generation;

/// <summary>A game folder with a mod. Mod Studio created it as a copy, or the user already had it.</summary>
internal sealed record InstalledMod(string Folder, string Name, string Version, string Description, bool Created, bool Usable);

/// <summary>Tells whether two PCs use the same mod. Both texts are empty without a mod.</summary>
internal sealed record GameModIdentity(string Name, string CheckNumber)
{
    public static readonly GameModIdentity None = new("", "");

    /// <summary>The name for messages. It can come from another PC, so it is shortened and cleaned.</summary>
    public string DisplayName => string.IsNullOrEmpty(CheckNumber) ? "no mod" : $"\"{ModLibrary.Clean(Name, 64)}\" ({ModLibrary.Clean(CheckNumber, 16)})";
}

/// <summary>What the user is asked before a mod is added.</summary>
internal sealed record ModInstallPlan(string Archive, string GameFolder, string Target, string Name, string Version, string Description, long Bytes)
{
    /// <summary>The check number on the PC that shared the mod. The result here must have the same.</summary>
    public string? CheckNumber { get; init; }
    /// <summary>Whether the files are replaced in a copy that already exists.</summary>
    public bool Update { get; init; }
    public string InstalledVersion { get; init; } = "";
    public string InstalledCheckNumber { get; init; } = "";
}

/// <summary>
/// Keeps one copy of the game for each mod, so that the original game stays unchanged. Choosing a mod means choosing its
/// folder as the game folder; everything else in Mod Studio follows from that.
/// </summary>
internal sealed partial class ModLibrary(string stateFile, string fallbackFolder)
{
    private const string MarkerName = ".edmw-mod-studio-copy";
    private const int MaximumEntries = 20000;
    private const long MaximumUnpackedBytes = 4L * 1024 * 1024 * 1024;
    // A mod consists of game data. Programs in a ZIP would run with the rights of the user.
    private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".dll", ".com", ".scr", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".wsf", ".hta", ".msi", ".lnk", ".url", ".sys", ".ocx", ".asi", ".reg" };
    private static readonly string[] CivilizationStorage = [".edmw-civilization-packages", ".edmw-civilization-editor"];

    private sealed class Entry { public string Folder { get; set; } = ""; public string Name { get; set; } = ""; public bool Created { get; set; } }
    private sealed class State { public string? GameFolder { get; set; } public List<Entry> Mods { get; set; } = []; }

    public static ModLibrary Default { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EDMW Map Designer", "mods.json"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EDMW Mod Studio", "Mods"));

    /// <summary>The game without a mod, or null when it is not known.</summary>
    public string? GameFolder { get; private set; }

    /// <summary>
    /// Reads the list and takes over the folder that is selected now: as a mod when it contains one, otherwise as the
    /// original game.
    /// </summary>
    public IReadOnlyList<InstalledMod> Load(string? selectedFolder)
    {
        var state = Read();
        var before = JsonSerializer.Serialize(state);
        if (GameInstallationLocator.IsValid(selectedFolder))
        {
            var folder = Normalize(selectedFolder!);
            if (!GameMod.IsInstalled(folder)) state.GameFolder = folder;
            else if (!state.Mods.Any(mod => Same(mod.Folder, folder))) state.Mods.Add(new() { Folder = folder });
        }
        if (!IsOriginal(state.GameFolder))
            state.GameFolder = GameInstallationLocator.Locate(null) is { } located && IsOriginal(located) ? Normalize(located) : null;
        GameFolder = state.GameFolder;
        var mods = state.Mods.Select(Describe).ToArray();
        if (JsonSerializer.Serialize(state) != before) Write(state);
        return mods;
    }

    /// <summary>Adds a folder that already contains the game and a mod.</summary>
    public string AddFolder(string folder)
    {
        if (!GameInstallationLocator.IsValid(folder)) throw new InvalidDataException($"The folder does not contain {GameInstallationLocator.GameExecutableName}.");
        folder = Normalize(folder);
        if (!GameMod.IsInstalled(folder)) throw new InvalidDataException("The folder contains no mod. A mod needs the file Data\\edmw-mod.json.");
        GameMod.ReadInfo(folder);
        var state = Read();
        if (!state.Mods.Any(mod => Same(mod.Folder, folder))) state.Mods.Add(new() { Folder = folder });
        Write(state);
        return folder;
    }

    /// <summary>Checks a ZIP file without changing anything.</summary>
    public ModInstallPlan Prepare(string archivePath)
    {
        var game = RequireOriginal();
        RequireNoCivilizationEdits(game, "the original game");
        using var archive = ZipFile.OpenRead(archivePath);
        return PrepareNew(archivePath, game, ReadContent(archive));
    }

    private ModInstallPlan PrepareNew(string archivePath, string game, Dictionary<string, ZipArchiveEntry> files)
    {
        var info = GameMod.Check(ReadText(files[DefinitionName]), File.ReadAllBytes(Path.Combine(game, GameInstallationLocator.GameExecutableName)));
        if (Load(game).Any(mod => mod.Name.Equals(info.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"The mod \"{info.Name}\" is already in the list. Remove it before adding another version.");
        var bytes = FilesToCopy(game).Sum(file => file.Length) + files.Values.Sum(entry => entry.Length);
        return new(archivePath, game, ChooseTarget(game, info.Name), info.Name, info.Version, info.Description, bytes);
    }

    /// <summary>Copies the game and unpacks the mod into the copy. Nothing is left behind when this fails or is cancelled.</summary>
    public string Install(ModInstallPlan plan, IProgress<int>? progress = null, CancellationToken cancellationToken = default) =>
        Exclusive(() => InstallNew(plan, progress, cancellationToken));

    private string InstallNew(ModInstallPlan plan, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        if (plan.Update) throw new ArgumentException("The plan is an update.", nameof(plan));
        var target = Path.GetFullPath(plan.Target);
        if (Directory.Exists(target) || File.Exists(target)) throw new IOException($"The folder already exists: {target}");
        var parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        if (new DriveInfo(Path.GetPathRoot(target)!).AvailableFreeSpace < plan.Bytes + 64L * 1024 * 1024)
            throw new IOException($"There is not enough free space for the copy of the game. It needs {FormatSize(plan.Bytes)}.");
        var staging = Path.Combine(parent, ".edmw-new-" + Guid.NewGuid().ToString("N"));
        long done = 0;
        var shown = -1;
        void Copy(Stream source, string path, long limit)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // The mod replaces files of the copied game.
            using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[1024 * 1024];
            for (int count; (count = source.Read(buffer)) > 0;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((limit -= count) < 0) throw new InvalidDataException("A file changed while it was copied, or the ZIP file is damaged.");
                output.Write(buffer, 0, count);
                done += count;
                var percent = (int)Math.Min(100, done * 100 / Math.Max(1, plan.Bytes));
                if (percent != shown) progress?.Report(shown = percent);
            }
        }
        try
        {
            Directory.CreateDirectory(staging);
            foreach (var file in FilesToCopy(plan.GameFolder))
            {
                using var source = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                Copy(source, Path.Combine(staging, Path.GetRelativePath(plan.GameFolder, file.FullName)), file.Length);
            }
            Directory.CreateDirectory(Path.Combine(staging, "Data", "Saved Games"));
            using (var archive = ZipFile.OpenRead(plan.Archive))
            {
                var files = ReadContent(archive);
                foreach (var (name, entry) in files)
                {
                    using var source = entry.Open();
                    Copy(source, PathOf(staging, name), entry.Length);
                }
                WriteFileList(staging, files.Keys);
            }
            CheckResult(staging, plan.CheckNumber);
            File.WriteAllText(Path.Combine(staging, MarkerName), "EDMW Mod Studio created this copy of the game for a mod.");
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(staging, target);
        }
        catch
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            throw;
        }
        var state = Read();
        state.Mods.Add(new() { Folder = target, Name = plan.Name, Created = true });
        Write(state);
        return target;
    }

    /// <summary>Whether removing the mod also deletes its folder. Folders that the user made are only taken off the list.</summary>
    public bool DeletesFolder(InstalledMod mod) => mod.Created && File.Exists(Path.Combine(mod.Folder, MarkerName)) && !Same(mod.Folder, GameFolder);

    public void Remove(InstalledMod mod, Action<string> deleteFolder)
    {
        if (DeletesFolder(mod)) deleteFolder(mod.Folder);
        var state = Read();
        state.Mods.RemoveAll(entry => Same(entry.Folder, mod.Folder));
        Write(state);
    }

    public static void MoveToRecycleBin(string folder) => Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folder,
        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,
        Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);

    /// <summary>
    /// A number over the files of the mod that decide what happens in a match. Players with different numbers would go out
    /// of sync. Installed civilization edits change the same tables and therefore the number as well.
    /// </summary>
    public static GameModIdentity Identify(string? folder)
    {
        if (folder is null || !GameMod.IsInstalled(folder)) return GameModIdentity.None;
        var data = Path.Combine(folder, "Data");
        var files = new[] { "db", "units" }.Select(name => Path.Combine(data, name)).Where(Directory.Exists)
            .SelectMany(path => Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            .Where(path => !IsPresentation(Path.GetFileName(path)))
            .Append(Path.Combine(data, "edmw-mod.json"))
            .Select(path => (Path: path, Name: Path.GetRelativePath(data, path).Replace('\\', '/').ToLowerInvariant()))
            .OrderBy(file => file.Name, StringComparer.Ordinal);
        using var total = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files)
        {
            using var content = File.OpenRead(file.Path);
            total.AppendData(Encoding.UTF8.GetBytes(file.Name + "\n"));
            total.AppendData(SHA256.HashData(content));
        }
        var number = Convert.ToHexString(total.GetHashAndReset());
        return new(GameMod.ReadInfo(folder).Name, $"{number[..4]}-{number[4..8]}");
    }

    // Menus, music and sounds can differ between language versions without any effect on a match.
    private static bool IsPresentation(string name) => new[] { "dbui", "dbmusic", "dbsounds", "dbambientsounds", "dbmousepointer" }
        .Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    public static string FormatSize(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{Math.Max(1, bytes >> 20)} MB";

    public static bool Same(string? first, string? second) => first is not null && second is not null &&
        Normalize(first).Equals(Normalize(second), StringComparison.OrdinalIgnoreCase);

    internal static string Clean(string? text, int length)
    {
        var clean = new string((text ?? "").Select(letter => char.IsControl(letter) ? ' ' : letter).ToArray()).Trim();
        return clean.Length <= length ? clean : clean[..length];
    }

    private static InstalledMod Describe(Entry entry)
    {
        try
        {
            if (GameInstallationLocator.IsValid(entry.Folder) && GameMod.IsInstalled(entry.Folder))
            {
                var info = GameMod.ReadInfo(entry.Folder);
                entry.Name = info.Name;
                return new(entry.Folder, info.Name, info.Version, info.Description, entry.Created, true);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new(entry.Folder, NameOf(entry), "", error.Message, entry.Created, false);
        }
        return new(entry.Folder, NameOf(entry), "", "The folder of this mod is missing or no longer contains it.", entry.Created, false);
    }

    private static string NameOf(Entry entry) => entry.Name.Length > 0 ? entry.Name : Path.GetFileName(entry.Folder);

    private static bool IsOriginal(string? folder) => GameInstallationLocator.IsValid(folder) && !GameMod.IsInstalled(folder!);

    private static string Normalize(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    /// <summary>The files of the game for a new copy: without saved games, which do not fit a mod, logs, and files that Mod
    /// Studio places again by itself.</summary>
    private static List<FileInfo> FilesToCopy(string game)
    {
        var placed = GameCameraPreferences.Load().Placed;
        var result = new List<FileInfo>();
        void Add(DirectoryInfo folder, string relative)
        {
            if (folder.LinkTarget is not null) throw new InvalidDataException($"The game folder contains a link that cannot be copied: {folder.FullName}");
            foreach (var file in folder.EnumerateFiles())
                if (!(relative.Length == 0 && file.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase)) && !placed.ContainsKey(file.FullName))
                    result.Add(file);
            foreach (var child in folder.EnumerateDirectories())
            {
                var path = Path.Combine(relative, child.Name);
                if (relative.Length == 0 && (CivilizationStorage.Contains(child.Name, StringComparer.OrdinalIgnoreCase) ||
                        child.Name.Equals(GameTimingLog.FolderName, StringComparison.OrdinalIgnoreCase)) ||
                    path.Equals(Path.Combine("Data", "Saved Games"), StringComparison.OrdinalIgnoreCase)) continue;
                Add(child, path);
            }
        }
        Add(new DirectoryInfo(game), "");
        return result;
    }

    /// <summary>
    /// The files of a mod by their path in the game folder. The ZIP file may contain them in a folder of its own, and other
    /// files beside them, which are ignored.
    /// </summary>
    private static Dictionary<string, ZipArchiveEntry> ReadContent(ZipArchive archive)
    {
        if (archive.Entries.Count > MaximumEntries) throw new InvalidDataException("The ZIP file contains too many files.");
        const string definition = DefinitionName;
        var entries = archive.Entries.Select(entry => (Name: entry.FullName.Replace('\\', '/'), Entry: entry)).Where(item => !item.Name.EndsWith('/')).ToArray();
        var definitions = entries.Where(item => item.Name.Equals(definition, StringComparison.OrdinalIgnoreCase) ||
            item.Name.EndsWith("/" + definition, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (definitions.Length != 1) throw new InvalidDataException(definitions.Length == 0
            ? "The ZIP file contains no mod for Mod Studio. A mod needs the file Data\\edmw-mod.json." : "The ZIP file contains more than one mod.");
        var prefix = definitions[0].Name[..^definition.Length];
        var result = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var (full, entry) in entries)
        {
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var name = full[prefix.Length..];
            if (!name.StartsWith("Data/", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = name.Split('/');
            if (parts.Any(part => part.Length == 0 || part.Trim() != part || part.EndsWith('.') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                throw new InvalidDataException("The ZIP file contains an invalid path: " + Clean(name, 200));
            if (ProgramExtensions.Contains(Path.GetExtension(name))) throw new InvalidDataException("The ZIP file contains a program, which a mod must not have: " + Clean(name, 200));
            if (!result.TryAdd(name, entry)) throw new InvalidDataException("The ZIP file contains the same file twice: " + Clean(name, 200));
            if ((total += entry.Length) > MaximumUnpackedBytes) throw new InvalidDataException("The mod is too large.");
        }
        return result;
    }

    private static string ReadText(ZipArchiveEntry entry)
    {
        if (entry.Length > GameMod.MaximumFileSize) throw new InvalidDataException("The file of the mod is too large.");
        using var source = entry.Open();
        var content = new byte[entry.Length];
        source.ReadExactly(content);
        return new UTF8Encoding(false).GetString(content).TrimStart('\uFEFF');
    }

    /// <summary>A new folder with the name of the mod beside the game, or in the user profile when that place is write-protected.</summary>
    private string ChooseTarget(string game, string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var folder = new string(Clean(name, 60).Select(letter => invalid.Contains(letter) ? '_' : letter).ToArray()).TrimEnd('.', ' ');
        if (folder.Length == 0) folder = "Mod";
        var parent = Path.GetDirectoryName(game);
        if (parent is null || !IsWritable(parent)) parent = fallbackFolder;
        var target = Path.Combine(parent, folder);
        for (var number = 2; Directory.Exists(target) || File.Exists(target); number++) target = Path.Combine(parent, $"{folder} ({number})");
        return target;
    }

    private static bool IsWritable(string folder)
    {
        var test = Path.Combine(folder, ".edmw-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(test);
            Directory.Delete(test);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private State Read()
    {
        try
        {
            if (!File.Exists(stateFile)) return new();
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(stateFile)) ?? new();
            state.Mods = [.. (state.Mods ?? []).Where(mod => mod is not null && Path.IsPathFullyQualified(mod.Folder ?? ""))];
            foreach (var mod in state.Mods) mod.Name ??= "";
            return state;
        }
        catch (JsonException) { return new(); }
    }

    private void Write(State state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(stateFile)!);
        var temporary = stateFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(state));
            File.Move(temporary, stateFile, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static void Verify()
    {
        var root = Path.Combine(Path.GetTempPath(), "edmw-mods-" + Guid.NewGuid().ToString("N"));
        var game = Path.Combine(root, "Game");
        void Put(string path, string text)
        {
            path = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        try
        {
            var executable = Enumerable.Range(0, 64).Select(value => (byte)value).ToArray();
            Directory.CreateDirectory(game);
            File.WriteAllBytes(Path.Combine(game, GameInstallationLocator.GameExecutableName), executable);
            Put("Game/Data/db/dbobjects.dat", "original");
            Put("Game/Data/db/dbfamily.dat", "family");
            Put("Game/Data/Saved Games/old.ees", "save");
            Put("Game/0_Error.log", "log");
            File.SetAttributes(Path.Combine(game, "Data", "db", "dbobjects.dat"), FileAttributes.ReadOnly);
            string Definition(string name, string? file = null) => JsonSerializer.Serialize(new
            {
                version = 1, name, modVersion = "2.0", description = "Test mod", executable = file ?? Convert.ToHexString(SHA256.HashData(executable)),
                patches = new[] { new { offset = "10", bytes = "AA" } }
            });
            string Zip(string name, params (string Path, string Text)[] files)
            {
                var path = Path.Combine(root, name + ".zip");
                using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
                foreach (var file in files)
                {
                    using var writer = new StreamWriter(archive.CreateEntry(file.Path).Open());
                    writer.Write(file.Text);
                }
                return path;
            }
            var library = new ModLibrary(Path.Combine(root, "state", "mods.json"), Path.Combine(root, "fallback"));
            Require(library.Load(game).Count == 0 && Same(library.GameFolder, game), "The original game was not recognized.");

            var plan = library.Prepare(Zip("good", ("pack/Data/edmw-mod.json", Definition("My: Mod")), ("pack/Data/db/dbobjects.dat", "modded"),
                ("pack/Data/units/new.udf", "unit"), ("pack/tools/build.exe", "ignored"), ("other/readme.txt", "ignored")));
            Require(plan.Name == "My: Mod" && plan.Version == "2.0" && Path.GetFileName(plan.Target) == "My_ Mod", "The mod was not described correctly.");
            var folder = library.Install(plan);
            string Text(string path) => File.ReadAllText(Path.Combine(folder, path));
            Require(Text("Data/db/dbobjects.dat") == "modded" && Text("Data/db/dbfamily.dat") == "family" && Text("Data/units/new.udf") == "unit", "The mod was not unpacked into the copy.");
            Require(File.ReadAllText(Path.Combine(game, "Data", "db", "dbobjects.dat")) == "original" && !GameMod.IsInstalled(game), "The original game was changed.");
            Require(!File.Exists(Path.Combine(folder, "0_Error.log")) && !File.Exists(Path.Combine(folder, "Data", "Saved Games", "old.ees")) &&
                !Directory.Exists(Path.Combine(folder, "tools")), "Files that do not belong into the copy were copied.");
            var mod = library.Load(folder).Single();
            Require(mod is { Name: "My: Mod", Created: true, Usable: true } && Same(library.GameFolder, game), "Selecting a mod must keep the original game.");

            var identity = Identify(folder);
            Require(Identify(game) == GameModIdentity.None && identity == Identify(folder) && identity.CheckNumber.Length == 9, "The check number is not stable.");
            Put("own/Data/edmw-mod.json", Definition("My: Mod"));
            foreach (var name in new[] { "Data/db/dbobjects.dat", "Data/db/dbfamily.dat", "Data/units/new.udf" }) Put("own/" + name, Text(name));
            Put("own/Data/db/dbuiforms.dat", "another language");
            File.WriteAllBytes(Path.Combine(root, "own", GameInstallationLocator.GameExecutableName), executable);
            Require(Identify(Path.Combine(root, "own")) == identity, "The same mod in another folder must have the same check number.");
            Put("own/Data/db/dbfamily.dat", "changed");
            Require(Identify(Path.Combine(root, "own")) != identity, "Another table must change the check number.");

            var number = 0;
            void Refuse(string reason, params (string, string)[] files)
            {
                var path = Zip("bad" + number++, files);
                try { library.Prepare(path); }
                catch (Exception error) when (error is InvalidDataException or InvalidOperationException) { return; }
                throw new InvalidOperationException("Accepted although " + reason);
            }
            Refuse("the name is taken", ("Data/edmw-mod.json", Definition("my: mod")));
            Refuse("there is no mod", ("Data/db/dbobjects.dat", "x"));
            Refuse("there are two mods", ("a/Data/edmw-mod.json", Definition("A")), ("b/Data/edmw-mod.json", Definition("B")));
            Refuse("the executable differs", ("Data/edmw-mod.json", Definition("A", new string('0', 64))));
            Refuse("the path leaves the folder", ("Data/edmw-mod.json", Definition("A")), ("Data/../../evil.dat", "x"));
            Refuse("the path has a drive", ("Data/edmw-mod.json", Definition("A")), ("Data/C:/evil.dat", "x"));
            Refuse("it contains a program", ("Data/edmw-mod.json", Definition("A")), ("Data/evil.DLL", "x"));
            Refuse("a file is there twice", ("Data/edmw-mod.json", Definition("A")), ("Data/a.dat", "x"), ("data/A.dat", "y"));

            var second = library.Prepare(Zip("second", ("Data/edmw-mod.json", Definition("Second"))));
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                try { library.Install(second, null, cancelled.Token); throw new InvalidOperationException("The cancelled copy was finished."); }
                catch (OperationCanceledException) { }
            }
            Require(!Directory.Exists(second.Target) && Directory.GetDirectories(root, ".edmw-new-*").Length == 0, "A cancelled copy was left behind.");

            var own = library.AddFolder(Path.Combine(root, "own"));
            var deleted = new List<string>();
            library.Remove(library.Load(game).Single(item => Same(item.Folder, own)), deleted.Add);
            Require(deleted.Count == 0 && Directory.Exists(own), "A folder of the user must be kept.");
            library.Remove(library.Load(game).Single(), path => { deleted.Add(path); Directory.Delete(path, true); });
            Require(deleted.Count == 1 && Same(deleted[0], folder) && library.Load(game).Count == 0 && Directory.Exists(game), "The copy was not removed.");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(root, true);
            }
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
