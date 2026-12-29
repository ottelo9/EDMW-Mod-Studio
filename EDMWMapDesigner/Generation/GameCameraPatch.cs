using System.Buffers.Binary;
using System.ComponentModel;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace EDMWMapDesigner.Generation;

internal readonly record struct GameMemoryPatch(uint Rva, uint Expected, uint Value);

/// <summary>
/// Changes the camera constants and resolution limits of a newly started game in memory. Empires_DMW.exe is only read,
/// so its checksum stays valid for civilization installation, runtime effects and internet play.
/// The constants were located by j-frei's EmpiresDMWZoomChanger.
/// </summary>
internal static class GameCameraPatch
{
    // Must match TakeLaunchPatches in native/Common/LaunchPatches.h.
    private const string EnvironmentVariable = "EDMW_STUDIO_PATCHES";
    // Windows allows 32767 characters for a variable, and a patch takes 27. More patches go into EDMW_STUDIO_PATCHES_2 and so on.
    private const int PatchesPerVariable = 1200;
    private const int MaximumVariables = 8;
    private const string TurnOffHint = " Turn off Custom camera, Widescreen resolutions and Skip intros in Settings to start the game without them.";
    private const float StockSoundDistance = 35f;
    private const float SoundFadeStart = 27f / 35f;

    // Constants directly in front of the camera and sound-distance values.
    private static readonly byte[] CameraPrefix =
        [0x00, 0x00, 0xAA, 0x42, 0x83, 0xC0, 0x2A, 0x3F, 0x00, 0x00, 0xB4, 0x42, 0x00, 0x00, 0xC8, 0x41, 0x00, 0x00, 0xB4, 0x42];
    private static readonly byte[] SoundPrefix =
        [0x00, 0x00, 0xC0, 0x3F, 0x8F, 0xC2, 0xB5, 0x3F, 0x0A, 0xD7, 0xA3, 0x3B, 0x0A, 0xD7, 0xA3, 0xBB, 0x00, 0x00, 0x80, 0x3F];

    // The 2020 EmpiresDMWZoomChanger appends code that multiplies the camera distance by a float stored
    // between these two parts. It must be neutral, or both zooms would be combined.
    private static readonly byte[] LegacyScalePrefix = [0xD8, 0xCB, 0x50, 0xB8];
    private static readonly byte[] LegacyScaleSuffix =
        [0x50, 0xD9, 0x04, 0x24, 0xDE, 0xC9, 0x58, 0x58, 0xD8, 0xC1, 0xDD, 0xDB];

