using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace Ntlike.Platform.Windows;

/// <summary>
/// Accès à l'hôte utilisé par <see cref="WindowsToolSet.Resolve"/> et <see cref="AdkLocator.Locate"/> : existence de
/// fichiers et de dossiers, versions de fichiers, registre HKLM, dossiers système et architecture. Chaque accès est un
/// délégué remplaçable : les décisions de localisation sont testées sous Linux avec un hôte simulé.
/// </summary>
/// <remarks>
/// Les délégués reçoivent des chemins Windows (séparateur <c>\</c>) et ne doivent pas lever d'exception : une lecture
/// impossible se traduit par <c>false</c>, <c>null</c> ou une liste vide. Les chemins de registre sont relatifs à
/// HKEY_LOCAL_MACHINE et lus dans la vue 64 bits : <c>SOFTWARE\WOW6432Node\...</c> désigne explicitement la vue 32 bits.
/// </remarks>
public sealed class ToolProbe
{
    /// <summary>Hôte vide : aucun fichier, aucune clé de registre, dossiers système inconnus (hors Windows).</summary>
    public static ToolProbe None { get; } = new();

    /// <summary>Vrai si le fichier existe.</summary>
    public Func<string, bool> FileExists { get; init; } = static _ => false;

    /// <summary>Vrai si le dossier existe.</summary>
    public Func<string, bool> DirectoryExists { get; init; } = static _ => false;

    /// <summary>Version numérique du fichier (ressource VERSIONINFO) ou null si elle est absente ou illisible.</summary>
    public Func<string, Version?> GetFileVersion { get; init; } = static _ => null;

    /// <summary>Valeur chaîne d'une clé de HKLM (arguments : chemin de la clé, nom de la valeur) ou null.</summary>
    public Func<string, string, string?> ReadMachineString { get; init; } = static (_, _) => null;

    /// <summary>Noms des sous-clés d'une clé de HKLM (liste vide si la clé n'existe pas).</summary>
    public Func<string, IReadOnlyList<string>> GetMachineSubKeyNames { get; init; } = static _ => [];

    /// <summary>Dossier Windows (<c>%SystemRoot%</c>, ex. <c>C:\Windows</c>) ou null s'il est inconnu.</summary>
    public string? SystemRoot { get; init; }

    /// <summary>Dossier « Program Files (x86) » (« Program Files » sur un Windows 32 bits) ou null s'il est inconnu.</summary>
    public string? ProgramFilesX86 { get; init; }

    /// <summary>Architecture du système d'exploitation (pas celle du processus).</summary>
    public Architecture OSArchitecture { get; init; } = Architecture.X64;

    /// <summary>Vrai si le processus NTLike est un processus 64 bits.</summary>
    public bool Is64BitProcess { get; init; } = true;

    /// <summary>
    /// Vrai pour un processus 32 bits sur un Windows 64 bits (WOW64) : <c>System32</c> y est redirigé vers
    /// <c>SysWOW64</c>, les outils natifs sont alors atteints par <c>Sysnative</c>.
    /// </summary>
    public bool IsWow64Process => !Is64BitProcess && OSArchitecture is Architecture.X64 or Architecture.Arm64;

    /// <summary>Hôte réel : accès Windows sous Windows, <see cref="None"/> ailleurs. Ne lève pas d'exception.</summary>
    public static ToolProbe ForCurrentHost() => OperatingSystem.IsWindows() ? WindowsHost.Create() : None;

    /// <summary>Accès réels à un hôte Windows ; toute erreur d'accès est convertie en « introuvable ».</summary>
    [SupportedOSPlatform("windows")]
    private static class WindowsHost
    {
        public static ToolProbe Create() => new()
        {
            FileExists = SafeFileExists,
            DirectoryExists = SafeDirectoryExists,
            GetFileVersion = ReadFileVersion,
            ReadMachineString = ReadMachineValue,
            GetMachineSubKeyNames = ReadMachineSubKeyNames,
            SystemRoot = FirstNonEmpty(
                SafeFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetEnvironmentVariable("SystemRoot")),
            ProgramFilesX86 = FirstNonEmpty(
                SafeFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                Environment.GetEnvironmentVariable("ProgramFiles")),
            OSArchitecture = RuntimeInformation.OSArchitecture,
            Is64BitProcess = Environment.Is64BitProcess,
        };

        private static bool SafeFileExists(string path)
        {
            try
            {
                return File.Exists(path);
            }
            catch (Exception ex) when (IsAccessError(ex))
            {
                return false;
            }
        }

        private static bool SafeDirectoryExists(string path)
        {
            try
            {
                return Directory.Exists(path);
            }
            catch (Exception ex) when (IsAccessError(ex))
            {
                return false;
            }
        }

        private static Version? ReadFileVersion(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                var info = FileVersionInfo.GetVersionInfo(path);
                if (info.FileMajorPart == 0 && info.FileMinorPart == 0 && info.FileBuildPart == 0 && info.FilePrivatePart == 0)
                {
                    return null;
                }

                return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
            }
            catch (Exception ex) when (IsAccessError(ex))
            {
                return null;
            }
        }

        private static string? ReadMachineValue(string keyPath, string valueName)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var key = root.OpenSubKey(keyPath, writable: false);
                return key?.GetValue(valueName) as string;
            }
            catch (Exception ex) when (IsAccessError(ex))
            {
                return null;
            }
        }

        private static IReadOnlyList<string> ReadMachineSubKeyNames(string keyPath)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var key = root.OpenSubKey(keyPath, writable: false);
                return key?.GetSubKeyNames() ?? [];
            }
            catch (Exception ex) when (IsAccessError(ex))
            {
                return [];
            }
        }

        private static string? SafeFolderPath(Environment.SpecialFolder folder)
        {
            try
            {
                return Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            }
            catch (Exception ex) when (IsAccessError(ex))
            {
                return null;
            }
        }

        private static string? FirstNonEmpty(params string?[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

        private static bool IsAccessError(Exception ex) =>
            ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException
                or ObjectDisposedException;
    }
}
