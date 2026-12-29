using System.Globalization;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Ntlike.Core.Inventory;
using Ntlike.Core.Registry;

namespace Ntlike.Platform.Windows.Registry;

/// <summary>Registre de cet ordinateur, en lecture seule et sans privilège, sous la forme employée pour une image.</summary>
public static class LiveRegistryReader
{
    /// <summary>Contenu d'une clé ; null si elle n'existe pas, si ce compte ne peut pas la lire, ou hors de Windows.</summary>
    public static Task<OfflineRegistryKey?> ReadAsync(string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(OperatingSystem.IsWindows() ? Read(key) : null);
    }

    [SupportedOSPlatform("windows")]
    private static OfflineRegistryKey? Read(string key)
    {
        var parts = key.Split('\\', 2);
        RegistryHive? hive = parts[0].ToUpperInvariant() switch
        {
            "HKLM" or "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            "HKCU" or "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            "HKU" or "HKEY_USERS" => RegistryHive.Users,
            "HKCR" or "HKEY_CLASSES_ROOT" => RegistryHive.ClassesRoot,
            _ => null,
        };
        if (hive is null || parts.Length < 2)
        {
            return null;
        }

        try
        {
            using var root = RegistryKey.OpenBaseKey(hive.Value, RegistryView.Registry64);
            using var opened = root.OpenSubKey(parts[1]);
            return opened is null
                ? null
                : new OfflineRegistryKey(key, opened.GetSubKeyNames(), opened.GetValueNames().Select(n => ToValue(opened, n)).OfType<OfflineRegistryValue>().ToList());
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static OfflineRegistryValue? ToValue(RegistryKey key, string name)
    {
        var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        (RegistryValueType Type, string Data)? converted = (key.GetValueKind(name), value) switch
        {
            (RegistryValueKind.String, string text) => (RegistryValueType.String, text),
            (RegistryValueKind.ExpandString, string text) => (RegistryValueType.ExpandString, text),
            (RegistryValueKind.MultiString, string[] lines) => (RegistryValueType.MultiString, string.Join('\n', lines)),
            (RegistryValueKind.DWord, int number) => (RegistryValueType.DWord, unchecked((uint)number).ToString(CultureInfo.InvariantCulture)),
            (RegistryValueKind.QWord, long number) => (RegistryValueType.QWord, unchecked((ulong)number).ToString(CultureInfo.InvariantCulture)),
            (_, byte[] bytes) => (RegistryValueType.Binary, string.Join(',', bytes.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)))),
            _ => null,
        };
        return converted is { } v ? new OfflineRegistryValue(name.Length == 0 ? null : name, v.Type, v.Data) : null;
    }
}