    // Code in front of the options menu's 4:3 check, color depth and largest width checks.
    private static readonly byte[] AspectCheckPrefix = [0xDA, 0x75, 0xF0, 0xD8, 0x1D, 0x70, 0x61, 0x7E, 0x00, 0xDF, 0xE0, 0x9E];
    private static readonly byte[] WidthLimitPrefix =
        [0x81, 0xFA, 0x20, 0x03, 0x00, 0x00, 0x0F, 0x82, 0xC1, 0x00, 0x00, 0x00, 0x81, 0xFA];
    private static readonly byte[] HeightLimitPrefix =
        [0x81, 0xF9, 0x58, 0x02, 0x00, 0x00, 0x0F, 0x82, 0xA6, 0x00, 0x00, 0x00, 0x81, 0xF9];
    private static readonly byte[] ColorDepthPrefix = [0x8B, 0x75, 0xE4, 0x83, 0xFE, 0x10];
    private static readonly byte[] VideoMemoryPrefix = [0x0F, 0x84, 0x87, 0x00, 0x00, 0x00, 0x80, 0x7D, 0xFB, 0x00];
    // Code in front of the bottom edge of the button and panel frames.
    private static readonly byte[] BottomEdgePrefix = [0x8B, 0xCE, 0xE8, 0x6B, 0x0A, 0x00, 0x00, 0xD9, 0x46, 0x24];
    // Code in front of the check whether the list of intro videos is empty.
    private static readonly byte[] IntroPrefix = [0x8D, 0x45, 0xA8, 0x89, 0x45, 0xE0, 0x8B, 0x45, 0xA0, 0x3B, 0xC8, 0x89, 0x4D, 0xE4];
    // Code in front of the jump to the code that selects a new resolution after a change of the graphics card.
    private static readonly byte[] DetectionPrefix = [0x39, 0x45, 0x80, 0x75, 0x08, 0x6A, 0x10, 0x59, 0x39, 0x4D, 0x88];
    // Code in front of the height and width of the loading screen: push 480, push 640.
    private static readonly byte[] LoadingScreenPrefix = [0x6A, 0x01, 0x5B, 0x53, 0xFF, 0x35, 0x08, 0xEA, 0x99, 0x00, 0x68];
    // The game's routine that reads keyboard and mouse once per frame, from the keyboard call to the check of the mouse.
    private static readonly byte[] InputRefresh =
    [
        0xA1, 0x14, 0x37, 0x7E, 0x00, 0x56, 0x8B, 0xF1, 0x8B, 0x08, 0x8B, 0x01, 0xFF, 0x50, 0x0C, 0xA1, 0xC4, 0xFC, 0x99, 0x00, 0x8B, 0x88, 0x94, 0x00,
        0x00, 0x00, 0xFF, 0x15, 0x64, 0x48, 0x7E, 0x00, 0xA1, 0x14, 0x3B, 0x7E, 0x00, 0x8B, 0x08, 0x80, 0x79, 0x08, 0x00, 0x75, 0x13
    ];
    private const int KeyboardCall = 10;
    private const int MouseCheck = 39;
    // Resumes a suspended keyboard while the game is active, then reads it as before.
    private static readonly byte[] KeyboardRetry =
    [
        0x80, 0x7E, 0x6E, 0x00,       // cmp byte [esi+6Eh], 0: the game was deactivated
        0x75, 0x0D,                   // jne read
        0x80, 0x79, 0x08, 0x00,       // cmp byte [ecx+8], 0: the keyboard is suspended
        0x74, 0x07,                   // je read
        0x51, 0x8B, 0x01, 0xFF, 0x50, 0x10, 0x59, // push ecx; mov eax, [ecx]; call [eax+10h] (Resume); pop ecx
        0x8B, 0x01, 0xFF, 0x60, 0x0C  // read: mov eax, [ecx]; jmp [eax+0Ch] (Refresh)
    ];
    // Code between the creation of mouse and keyboard, checked in line 2516 of the game's source, and "mov ecx, 10000h".
    private static readonly byte[] InputCreated =
    [
        0x68, 0xD4, 0x09, 0x00, 0x00, 0x68, 0x2C, 0x70, 0x85, 0x00, 0xFF, 0x15, 0x2C, 0x33, 0x7E, 0x00, 0x83, 0xC4, 0x0C, 0xFF, 0x15, 0xF0, 0x35, 0x7E, 0x00
    ];
    private const int MouseUpdate = 50;
    private const int ShareMouseOffset = 32;
    private const int TitleBarOffset = 56;
    // The game takes the mouse exclusively when the value at +4 of its mouse object is 0.
    private static readonly byte[] ShareMouse =
    [
        0x8B, 0x0D, 0x14, 0x3B, 0x7E, 0x00, // mov ecx, [gISMouse]
        0x8B, 0x09,                         // mov ecx, [ecx]
        0xC6, 0x41, 0x04, 0x01,             // mov byte [ecx+4], 1
        0xB9, 0x00, 0x00, 0x01, 0x00,       // mov ecx, 10000h: the replaced instruction
        0xC3, 0x00, 0x00
    ];
    // The game moves the pointer back when it is outside the picture. Above it, this code only sets the vertical position to 0.
    private static readonly byte[] TitleBar =
    [
        0x56, 0x83, 0xEC, 0x08,             // push esi; sub esp, 8
        0x8B, 0x35, 0xC4, 0xFC, 0x99, 0x00, // mov esi, [rasterizer]
        0x68, 0x00, 0x00, 0x00, 0x00,       // push "user32.dll", filled in below
        0xFF, 0x15, 0x88, 0x30, 0x7E, 0x00, // call [GetModuleHandleA]
        0x68, 0x00, 0x00, 0x00, 0x00,       // push "GetCursorPos", filled in below
        0x50,                               // push eax
        0xFF, 0x15, 0x80, 0x30, 0x7E, 0x00, // call [GetProcAddress]
        0x54, 0xFF, 0xD0,                   // push esp; call eax
        0x8B, 0x0D, 0xD4, 0xFC, 0x99, 0x00, // mov ecx, [window]
        0xFF, 0x15, 0x2C, 0x47, 0x7E, 0x00, // call [GEWindow::GetClientOriginOnscreen]
        0xD9, 0x40, 0x04,                   // fld dword [eax+4]
        0xDB, 0x44, 0x24, 0x04,             // fild dword [esp+4]
        0xDE, 0xD9, 0xDF, 0xE0, 0x9E,       // fcompp; fnstsw ax; sahf
        0x72, 0x0C,                         // jb above
        0x8B, 0xCE, 0x8B, 0x06,             // mov ecx, esi; mov eax, [esi]
        0xFF, 0x90, 0x3C, 0x02, 0x00, 0x00, // call [eax+23Ch] (UpdateMouse)
        0xEB, 0x04,                         // jmp done
        0x83, 0x66, 0x40, 0x00,             // above: and dword [esi+40h], 0
        0x83, 0xC4, 0x08, 0x5E, 0xC3,       // done: add esp, 8; pop esi; ret
        .. "user32.dll\0GetCursorPos\0\0"u8
    ];
    private const int LibraryNameAddress = 11;
    private const int FunctionNameAddress = 22;
    private const int LibraryName = 83;
    private const int FunctionName = 94;
    private const uint StockLoadingHeight = 0xE0010000;
    private const uint StockLoadingWidth = 0x80020000;
    private const uint StockIntroBranch = 0x0F842E02;
    private const uint StockDetectionBranch = 0x740DFF45;
    private const uint StockAspectBranch = 0x7509518B;
    private const uint StockColorDepthBranch = 0x741B83FE;
    private const uint StockVideoMemoryBranch = 0x74178BC6;
    private const uint StockBottomEdge = 0x8B86E400;

