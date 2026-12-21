using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security;
using System.Security.Claims;
using System.Security.Principal;
using Ntlike.Core.Utilities;

namespace Ntlike.Platform.Windows;

/// <summary>Droits du processus courant au regard de DISM, qui exige un jeton administrateur élevé.</summary>
/// <param name="IsWindows">Vrai sous Windows (ailleurs, DISM n'est pas disponible et rien n'est vérifié).</param>
/// <param name="IsElevated">Vrai si le jeton contient le groupe Administrateurs actif (processus élevé ou UAC désactivé).</param>
/// <param name="CanElevate">
/// Vrai si le compte est administrateur mais que le jeton est filtré par le contrôle de compte d'utilisateur : une
/// relance « en tant qu'administrateur » suffit.
/// </param>
public sealed record ElevationStatus(bool IsWindows, bool IsElevated, bool CanElevate)
{
    /// <summary>Message français pour l'interface.</summary>
    public string Describe()
    {
        if (!IsWindows)
        {
            return "Système autre que Windows : DISM n'est pas disponible, l'élévation n'est pas vérifiée.";
        }

        if (IsElevated)
        {
            return "NTLike s'exécute avec les droits d'administrateur.";
        }

        return CanElevate
            ? "NTLike s'exécute sans élévation : relancez-le « en tant qu'administrateur » (contrôle de compte d'utilisateur) pour utiliser DISM."
            : "Le compte courant n'est pas administrateur : DISM exige un compte administrateur et un processus élevé.";
    }
}

/// <summary>Élévation (droits administrateur), requise par DISM.</summary>
public static class Elevation
{
    /// <summary>SID du groupe local Administrateurs (BUILTIN\Administrators).</summary>
    public const string AdministratorsSid = "S-1-5-32-544";

    /// <summary>
    /// Vrai si le processus courant est élevé (groupe Administrateurs actif dans le jeton) ; toujours faux hors Windows.
    /// Ne lève pas d'exception.
    /// </summary>
    public static bool IsElevated() => GetStatus().IsElevated;

    /// <summary>État détaillé (élevé, élévation possible par UAC). Ne lève pas d'exception.</summary>
    public static ElevationStatus GetStatus()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new ElevationStatus(IsWindows: false, IsElevated: false, CanElevate: false);
        }

        try
        {
            return ReadWindowsStatus();
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            return new ElevationStatus(IsWindows: true, IsElevated: false, CanElevate: false);
        }
    }

    /// <summary>
    /// Informations de démarrage pour relancer un programme avec élévation (verbe <c>runas</c> du shell, qui affiche
    /// l'invite du contrôle de compte d'utilisateur). Les arguments sont mis entre guillemets selon les règles Windows.
    /// Le processus n'est pas démarré ici.
    /// </summary>
    public static ProcessStartInfo CreateElevatedStartInfo(
        string executablePath,
        IEnumerable<string>? arguments = null,
        string? workingDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        var info = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = true,
            Verb = "runas",
            Arguments = arguments is null ? string.Empty : CommandLine.Join(arguments),
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            info.WorkingDirectory = workingDirectory;
        }

        return info;
    }

    [SupportedOSPlatform("windows")]
    private static ElevationStatus ReadWindowsStatus()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);

        // Jeton filtré par l'UAC : le groupe Administrateurs y figure en « refus uniquement » (deny-only).
        var canElevate = !elevated && identity.Claims.Any(claim =>
            claim.Type == ClaimTypes.DenyOnlySid
            && string.Equals(claim.Value, AdministratorsSid, StringComparison.OrdinalIgnoreCase));

        return new ElevationStatus(IsWindows: true, elevated, canElevate);
    }
}
