using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Ntlike.Platform.Windows.Mounts;

/// <summary>Programme et dossier courant d'un autre processus, sans nouveau privilège ; null quand Windows refuse.</summary>
/// <remarks>
/// Le dossier courant est dans les paramètres du processus (<c>PEB.ProcessParameters.CurrentDirectory</c>), que Windows n'expose par aucune fonction : les
/// décalages sont ceux d'un processus 64 bits, les mêmes sur x64 et Arm64. Un processus 32 bits n'y tient que son dossier de départ.
/// </remarks>
internal static class ProcessFolder
{
    private const uint QueryLimitedInformation = 0x1000;
    private const uint QueryInformation = 0x0400;
    private const uint ReadMemory = 0x0010;
    private const int ProcessParametersOffset = 0x20;
    private const int CurrentDirectoryOffset = 0x38;

    /// <summary>Chemin du programme d'un processus.</summary>
    [SupportedOSPlatform("windows")]
    public static string? ProgramOf(int processId) => With(processId, QueryLimitedInformation, process =>
    {
        var text = new char[1024];
        var length = (uint)text.Length;
        return QueryFullProcessImageNameW(process, 0, text, ref length) ? new string(text, 0, (int)length) : null;
    });

    /// <summary>Dossier courant d'un processus.</summary>
    [SupportedOSPlatform("windows")]
    public static string? CurrentOf(int processId) => !Environment.Is64BitProcess ? null : With(processId, QueryInformation | ReadMemory, process =>
    {
        // PROCESS_BASIC_INFORMATION : l'adresse du PEB est le deuxième champ.
        var basic = new nint[6];
        if (NtQueryInformationProcess(process, 0, basic, basic.Length * nint.Size, out _) != 0 || basic[1] == 0
            || Read(process, basic[1] + ProcessParametersOffset, 8) is not { } pointer
            || Read(process, (nint)BitConverter.ToInt64(pointer) + CurrentDirectoryOffset, 16) is not { } text)
        {
            return null;
        }

        // UNICODE_STRING : longueur en octets, puis adresse du texte.
        var length = BitConverter.ToUInt16(text);
        return length > 0 && Read(process, (nint)BitConverter.ToInt64(text, 8), length) is { } folder ? System.Text.Encoding.Unicode.GetString(folder) : null;
    });

    private static string? With(int processId, uint access, Func<nint, string?> read)
    {
        var process = processId > 4 ? OpenProcess(access, false, processId) : 0;
        if (process == 0)
        {
            return null;
        }

        try
        {
            return read(process);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static byte[]? Read(nint process, nint address, int length)
    {
        var data = new byte[length];
        return ReadProcessMemory(process, address, data, length, out var read) && read == length ? data : null;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(nint process, uint flags, [Out] char[] name, ref uint length);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(nint process, nint address, [Out] byte[] data, nint length, out nint read);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQueryInformationProcess(nint process, int informationClass, [Out] nint[] information, int length, out int returned);
}