    /// <summary>Some corrections are always included when the executable is known; everything else depends on the settings.</summary>
    public static IReadOnlyList<GameMemoryPatch> ForGame(string executable)
    {
        var preferences = GameCameraPreferences.Load();
        var loadingScreen = ChooseLoadingScreen(ReadScreenModes());
        var data = File.ReadAllBytes(executable);
        return [.. CreateInputRetry(data), .. loadingScreen is { } mode ? CreateLoadingScreen(data, mode.Width, mode.Height) : [],
            .. GameResolution.IsSaved() ? CreateKeepResolution(data) : [],
            .. preferences.Enabled ? Create(data, preferences) : [], .. preferences.Widescreen ? CreateWidescreen(data, preferences.ReplacesDirect3D) : [],
            .. preferences.SkipIntros ? CreateSkipIntros(data) : [], .. preferences.WindowMode ? CreateTitleBar(data) : [],
            .. GameMod.Load(Path.GetDirectoryName(executable)!, data)];
    }

    public static IReadOnlyList<GameMemoryPatch> Create(byte[] executable, GameCameraPreferences preferences)
    {
        var camera = FindValues(executable, CameraPrefix, 2) ??
            throw new InvalidDataException("The camera settings were not found in this EDMW executable." + TurnOffHint);
        var patches = new List<GameMemoryPatch>
        {
            Patch(executable, camera, -preferences.Zoom),
            Patch(executable, camera + 4, preferences.View)
        };
        if (FindLegacyScale(executable) is { } scale) patches.Add(Patch(executable, scale, 1));
        // Units near the far edge would otherwise be visible but silent.
        if (FindValues(executable, SoundPrefix, 3) is { } sound)
        {
            var end = Math.Max(StockSoundDistance, preferences.View);
            var start = end * SoundFadeStart;
            patches.Add(Patch(executable, sound, start));
            patches.Add(Patch(executable, sound + 4, end));
            patches.Add(Patch(executable, sound + 8, 1 / (end - start)));
        }
        return patches;
    }

    /// <summary>
    /// Lets the options menu list 32-bit resolutions of any aspect ratio up to 1920x1080, or 2560x1440 with DXVK or dgVoodoo2, not only 4:3 up to 1600x1200.
    /// Above that, the Direct3D 8 drivers crash while a match loads, see <see cref="GameResolution"/>.
    /// Also corrects the button and panel frames, which are only drawn properly at 4:3.
    /// </summary>
    public static IReadOnlyList<GameMemoryPatch> CreateWidescreen(byte[] executable, bool replacesDirect3D)
    {
        if (FindValues(executable, AspectCheckPrefix, 1) is not { } aspect ||
            FindValues(executable, WidthLimitPrefix, 1) is not { } width ||
            FindValues(executable, HeightLimitPrefix, 1) is not { } height ||
            FindValues(executable, ColorDepthPrefix, 1) is not { } depth ||
            FindValues(executable, VideoMemoryPrefix, 1) is not { } memory ||
            FindValues(executable, BottomEdgePrefix, 1) is not { } edge ||
            BinaryPrimitives.ReadUInt32BigEndian(executable.AsSpan(memory)) != StockVideoMemoryBranch ||
            BinaryPrimitives.ReadUInt32BigEndian(executable.AsSpan(edge)) != StockBottomEdge ||
            BinaryPrimitives.ReadUInt32BigEndian(executable.AsSpan(depth)) != StockColorDepthBranch ||
            BinaryPrimitives.ReadUInt32BigEndian(executable.AsSpan(aspect)) != StockAspectBranch)
            throw new InvalidDataException("The resolution limits were not found in this EDMW executable." + TurnOffHint);
        return
        [
            // Two NOPs replace the conditional jump that skips other aspect ratios.
            new(ToRva(executable, aspect), StockAspectBranch, 0x9090518B),
            // Without this jump, only the following 32-bit check accepts a mode.
            new(ToRva(executable, depth), StockColorDepthBranch, 0x909083FE),
            // 2560x1440 or 1920x1080 in file byte order.
            new(ToRva(executable, width), BinaryPrimitives.ReadUInt32BigEndian(executable.AsSpan(width)), replacesDirect3D ? 0x000A0000u : 0x80070000),
            new(ToRva(executable, height), BinaryPrimitives.ReadUInt32BigEndian(executable.AsSpan(height)), replacesDirect3D ? 0xA0050000 : 0x38040000),
            // Always skips the video memory check, which misjudges current graphics cards and shortens the list.
            new(ToRva(executable, memory), StockVideoMemoryBranch, 0xEB178BC6),
            // The bottom edge used the thickness scaled by width (+0xE4) instead of height (+0xE8).
            new(ToRva(executable, edge), StockBottomEdge, 0x8B86E800)
        ];
    }

