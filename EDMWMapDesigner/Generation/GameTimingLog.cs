using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace EDMWMapDesigner.Generation;

/// <summary>
/// Records why a match lags: how long each PC needs for a simulation tick, how late it answers the host, and how much
/// processor time the game uses. It only reads the memory of the running game. The host knows the values of all players, everyone else only their own.
/// </summary>
internal static class GameTimingLog
{
    private const int SampleMilliseconds = 250;
    private const int SamplesPerLine = 4;
    private const int KeptFiles = 20;
    private const int MaximumPlayers = 16;
    private static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(2);

    // Addresses of the supported executable; the class pointers also confirm that it is this one.
    private const uint SessionPointer = 0x99FD8C;
    private const uint HostClass = 0x7ED080;
    private const uint ClientClass = 0x7EBA10;
    private const uint PlayerList = 0x99EE58;
    private const byte HostId = 0xFE;

    // The objects that own the two main threads, the offset of the thread in them, and the function the thread runs.
    private const uint SimulationPointer = 0x99FC98, SimulationThreadOffset = 0x34, SimulationFunction = 0x5C6132;
    private const uint GraphicsPointer = 0x99FC9C, GraphicsThreadOffset = 0x08, GraphicsFunction = 0x56540F;

    private static int _running;

    /// <summary>Reads memory of the game; returns null when the address is not readable.</summary>
    internal delegate byte[]? MemoryReader(uint address, int length);

    internal sealed record PlayerTiming(byte Id, uint Player, uint SimulationMilliseconds, uint AnswerMilliseconds, uint AverageAnswerMilliseconds);

    /// <summary>The values at one moment. Everything but the two own values is only known to the host.</summary>
    internal sealed record Sample(bool IsHost, uint OwnSimulationMilliseconds, uint OwnTickDistanceMilliseconds, byte State, uint SendInterval,
        byte TicksPerSecond, uint SlowSimulationCount, uint MissingAnswerState, ushort ReportedPlayers, IReadOnlyList<PlayerTiming> Players);

    /// <summary>Processor time used so far; null when a thread is not known.</summary>
    internal sealed record ProcessorTime(TimeSpan Elapsed, TimeSpan? Simulation, TimeSpan? Graphics, TimeSpan All);

    /// <summary>The folder for the files, inside the game folder.</summary>
    public const string FolderName = "DebugLog";

    /// <summary>Used when the game folder is write-protected, for example below Program Files.</summary>
    private static string FallbackFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EDMW Map Designer", "logs");

    /// <summary>Records the running game until it ends, if the setting is on. Never throws, because the game itself has already started.</summary>
    public static async Task WatchAsync()
    {
        if (!GameCameraPreferences.Load().TimingLog || Interlocked.Exchange(ref _running, 1) != 0) return;
        try
        {
            using var game = await FindGameAsync().ConfigureAwait(false);
            if (game is null) return;
            using var memory = new GameMemory(game.Id);
            await RecordAsync(game, memory).ConfigureAwait(false);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) { }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    private static async Task<Process?> FindGameAsync()
    {
        var name = Path.GetFileNameWithoutExtension(GameInstallationLocator.GameExecutableName);
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < StartLimit)
        {
            var processes = Process.GetProcessesByName(name);
            foreach (var other in processes.Skip(1)) other.Dispose();
            if (processes.Length > 0) return processes[0];
            await Task.Delay(SampleMilliseconds).ConfigureAwait(false);
        }
        return null;
    }

    private static async Task RecordAsync(Process game, GameMemory memory)
    {
        StreamWriter? writer = null;
        try
        {
            var pending = new List<Sample>(SamplesPerLine);
            var clock = Stopwatch.StartNew();
            var before = memory.ReadProcessorTime(clock.Elapsed);
            while (!game.HasExited)
            {
                // Without a match, no simulation runs and nothing is written.
                if (Read(memory.Read) is { } sample && (sample.OwnSimulationMilliseconds > 0 || sample.OwnTickDistanceMilliseconds > 0)) pending.Add(sample);
                if (pending.Count == SamplesPerLine)
                {
                    writer ??= CreateFile(Path.GetDirectoryName(game.MainModule?.FileName));
                    var now = memory.ReadProcessorTime(clock.Elapsed);
                    await writer.WriteLineAsync(Format(DateTime.Now, pending) + FormatProcessorTime(before, now)).ConfigureAwait(false);
                    before = now;
                    pending.Clear();
                }
                await Task.Delay(SampleMilliseconds).ConfigureAwait(false);
            }
        }
        finally { if (writer is not null) await writer.DisposeAsync().ConfigureAwait(false); }
    }

