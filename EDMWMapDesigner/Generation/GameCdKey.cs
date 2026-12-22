using Microsoft.Win32;

namespace EDMWMapDesigner.Generation;

/// <summary>
/// The game stores its CD key encoded in the registry and asks for a key when the value is empty.
/// Mod Studio only empties the value; it never reads, shows or supplies a key.
/// </summary>
internal static class GameCdKey
{
    private const string GameKey = @"Software\SSSI\Empires";
    private const string ValueName = "GameSpy CD Key";

    public static bool IsStored(string registryKey = GameKey)
    {
        using var key = Registry.CurrentUser.OpenSubKey(registryKey);
        return key?.GetValue(ValueName) is string { Length: > 0 };
    }

    public static void Clear(string registryKey = GameKey)
    {
        using var key = Registry.CurrentUser.OpenSubKey(registryKey, writable: true);
        if (key?.GetValue(ValueName) is not null) key.SetValue(ValueName, "", RegistryValueKind.String);
    }

    internal static void Verify()
    {
        var test = @"Software\EDMW Mod Studio Test " + Guid.NewGuid().ToString("N");
        try
        {
            Clear(test);
            using (var key = Registry.CurrentUser.CreateSubKey(test))
            {
                key.SetValue(ValueName, "example");
                key.SetValue("Player Name", "kept");
            }
            if (!IsStored(test)) throw new InvalidOperationException("A stored CD key was not found.");
            Clear(test);
            using var cleared = Registry.CurrentUser.OpenSubKey(test);
            if (IsStored(test) || cleared?.GetValue(ValueName) is not "" || cleared.GetValue("Player Name") is not "kept")
                throw new InvalidOperationException("Only the CD key value must be emptied.");
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(test, throwOnMissingSubKey: false); }
    }
}