    /// <summary>
    /// Starts the game without its two company videos: the jump taken when there is nothing to play is always taken.
    /// The game uses the same way itself when it is started without videos.
    /// </summary>
    public static IReadOnlyList<GameMemoryPatch> CreateSkipIntros(byte[] executable)
    {
        if (FindValues(executable, IntroPrefix, 1) is not { } intro ||
            BinaryPrimitives.ReadUInt32BigEndian(executable.AsSpan(intro)) != StockIntroBranch)
            throw new InvalidDataException("The intro videos were not found in this EDMW executable." + TurnOffHint);
        // NOP and JMP have the same length as the conditional jump, so its distance stays valid.
        return [new(ToRva(executable, intro), StockIntroBranch, 0x90E92E02)];
    }

    /// <summary>
    /// Keeps the saved resolution when the graphics card appears to have changed, which also happens when dgVoodoo2 is turned
    /// on or off. The original game then selects a small one with 16 bits. An unknown executable is started unchanged.
    /// </summary>
    public static IReadOnlyList<GameMemoryPatch> CreateKeepResolution(byte[] executable)
    {
        if (FindValues(executable, DetectionPrefix, 1) is not { } branch ||
            BinaryPrimitives.ReadUInt32BigEndian(executable.AsSpan(branch)) != StockDetectionBranch) return [];
        // The jump goes behind the three instructions that store the new resolution.
        return [new(ToRva(executable, branch), StockDetectionBranch, 0x741EFF45)];
    }

    /// <summary>
    /// Lets the game take over mouse and keyboard again when that failed. Windows only allows it for the foreground window.
    /// The original game tries it once when its menu opens; after a failure it marks both as suspended and ignores
    /// them until the next window switch. An unknown executable is started unchanged.
    /// </summary>
    public static IReadOnlyList<GameMemoryPatch> CreateInputRetry(byte[] executable)
    {
        if (FindValues(executable, InputRefresh, 0) is not { } end || FindFreeCode(executable, KeyboardRetry.Length) is not { } free) return [];
        var start = end - InputRefresh.Length;
        var call = start + KeyboardCall;
        var patched = executable.AsSpan(call, 8).ToArray();
        // CALL has the same length as the two instructions it replaces.
        patched[0] = 0xE8;
        BinaryPrimitives.WriteInt32LittleEndian(patched.AsSpan(1), (int)(ToRva(executable, free) - ToRva(executable, call) - 5));
        var patches = new List<GameMemoryPatch>();
        void Add(int offset, ReadOnlySpan<byte> bytes)
        {
            for (var index = 0; index < bytes.Length; index += sizeof(uint))
                patches.Add(new(ToRva(executable, offset + index), BinaryPrimitives.ReadUInt32BigEndian(executable.AsSpan(offset + index)),
                    BinaryPrimitives.ReadUInt32BigEndian(bytes[index..])));
        }
        Add(free, KeyboardRetry);
        Add(call, patched);
        // The mouse is skipped only while the game is deactivated, not while the mouse is suspended. Reading it then resumes it.
        Add(start + MouseCheck, [0x80, 0x7E, 0x6E, 0x00]);
        return patches;
    }