    private static StreamWriter CreateFile(string? gameFolder)
    {
        if (gameFolder is not null)
            try { return CreateFileIn(Path.Combine(gameFolder, FolderName)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return CreateFileIn(FallbackFolder);
    }

    private static StreamWriter CreateFileIn(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var old in new DirectoryInfo(folder).GetFiles("match-timing-*.csv").OrderByDescending(file => file.Name, StringComparer.Ordinal).Skip(KeptFiles - 1))
            try { old.Delete(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        var path = Path.Combine(folder, FormattableString.Invariant($"match-timing-{DateTime.Now:yyyy-MM-dd-HHmmss}.csv"));
        // Every line is written at once, so a crash of the game or of Mod Studio loses nothing.
        var writer = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
        writer.WriteLine(Header);
        return writer;
    }

    private const string Header = "time;role;reported players;own simulation ms;own tick distance ms;send interval ms;ticks per second;" +
        "slow simulation count;missing answer state;session state;players (simulation ms/last answer ms/average answer ms);" +
        "simulation thread CPU %;graphics thread CPU %;all threads CPU %";

    internal static string Format(DateTime time, IReadOnlyList<Sample> samples)
    {
        // The largest values of the line, so that a short peak is not lost; the player values are the latest ones.
        var last = samples[^1];
        var line = new StringBuilder(FormattableString.Invariant($"{time:HH:mm:ss};{(last.IsHost ? "host" : "client")};"));
        var reported = samples.Aggregate(0, (mask, sample) => mask | sample.ReportedPlayers);
        line.AppendJoin(' ', Enumerable.Range(0, 16).Where(bit => (reported & 1 << bit) != 0).Select(bit => bit + 1));
        line.Append(CultureInfo.InvariantCulture, $";{samples.Max(sample => sample.OwnSimulationMilliseconds)};{samples.Max(sample => sample.OwnTickDistanceMilliseconds)};");
        if (!last.IsHost) return line.Append(";;;;;").ToString();
        line.Append(CultureInfo.InvariantCulture, $"{samples.Max(sample => sample.SendInterval)};{samples.Min(sample => sample.TicksPerSecond)};");
        line.Append(CultureInfo.InvariantCulture, $"{samples.Max(sample => sample.SlowSimulationCount)};{samples.Max(sample => sample.MissingAnswerState)};{last.State};");
        return line.AppendJoin(" | ", last.Players.Select(player => FormattableString.Invariant(
            $"{(player.Player == 0 ? "?" : player.Player)}{(player.Id == HostId ? " host" : "")}: {player.SimulationMilliseconds}/{player.AnswerMilliseconds}/{player.AverageAnswerMilliseconds}"))).ToString();
    }

    /// <summary>The share of one processor core since the previous line; all threads together can exceed 100 %.</summary>
    internal static string FormatProcessorTime(ProcessorTime? before, ProcessorTime? now)
    {
        string Share(Func<ProcessorTime, TimeSpan?> value) =>
            before is not null && now is not null && now.Elapsed > before.Elapsed && value(now) - value(before) is { } used && used >= TimeSpan.Zero
                ? Math.Round(100 * used / (now.Elapsed - before.Elapsed)).ToString(CultureInfo.InvariantCulture) : "";
        return $";{Share(time => time.Simulation)};{Share(time => time.Graphics)};{Share(time => time.All)}";
    }

    /// <summary>The Windows ID of a thread of the game, or null when its object does not run the expected function.</summary>
    internal static uint? ReadThreadId(MemoryReader read, uint pointer, uint offset, uint function) =>
        ReadUInt32(read, pointer) is { } owner && owner != 0 && ReadUInt32(read, owner + offset) is { } thread && thread != 0 &&
        read(thread + 0x2C, 0x10) is { } data && UInt32(data, 0) == function && UInt32(data, 0x0C) is var id && id != 0 ? id : null;

    /// <summary>Reads the current values, or null without a network session or with another version of the game.</summary>
    internal static Sample? Read(MemoryReader read)
    {
        if (ReadUInt32(read, SessionPointer) is not { } session || session == 0 || read(session, 0x224) is not { } data) return null;
        var type = UInt32(data, 0);
        var simulation = UInt32(data, 0x14);
        var distance = UInt32(data, 0x18);
        if (type == ClientClass) return new(false, simulation, distance, 0, 0, 0, 0, 0, 0, []);
        if (type != HostClass) return null;
        var reported = read(session + 0x8F2, 2);
        return new(true, simulation, distance, data[0x190], UInt32(data, 0x1B4), data[0x217], UInt32(data, 0x1D8), UInt32(data, 0x1F0),
            reported is null ? (ushort)0 : BinaryPrimitives.ReadUInt16LittleEndian(reported), ReadPlayers(read, UInt32(data, 0x104)));
    }

    /// <summary>Walks the tree with the answers of each player: left, parent and right node, player ID, pointer to the values, end mark.</summary>
    private static List<PlayerTiming> ReadPlayers(MemoryReader read, uint answers)
    {
        var players = new List<PlayerTiming>();
        if (ReadUInt32(read, answers + 4) is not { } head || ReadUInt32(read, head + 4) is not { } root) return players;
        var open = new Stack<uint>([root]);
        // The game changes the tree while it is read, so the number of steps is limited.
        for (var step = 0; step < 4 * MaximumPlayers && open.TryPop(out var address); step++)
        {
            if (address == 0 || address == head || read(address, 0x18) is not { } node || node[0x15] != 0) continue;
            open.Push(UInt32(node, 8));
            open.Push(UInt32(node, 0));
            if (players.Count == MaximumPlayers || read(UInt32(node, 0x10), 0x36) is not { } values) continue;
            // Ten answer times form a ring; the pointer behind them marks the latest one.
            var latest = UInt32(values, 0x2C) - UInt32(node, 0x10);
            var answer = latest <= 0x24 && latest % 4 == 0 ? UInt32(values, (int)latest) : 0;
            players.Add(new(node[0x0C], PlayerNumber(read, node[0x0C]), BinaryPrimitives.ReadUInt16LittleEndian(values.AsSpan(0x34)), answer, UInt32(values, 0x28)));
        }
        return players;
    }

    /// <summary>The number of the player in the match, as used in the mask of reported players; 0 when unknown.</summary>
    private static uint PlayerNumber(MemoryReader read, byte id)
    {
        if (ReadUInt32(read, PlayerList + 0xD8) is not { } count) return 0;
        for (var index = 1u; index < Math.Min(count, MaximumPlayers + 1); index++)
            if (ReadUInt32(read, PlayerList + 0x80 + 4 * index) is { } player && read(player + 0x478, 9) is { } values && values[8] == id) return values[0];
        return 0;
    }

    private static uint? ReadUInt32(MemoryReader read, uint address) => read(address, 4) is { } data ? UInt32(data, 0) : null;

    private static uint UInt32(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));

    internal static void Verify()
    {
        var gameFolder = Directory.CreateTempSubdirectory("edmw-timing-");
        try
        {
            CreateFile(gameFolder.FullName).Dispose();
            if (Directory.GetFiles(Path.Combine(gameFolder.FullName, FolderName), "match-timing-*.csv").Length != 1)
                throw new InvalidOperationException("The timing file was not created in the game folder.");
        }
        finally { gameFolder.Delete(true); }
        var memory = new Dictionary<uint, byte>();
        void Write(uint address, uint value) { for (var index = 0; index < 4; index++) memory[address + (uint)index] = (byte)(value >> 8 * index); }
        void Area(uint address, int length) { for (var index = 0u; index < length; index++) memory.TryAdd(address + index, 0); }
        byte[]? ReadMemory(uint address, int length)
        {
            var data = new byte[length];
            for (var index = 0; index < length; index++)
                if (!memory.TryGetValue(address + (uint)index, out data[index])) return null;
            return data;
        }
        const uint session = 0x1000, answers = 0x3000, head = 0x4000, first = 0x4100, second = 0x4200;
        if (Read(ReadMemory) is not null) throw new InvalidOperationException("Timing values were read without a game.");
        Write(SessionPointer, session);
        foreach (var (offset, value) in new (uint, uint)[]
                 { (0, HostClass), (0x14, 9), (0x18, 20), (0x104, answers), (0x190, 3), (0x1B4, 475), (0x1D8, 4), (0x1F0, 2), (0x214, 33u << 24), (0x8F2, 2) })
            Write(session + offset, value);
        Area(session, 0x224);
        Write(answers + 4, head);
        foreach (var (offset, value) in new (uint, uint)[] { (0, first), (4, first), (8, second), (0x14, 0x100) }) Write(head + offset, value);
        foreach (var (node, id, values, right) in new[] { (first, (byte)3, 0x5000u, second), (second, HostId, 0x6000u, head) })
        {
            foreach (var (offset, value) in new (uint, uint)[] { (0, head), (4, head), (8, right), (0x0C, id), (0x10, values), (0x14, 0) }) Write(node + offset, value);
            Write(values + 8, 70);
            Write(values + 0x28, 60);
            Write(values + 0x2C, values + 8);
            Write(values + 0x34, id == 3 ? 21u : 9u);
            Area(values, 0x38);
        }
        Write(PlayerList + 0xD8, 3);
        foreach (var (index, player, id) in new[] { (1u, 0x7000u, HostId), (2u, 0x8000u, (byte)3) })
        {
            Write(PlayerList + 0x80 + 4 * index, player);
            Area(player + 0x478, 9);
            memory[player + 0x478] = (byte)index;
            memory[player + 0x480] = id;
        }
        var host = Read(ReadMemory) ?? throw new InvalidOperationException("The timing values of the host were not read.");
        var line = Format(new DateTime(2026, 1, 1, 20, 15, 30), [host with { SendInterval = 2250, ReportedPlayers = 0 }, host]);
        if (line != "20:15:30;host;2;9;20;2250;33;4;2;3;2: 21/70/60 | 1 host: 9/70/60")
            throw new InvalidOperationException("The timing values of the host were read incorrectly: " + line);
        var processorTime = FormatProcessorTime(new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), null, TimeSpan.FromSeconds(3)),
            new(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1.25), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(4.5)));
        if (processorTime != ";25;;150" || FormatProcessorTime(null, null) != ";;;")
            throw new InvalidOperationException("The processor time was calculated incorrectly: " + processorTime);
        Write(SimulationPointer, 0x9000);
        Write(0x9000 + SimulationThreadOffset, 0x9100);
        Area(0x9100, 0x3C);
        Write(0x9100 + 0x38, 1234);
        if (ReadThreadId(ReadMemory, SimulationPointer, SimulationThreadOffset, SimulationFunction) is not null)
            throw new InvalidOperationException("A thread with another function was accepted.");
        Write(0x9100 + 0x2C, SimulationFunction);
        if (ReadThreadId(ReadMemory, SimulationPointer, SimulationThreadOffset, SimulationFunction) != 1234 ||
            ReadThreadId(ReadMemory, GraphicsPointer, GraphicsThreadOffset, GraphicsFunction) is not null)
            throw new InvalidOperationException("The threads of the game were read incorrectly.");
        using (var own = new GameMemory(Environment.ProcessId))
            if (own.ReadThreadTime(GetCurrentThreadId()) is null || own.ReadProcessorTime(TimeSpan.Zero) is not { All.Ticks: > 0 })
                throw new InvalidOperationException("The processor time could not be read.");
        if ((line + processorTime).Count(character => character == ';') != Header.Count(character => character == ';'))
            throw new InvalidOperationException("The timing columns must match their header.");
        // A damaged tree that points to itself must not stop the recording.
        Write(first, first);
        if (Read(ReadMemory) is not { Players.Count: <= MaximumPlayers }) throw new InvalidOperationException("A changing player list must be read safely.");
        Write(session, ClientClass);
        var client = Read(ReadMemory) ?? throw new InvalidOperationException("The own timing values were not read.");
        line = Format(new DateTime(2026, 1, 1, 20, 15, 30), [client]);
        if (line != "20:15:30;client;;9;20;;;;;;") throw new InvalidOperationException("The own timing values were read incorrectly: " + line);
        Write(session, 0x123456);
        if (Read(ReadMemory) is not null) throw new InvalidOperationException("Timing values of an unknown game version were accepted.");
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private sealed class GameMemory : IDisposable
    {
        private const uint VirtualMemoryRead = 0x10;
        private const uint QueryLimitedProcess = 0x1000;
        private const uint QueryLimitedThread = 0x800;
        private readonly nint _process;

        public GameMemory(int processId)
        {
            _process = OpenProcess(VirtualMemoryRead | QueryLimitedProcess, false, (uint)processId);
            if (_process == 0) throw new System.ComponentModel.Win32Exception();
        }

        public byte[]? Read(uint address, int length)
        {
            var data = new byte[length];
            return ReadProcessMemory(_process, (nint)address, data, (nuint)length, out var count) && count == (nuint)length ? data : null;
        }

        public ProcessorTime? ReadProcessorTime(TimeSpan elapsed) => GetProcessTimes(_process, out _, out _, out var kernel, out var user)
            ? new(elapsed, ReadThreadTime(ReadThreadId(Read, SimulationPointer, SimulationThreadOffset, SimulationFunction)),
                ReadThreadTime(ReadThreadId(Read, GraphicsPointer, GraphicsThreadOffset, GraphicsFunction)), TimeSpan.FromTicks(kernel + user))
            : null;

        public TimeSpan? ReadThreadTime(uint? id)
        {
            if (id is null) return null;
            var thread = OpenThread(QueryLimitedThread, false, id.Value);
            if (thread == 0) return null;
            try { return GetThreadTimes(thread, out _, out _, out var kernel, out var user) ? TimeSpan.FromTicks(kernel + user) : null; }
            finally { _ = CloseHandle(thread); }
        }

        public void Dispose() => _ = CloseHandle(_process);

        [DllImport("kernel32.dll")]
        private static extern nint OpenThread(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint thread);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetThreadTimes(nint thread, out long created, out long ended, out long kernel, out long user);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessTimes(nint process, out long created, out long ended, out long kernel, out long user);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadProcessMemory(nint process, nint address, [Out] byte[] buffer, nuint size, out nuint count);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(nint handle);
    }
}
