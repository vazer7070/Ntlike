using Ntlike.Core.Utilities;

namespace Ntlike.Core.Installed;

/// <summary>Programmes de Windows, par leur chemin complet : jamais ceux du dossier courant ou du PATH.</summary>
public static class HostTools
{
    /// <summary><c>System32</c> de cet ordinateur.</summary>
    public static string SystemDirectory { get; } = Environment.SystemDirectory is { Length: > 0 } folder ? folder : @"C:\Windows\System32";

    public static string Find(string name) => WinPath.Combine(SystemDirectory, name);
}