    /// <summary>
    /// Lets the mouse reach the title bar in window mode: the game shares the mouse with Windows, and does not move the
    /// pointer back while it is above the picture. An unknown executable is started unchanged.
    /// </summary>
    public static IReadOnlyList<GameMemoryPatch> CreateTitleBar(byte[] executable)
    {
        if (FindValues(executable, InputRefresh, 5) is not { } refresh || FindValues(executable, InputCreated, 10) is not { } check ||
            FindFreeCode(executable, TitleBarOffset + TitleBar.Length) is not { } free) return [];
        var update = refresh - InputRefresh.Length + MouseUpdate;
        var created = Array.IndexOf(executable, (byte)0xB9, check, 24);
        if (created < 0 || !executable.AsSpan(created, 5).SequenceEqual((ReadOnlySpan<byte>)[0xB9, 0x00, 0x00, 0x01, 0x00]) ||
            !executable.AsSpan(update, 14).SequenceEqual((ReadOnlySpan<byte>)[0x8B, 0x0D, 0xC4, 0xFC, 0x99, 0x00, 0x8B, 0x01, 0xFF, 0x90, 0x3C, 0x02, 0x00, 0x00])) return [];
        var patches = new List<GameMemoryPatch>();
        void Add(int offset, ReadOnlySpan<byte> bytes)
        {
            for (var index = 0; index < bytes.Length; index += sizeof(uint))
                patches.Add(new(ToRva(executable, offset + index), BinaryPrimitives.ReadUInt32BigEndian(executable.AsSpan(offset + index)),
                    BinaryPrimitives.ReadUInt32BigEndian(bytes[index..])));
        }
        void AddCall(int offset, int target, ReadOnlySpan<byte> rest)
        {
            var call = new byte[8];
            call[0] = 0xE8;
            BinaryPrimitives.WriteInt32LittleEndian(call.AsSpan(1), (int)(ToRva(executable, target) - ToRva(executable, offset) - 5));
            rest.CopyTo(call.AsSpan(5));
            Add(offset, call);
        }
        using var reader = new PEReader(new MemoryStream(executable, writable: false));
        var titleBar = (byte[])TitleBar.Clone();
        var address = (uint)reader.PEHeaders.PEHeader!.ImageBase + ToRva(executable, free + TitleBarOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(titleBar.AsSpan(LibraryNameAddress), address + LibraryName);
        BinaryPrimitives.WriteUInt32LittleEndian(titleBar.AsSpan(FunctionNameAddress), address + FunctionName);
        Add(free + ShareMouseOffset, ShareMouse);
        Add(free + TitleBarOffset, titleBar);
        AddCall(created, free + ShareMouseOffset, executable.AsSpan(created + 5, 3));
        // JMP and NOP skip the rest of the replaced call.
        AddCall(update, free + TitleBarOffset, [0xEB, 0x07, 0x90]);
        return patches;
    }

    /// <summary>Finds unused zero bytes behind the code, in the last page of the first section.</summary>
    private static int? FindFreeCode(byte[] executable, int length)
    {
        using var reader = new PEReader(new MemoryStream(executable, writable: false));
        var code = reader.PEHeaders.SectionHeaders[0];
        var start = code.PointerToRawData + (code.VirtualSize + 15 & ~15);
        return start + length <= Math.Min(code.PointerToRawData + code.SizeOfRawData, executable.Length) &&
            executable.AsSpan(start, length).IndexOfAnyExcept((byte)0) < 0 ? start : null;
    }

    /// <summary>
    /// Opens the loading screen in another resolution. The game always asks for 640x480 there and aborts when the screen
    /// does not offer it, as with the virtual displays of streaming tools. An unknown executable is started unchanged.
    /// </summary>
    public static IReadOnlyList<GameMemoryPatch> CreateLoadingScreen(byte[] executable, int width, int height)
    {
        if (FindValues(executable, LoadingScreenPrefix, 3) is not { } start || executable[start + 4] != 0x68 ||
            BinaryPrimitives.ReadUInt32BigEndian(executable.AsSpan(start)) != StockLoadingHeight ||
            BinaryPrimitives.ReadUInt32BigEndian(executable.AsSpan(start + 5)) != StockLoadingWidth) return [];
        return
        [
            new(ToRva(executable, start), StockLoadingHeight, BinaryPrimitives.ReverseEndianness((uint)height)),
            new(ToRva(executable, start + 5), StockLoadingWidth, BinaryPrimitives.ReverseEndianness((uint)width))
        ];
    }

    /// <summary>Returns the smallest usable replacement, or null when 640x480 is available or nothing is known.</summary>
    internal static (int Width, int Height)? ChooseLoadingScreen(IReadOnlyCollection<(int Width, int Height)> modes) =>
        modes.Contains((640, 480)) ? null : modes.Where(mode => mode.Width >= 640 && mode.Height >= 480)
            .OrderBy(mode => (long)mode.Width * mode.Height).Select(mode => ((int, int)?)mode).FirstOrDefault();

    /// <summary>Lists the 32-bit resolutions of the main screen, which the game uses.</summary>
    internal static HashSet<(int Width, int Height)> ReadScreenModes()
    {
        var modes = new HashSet<(int, int)>();
        var mode = new DisplayMode { Size = (short)Marshal.SizeOf<DisplayMode>() };
        for (var index = 0; EnumDisplaySettings(Screen.PrimaryScreen?.DeviceName, index, ref mode); index++)
            if (mode.BitsPerPixel == 32) modes.Add((mode.Width, mode.Height));
        return modes;
    }

    // DEVMODEW; only the fields used here are named.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DisplayMode
    {
        [FieldOffset(68)] public short Size;
        [FieldOffset(168)] public int BitsPerPixel;
        [FieldOffset(172)] public int Width;
        [FieldOffset(176)] public int Height;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string? device, int index, ref DisplayMode mode);

    /// <summary>Hands the patches to a bundled native launcher.</summary>
    public static void AddTo(System.Diagnostics.ProcessStartInfo launcher, string executable, IReadOnlyList<GameMemoryPatch> patches)
    {
        GameWindow.AddCompatibility(launcher, executable);
        var parts = Split(patches);
        for (var index = 0; index < MaximumVariables; index++)
        {
            var name = index == 0 ? EnvironmentVariable : $"{EnvironmentVariable}_{index + 1}";
            if (index < parts.Count) launcher.Environment[name] = parts[index];
            else launcher.Environment.Remove(name);
        }
    }

    private static IReadOnlyList<string> Split(IReadOnlyList<GameMemoryPatch> patches) =>
        patches.Count > PatchesPerVariable * MaximumVariables ? throw new InvalidDataException("There are too many changes for the game.") :
        [.. patches.Chunk(PatchesPerVariable).Select(part => Encode(part))];

    internal static string Encode(IReadOnlyList<GameMemoryPatch> patches) => string.Join(';',
        patches.Select(patch => $"{patch.Rva:X8}:{patch.Expected:X8}:{patch.Value:X8}"));

    /// <summary>Starts the game suspended, applies the patches, and lets it run.</summary>
    public static void Launch(string executable, string workingDirectory, IReadOnlyList<GameMemoryPatch> patches)
    {
        using var game = GameWindow.WithCompatibility(executable, () => SuspendedProcess.Start(executable, workingDirectory));
        game.Apply(patches);
        game.Resume();
    }

    /// <summary>Applies the patches to a real suspended game and stops it before any game code runs.</summary>
    internal static IReadOnlyList<float> Probe(string executable, IReadOnlyList<GameMemoryPatch> patches)
    {
        using var game = SuspendedProcess.Start(executable, Path.GetDirectoryName(executable)!);
        game.Apply(patches);
        return patches.Select(patch => BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReverseEndianness(game.Read(patch.Rva)))).ToArray();
    }

