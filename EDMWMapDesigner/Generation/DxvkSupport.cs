using System.Runtime.InteropServices;

namespace EDMWMapDesigner.Generation;

/// <summary>
/// Finds out whether a graphics card of this PC meets the requirements of the bundled DXVK. Without this check,
/// the game would not start at all on older cards.
/// </summary>
internal static class DxvkSupport
{
    private const uint RequiredVersion = 1u << 22 | 3u << 12;
    private const int SoftwareDevice = 4;
    // Extensions that DXVK 3.2.1 marks as required in dxvk_device_info.cpp. Check them when DXVK is updated.
    private static readonly string[] RequiredExtensions =
    [
        "VK_KHR_swapchain", "VK_KHR_load_store_op_none", "VK_KHR_maintenance5", "VK_KHR_maintenance6",
        "VK_EXT_robustness2", "VK_EXT_depth_clip_enable"
    ];

    // A driver does not change while Mod Studio runs, and asking it takes a moment.
    private static readonly Lazy<bool> Supported = new(() =>
        File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "vulkan-1.dll")) &&
        ReadDevices().Any(IsSuitable));

    public static bool IsSupported => Supported.Value;

    private static bool IsSuitable(Device device) => device.Type != SoftwareDevice && device.Version >= RequiredVersion &&
        RequiredExtensions.All(device.Extensions.Contains);

    /// <summary>Describes every graphics card and what it is missing.</summary>
    internal static string Describe() => string.Join(Environment.NewLine, ReadDevices().Select(device =>
        $"{device.Name}: Vulkan {device.Version >> 22}.{device.Version >> 12 & 0x3FF}, " + (IsSuitable(device) ? "suitable" : "not suitable; missing: " +
            string.Join(", ", RequiredExtensions.Where(name => !device.Extensions.Contains(name)))))
        .Append("DXVK is " + (IsSupported ? "supported." : "not supported.")));

    private sealed record Device(string Name, uint Version, int Type, HashSet<string> Extensions);

    /// <summary>Returns an empty list when Vulkan is missing or does not work.</summary>
    private static List<Device> ReadDevices()
    {
        var application = Marshal.AllocHGlobal(Marshal.SizeOf<ApplicationInfo>());
        try
        {
            Marshal.StructureToPtr(new ApplicationInfo { ApiVersion = RequiredVersion }, application, false);
            var create = new InstanceCreateInfo { Type = 1, Application = application };
            if (vkCreateInstance(ref create, 0, out var instance) != 0) return [];
            try
            {
                uint count = 0;
                if (vkEnumeratePhysicalDevices(instance, ref count, null) != 0 || count == 0) return [];
                var handles = new nint[count];
                if (vkEnumeratePhysicalDevices(instance, ref count, handles) < 0) return [];
                return handles.Take((int)count).Select(ReadDevice).ToList();
            }
            finally { vkDestroyInstance(instance, 0); }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return []; }
        finally { Marshal.FreeHGlobal(application); }
    }

    private static Device ReadDevice(nint handle)
    {
        // VkPhysicalDeviceProperties has 824 bytes: version at 0, type at 16, name at 20.
        const int propertiesSize = 1024;
        // VkExtensionProperties: a name of 256 bytes and a version.
        const int extensionSize = 260;
        var extensions = new HashSet<string>(StringComparer.Ordinal);
        var properties = Marshal.AllocHGlobal(propertiesSize);
        try
        {
            vkGetPhysicalDeviceProperties(handle, properties);
            uint count = 0;
            if (vkEnumerateDeviceExtensionProperties(handle, 0, ref count, 0) == 0 && count > 0)
            {
                var list = Marshal.AllocHGlobal(checked((int)count * extensionSize));
                try
                {
                    if (vkEnumerateDeviceExtensionProperties(handle, 0, ref count, list) >= 0)
                        for (var index = 0; index < count; index++)
                            extensions.Add(Marshal.PtrToStringUTF8(list + index * extensionSize) ?? "");
                }
                finally { Marshal.FreeHGlobal(list); }
            }
            return new(Marshal.PtrToStringUTF8(properties + 20) ?? "", (uint)Marshal.ReadInt32(properties), Marshal.ReadInt32(properties, 16), extensions);
        }
        finally { Marshal.FreeHGlobal(properties); }
    }

    internal static void Verify()
    {
        var complete = new Device("", RequiredVersion, 2, [.. RequiredExtensions]);
        if (!IsSuitable(complete) || IsSuitable(complete with { Version = 1u << 22 | 2u << 12 | 0xFFF }) || IsSuitable(complete with { Type = SoftwareDevice }) ||
            RequiredExtensions.Any(name => IsSuitable(complete with { Extensions = [.. RequiredExtensions.Where(other => other != name)] })))
            throw new InvalidOperationException("DXVK must only be used when a graphics card meets all of its requirements.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ApplicationInfo
    {
        public int Type;
        public nint Next, ApplicationName;
        public uint ApplicationVersion;
        public nint EngineName;
        public uint EngineVersion, ApiVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceCreateInfo
    {
        public int Type;
        public nint Next;
        public uint Flags;
        public nint Application;
        public uint LayerCount;
        public nint Layers;
        public uint ExtensionCount;
        public nint Extensions;
    }

    private const string Library = "vulkan-1.dll";

    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int vkCreateInstance(ref InstanceCreateInfo create, nint allocator, out nint instance);
    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void vkDestroyInstance(nint instance, nint allocator);
    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int vkEnumeratePhysicalDevices(nint instance, ref uint count, [Out] nint[]? devices);
    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void vkGetPhysicalDeviceProperties(nint device, nint properties);
    [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int vkEnumerateDeviceExtensionProperties(nint device, nint layer, ref uint count, nint properties);
}
