using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ntlike.Platform.Windows.Registry;

/// <summary>Déclarations Win32 (advapi32, ntdll, kernel32) de l'écriture native du registre.</summary>
[SupportedOSPlatform("windows")]
internal static class RegistryNativeMethods
{
    public const int ErrorSuccess = 0;
    public const int ErrorFileNotFound = 2;
    public const int ErrorPathNotFound = 3;
    public const int ErrorAccessDenied = 5;
    public const int ErrorMoreData = 234;
    public const int ErrorNoMoreItems = 259;
    public const int ErrorNotAllAssigned = 1300;

    /// <summary><c>REG_OPTION_BACKUP_RESTORE</c> : ouverture avec les droits de sauvegarde/restauration (ACL ignorées).</summary>
    public const int RegOptionBackupRestore = 0x4;

    /// <summary><c>REG_OPTION_OPEN_LINK</c> : ouvre un lien symbolique lui-même au lieu de sa cible.</summary>
    public const int RegOptionOpenLink = 0x8;

    /// <summary><c>REG_LINK</c> : type de la valeur <c>SymbolicLinkValue</c> d'une clé lien.</summary>
    public const int RegLink = 6;

    public const int KeyQueryValue = 0x0001;
    public const int KeyRead = 0x20019;
    public const int KeyAllAccess = 0xF003F;
    public const int Delete = 0x10000;

    public const int TokenAdjustPrivileges = 0x0020;
    public const int TokenQuery = 0x0008;
    public const int SePrivilegeEnabled = 0x0002;

    /// <summary><c>HKEY_LOCAL_MACHINE</c> (valeur signée étendue, comme dans les en-têtes Windows).</summary>
    public static readonly IntPtr HkeyLocalMachine = new(unchecked((int)0x80000002));

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegOpenKeyExW", ExactSpelling = true)]
    public static extern int RegOpenKeyEx(IntPtr hKey, string lpSubKey, int ulOptions, int samDesired, out IntPtr phkResult);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegCreateKeyExW", ExactSpelling = true)]
    public static extern int RegCreateKeyEx(
        IntPtr hKey,
        string lpSubKey,
        int reserved,
        string? lpClass,
        int dwOptions,
        int samDesired,
        IntPtr lpSecurityAttributes,
        out IntPtr phkResult,
        out int lpdwDisposition);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegSetValueExW", ExactSpelling = true)]
    public static extern int RegSetValueEx(IntPtr hKey, string? lpValueName, int reserved, int dwType, byte[] lpData, int cbData);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegQueryValueExW", ExactSpelling = true)]
    public static extern int RegQueryValueEx(IntPtr hKey, string? lpValueName, IntPtr lpReserved, out int lpType, byte[]? lpData, ref int lpcbData);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegDeleteValueW", ExactSpelling = true)]
    public static extern int RegDeleteValue(IntPtr hKey, string? lpValueName);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegEnumKeyExW", ExactSpelling = true)]
    public static extern int RegEnumKeyEx(
        IntPtr hKey,
        int dwIndex,
        [Out] char[] lpName,
        ref int lpcchName,
        IntPtr lpReserved,
        IntPtr lpClass,
        IntPtr lpcchClass,
        IntPtr lpftLastWriteTime);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    public static extern int RegCloseKey(IntPtr hKey);

    /// <summary>Supprime la clé désignée par le descripteur (sans sous-clé) ; retourne un NTSTATUS.</summary>
    [DllImport("ntdll.dll", ExactSpelling = true)]
    public static extern int NtDeleteKey(IntPtr keyHandle);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    public static extern int RtlNtStatusToDosError(int status);

    [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool OpenProcessToken(IntPtr processHandle, int desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "LookupPrivilegeValueW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out Luid lpLuid);

    [DllImport("advapi32.dll", SetLastError = true, EntryPoint = "AdjustTokenPrivileges", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TokenPrivileges newState,
        int bufferLength,
        out TokenPrivileges previousState,
        out int returnLength);

    [DllImport("advapi32.dll", SetLastError = true, EntryPoint = "AdjustTokenPrivileges", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RestoreTokenPrivileges(
        IntPtr tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TokenPrivileges newState,
        int bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    public static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr handle);

    /// <summary><c>LUID</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    /// <summary><c>TOKEN_PRIVILEGES</c> limité à un privilège.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct TokenPrivileges
    {
        public int PrivilegeCount;
        public Luid Luid;
        public int Attributes;
    }
}