    private static int? FindValues(byte[] executable, byte[] prefix, int count)
    {
        var data = executable.AsSpan();
        var match = data.IndexOf(prefix);
        // An ambiguous match could change an unrelated value.
        if (match < 0 || data[(match + 1)..].IndexOf(prefix) >= 0) return null;
        var values = match + prefix.Length;
        return values + count * sizeof(float) <= data.Length ? values : null;
    }

    private static int? FindLegacyScale(byte[] executable)
    {
        if (FindValues(executable, LegacyScaleSuffix, 0) is not { } end) return null;
        var scale = end - LegacyScaleSuffix.Length - sizeof(float);
        var prefix = scale - LegacyScalePrefix.Length;
        return prefix >= 0 && executable.AsSpan(prefix, LegacyScalePrefix.Length).SequenceEqual(LegacyScalePrefix) ? scale : null;
    }

    private static GameMemoryPatch Patch(byte[] executable, int offset, float value)
    {
        // Fields hold the bytes in file order, as in the encoded form.
        Span<byte> bytes = stackalloc byte[sizeof(float)];
        BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
        return new(ToRva(executable, offset), BinaryPrimitives.ReadUInt32BigEndian(executable.AsSpan(offset)),
            BinaryPrimitives.ReadUInt32BigEndian(bytes));
    }

    private static uint ToRva(byte[] executable, int offset)
    {
        try
        {
            using var reader = new PEReader(new MemoryStream(executable, writable: false));
            if (reader.PEHeaders.CoffHeader.Machine == Machine.I386)
                foreach (var section in reader.PEHeaders.SectionHeaders)
                    if (offset >= section.PointerToRawData && offset + sizeof(float) <= section.PointerToRawData + section.SizeOfRawData)
                        return checked((uint)(section.VirtualAddress + offset - section.PointerToRawData));
        }
        catch (BadImageFormatException) { }
        throw new InvalidDataException("This EDMW executable has an unsupported layout." + TurnOffHint);
    }

    internal static void Verify()
    {
        var executable = CreateFixture();
        var patches = Create(executable, new() { Enabled = true, Zoom = 30 });
        Require(Encode(patches).StartsWith("00001014:D7A328C1:0000F0C1;00001018:ECD1D241:00004842;", StringComparison.Ordinal) &&
            patches.Count == 5, "Camera values must map to their loaded addresses.");
        Require(patches[3].Value == 0x00004842 &&
            Create(executable, new() { Enabled = true, Zoom = 11 })[3].Value == 0x00000C42,
            "Sound distance must follow the view distance without dropping below the original.");
        for (var zoom = GameCameraPreferences.MinimumZoom; zoom <= GameCameraPreferences.MaximumZoom; zoom++)
            Require(new GameCameraPreferences { Zoom = zoom }.View >= Math.Max(26.29f, zoom * 1.54f),
                "The view distance must cover the whole screen at 16:9.");
        var legacy = (byte[])executable.Clone();
        byte[] legacyCode = [.. LegacyScalePrefix, 0x00, 0x00, 0x40, 0x40, .. LegacyScaleSuffix];
        legacyCode.CopyTo(legacy, 0x300);
        Require(Encode(Create(legacy, new() { Enabled = true })).Contains("00001104:00004040:0000803F", StringComparison.Ordinal),
            "The zoom factor of an older patched executable must be neutralized.");
        var display = (byte[])executable.Clone();
        byte[] displayCode = [.. AspectCheckPrefix, 0x75, 0x09, 0x51, 0x8B, .. WidthLimitPrefix, 0x40, 0x06, 0x00, 0x00, .. ColorDepthPrefix, 0x74, 0x1B, 0x83, 0xFE,
            .. VideoMemoryPrefix, 0x74, 0x17, 0x8B, 0xC6, .. BottomEdgePrefix, 0x8B, 0x86, 0xE4, 0x00,
            .. HeightLimitPrefix, 0xB0, 0x04, 0x00, 0x00];
        displayCode.CopyTo(display, 0x340);
        Require(Encode(CreateWidescreen(display, false)) == "0000114C:7509518B:9090518B;00001168:741B83FE:909083FE;0000115E:40060000:80070000;00001196:B0040000:38040000;" +
            "00001176:74178BC6:EB178BC6;00001184:8B86E400:8B86E800",
            "The widescreen patches must map to their loaded addresses.");
        Require(Encode(CreateWidescreen(display, true)).Contains("0000115E:40060000:000A0000;00001196:B0040000:A0050000;", StringComparison.Ordinal),
            "DXVK must raise the resolution limits.");
        var intro = (byte[])executable.Clone();
        byte[] introCode = [.. IntroPrefix, 0x0F, 0x84, 0x2E, 0x02, 0x00, 0x00];
        introCode.CopyTo(intro, 0x340);
        Require(Encode(CreateSkipIntros(intro)) == "0000114E:0F842E02:90E92E02", "The intro patch must map to its loaded address.");
        var detection = (byte[])executable.Clone();
        byte[] detectionCode = [.. DetectionPrefix, 0x74, 0x0D, 0xFF, 0x45, 0xF0];
        detectionCode.CopyTo(detection, 0x340);
        Require(Encode(CreateKeepResolution(detection)) == "0000114B:740DFF45:741EFF45" && CreateKeepResolution(executable).Count == 0,
            "The resolution patch must map to its loaded address.");
        var loading = (byte[])executable.Clone();
        byte[] loadingCode = [.. LoadingScreenPrefix, 0xE0, 0x01, 0x00, 0x00, 0x68, 0x80, 0x02, 0x00, 0x00, 0xE8, 0x68, 0xE1, 0xFF, 0xFF];
        loadingCode.CopyTo(loading, 0x340);
        Require(Encode(CreateLoadingScreen(loading, 800, 600)) == "0000114B:E0010000:58020000;00001150:80020000:20030000",
            "The loading screen patches must map to their loaded addresses.");
        var input = new byte[0x600];
        executable.CopyTo(input, 0);
        // Room behind the code: the section is 0x400 bytes long in the file and 0x1F8 bytes are used.
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(0x138 + 8), 0x1F8);
        BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(0x138 + 16), 0x400);
        InputRefresh.CopyTo(input, 0x340);
        Require(Encode(CreateInputRetry(input)) == "00001200:00000000:807E6E00;00001204:00000000:750D8079;00001208:00000000:08007407;" +
            "0000120C:00000000:518B01FF;00001210:00000000:5010598B;00001214:00000000:01FF600C;0000114A:8B01FF50:E8B10000;0000114E:0CA1C4FC:00A1C4FC;" +
            "00001167:80790800:807E6E00", "The input patches must map to their loaded addresses.");
        Require(TitleBar.AsSpan(LibraryName).StartsWith("user32.dll\0"u8) && TitleBar.AsSpan(FunctionName).StartsWith("GetCursorPos\0"u8) &&
            TitleBar[LibraryNameAddress - 1] == 0x68 && TitleBar[FunctionNameAddress - 1] == 0x68 && TitleBar.Length % 4 == 0 && ShareMouse.Length % 4 == 0 &&
            KeyboardRetry.Length <= ShareMouseOffset && ShareMouseOffset + ShareMouse.Length <= TitleBarOffset, "The added code must match its layout.");
        Require(CreateTitleBar(executable).Count == 0, "An unknown executable must start unchanged.");
        var many = Enumerable.Range(0, PatchesPerVariable * 2 + 1).Select(index => new GameMemoryPatch((uint)index * 4, 0, uint.MaxValue)).ToArray();
        var parts = Split(many);
        Require(Split([]).Count == 0 && parts.Count == 3 && parts.All(part => part.Length < 32767) && string.Join(';', parts) == Encode(many),
            "Many changes must be split over several variables.");
        Require(CreateInputRetry(executable).Count == 0, "An unknown executable must start unchanged.");
        Require(CreateLoadingScreen(executable, 800, 600).Count == 0, "An unknown executable must start unchanged.");
        Require(ChooseLoadingScreen([(1920, 1080), (640, 480), (800, 600)]) is null && ChooseLoadingScreen([]) is null &&
            ChooseLoadingScreen([(2560, 1440), (800, 600), (320, 240), (1280, 720)]) == (800, 600),
            "The loading screen must only change when 640x480 is missing.");
        try { CreateSkipIntros(executable); throw new InvalidOperationException("A file without the intro code was accepted."); }
        catch (InvalidDataException) { }
        Rejects([.. executable, .. CameraPrefix, .. new byte[8]], "An ambiguous camera match was accepted.");
        Rejects(new byte[1024], "An unrelated file was accepted.");

        static void Rejects(byte[] data, string message)
        {
            try { Create(data, new() { Enabled = true }); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException(message);
        }
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    private static byte[] CreateFixture()
    {
        // A minimal x86 PE whose only section is stored at 0x200 and loaded at 0x1000.
        var data = new byte[0x400];
        void Write16(int offset, int value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), (ushort)value);
        void Write32(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);
        Write16(0, 0x5A4D); Write32(0x3C, 0x40); Write32(0x40, 0x4550);
        Write16(0x44, 0x14C); Write16(0x46, 1); Write16(0x54, 0xE0); Write16(0x56, 0x102);
        Write16(0x58, 0x10B); Write32(0x58 + 28, 0x400000); Write32(0x58 + 32, 0x1000); Write32(0x58 + 36, 0x200);
        Write32(0x58 + 56, 0x2000); Write32(0x58 + 60, 0x200); Write32(0x58 + 92, 16);
        const int section = 0x58 + 0xE0;
        ".rdata"u8.CopyTo(data.AsSpan(section));
        Write32(section + 8, 0x200); Write32(section + 12, 0x1000); Write32(section + 16, 0x200); Write32(section + 20, 0x200);
        CameraPrefix.CopyTo(data, 0x200);
        new byte[] { 0xD7, 0xA3, 0x28, 0xC1, 0xEC, 0xD1, 0xD2, 0x41 }.CopyTo(data, 0x214);
        SoundPrefix.CopyTo(data, 0x240);
        return data;
    }

    private sealed class SuspendedProcess : IDisposable
    {
        private const uint CreateSuspended = 0x4;
        private const uint PageReadWrite = 0x4;
        private const int ProcessWow64Information = 26;
        private const int ErrorElevationRequired = 740;
        private readonly ProcessInformation _process;
        private bool _resumed;

        private SuspendedProcess(ProcessInformation process) => _process = process;

        public static SuspendedProcess Start(string executable, string workingDirectory)
        {
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
            if (CreateProcess(executable, $"\"{executable}\"".ToCharArray().Append('\0').ToArray(), 0, 0, false, CreateSuspended, 0,
                    workingDirectory, ref startup, out var process))
                return new(process);
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorElevationRequired)
                throw new UnauthorizedAccessException("EDMW is set to run as administrator. Start Mod Studio as administrator to use the custom camera, widescreen resolutions or Skip intros, or turn them off in Settings.");
            throw new InvalidOperationException("Windows could not start EDMW: " + new Win32Exception(error).Message);
        }

        public void Apply(IReadOnlyList<GameMemoryPatch> patches)
        {
            foreach (var patch in patches)
            {
                if (Read(patch.Rva) != patch.Expected) throw Failure();
                var address = Address(patch.Rva);
                var bytes = new byte[sizeof(uint)];
                BinaryPrimitives.WriteUInt32BigEndian(bytes, patch.Value);
                if (!VirtualProtectEx(_process.Process, address, (nuint)bytes.Length, PageReadWrite, out var protection)) throw Failure();
                var written = WriteProcessMemory(_process.Process, address, bytes, (nuint)bytes.Length, out var count) && count == (nuint)bytes.Length;
                if (!VirtualProtectEx(_process.Process, address, (nuint)bytes.Length, protection, out _) || !written) throw Failure();
            }
        }

        public uint Read(uint rva) => BinaryPrimitives.ReadUInt32BigEndian(ReadBytes(Address(rva)));

        public void Resume()
        {
            if (ResumeThread(_process.Thread) == uint.MaxValue) throw Failure();
            _resumed = true;
        }

        public void Dispose()
        {
            // Never leave an unpatched or suspended game behind after a failure.
            if (!_resumed) TerminateProcess(_process.Process, 5);
            CloseHandle(_process.Thread);
            CloseHandle(_process.Process);
        }

        private nint Address(uint rva)
        {
            // The game is x86 and this process is x64: PEB32::ImageBaseAddress is at offset 8.
            if (NtQueryInformationProcess(_process.Process, ProcessWow64Information, out var environmentBlock, nint.Size, 0) < 0 ||
                environmentBlock == 0) throw Failure();
            return (nint)(BinaryPrimitives.ReadUInt32LittleEndian(ReadBytes(environmentBlock + 8)) + (long)rva);
        }

        private byte[] ReadBytes(nint address)
        {
            var bytes = new byte[sizeof(uint)];
            if (!ReadProcessMemory(_process.Process, address, bytes, (nuint)bytes.Length, out var count) || count != (nuint)bytes.Length) throw Failure();
            return bytes;
        }

        private static InvalidOperationException Failure() =>
            new("The game settings from Mod Studio could not be applied, so EDMW was not started." + TurnOffHint);

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo
        {
            public int Size;
            public nint Reserved, Desktop, Title;
            public int X, Y, Width, Height, CharacterWidth, CharacterHeight, FillAttribute, Flags;
            public short ShowWindow, ReservedSize;
            public nint ReservedData, StandardInput, StandardOutput, StandardError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation
        {
            public nint Process, Thread;
            public int ProcessId, ThreadId;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcess(string application, [In, Out] char[] commandLine, nint processSecurity, nint threadSecurity,
            [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, nint environment, string directory,
            ref StartupInfo startup, out ProcessInformation process);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadProcessMemory(nint process, nint address, [Out] byte[] buffer, nuint size, out nuint count);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WriteProcessMemory(nint process, nint address, byte[] buffer, nuint size, out nuint count);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool VirtualProtectEx(nint process, nint address, nuint size, uint protection, out uint previous);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(nint thread);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateProcess(nint process, uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(nint handle);
        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(nint process, int informationClass, out nint information, int length, nint returnLength);
    }
}
