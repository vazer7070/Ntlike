using Ntlike.Platform.Windows;

namespace Ntlike.Cli;

/// <summary>Système hôte (système d'exploitation, droits, environnement, horloge), remplaçable dans les tests.</summary>
public interface IHostEnvironment
{
    /// <summary>Vrai sous Windows.</summary>
    bool IsWindows { get; }

    /// <summary>Droits du processus.</summary>
    ElevationStatus Elevation { get; }

    /// <summary>Date et heure courantes (journaux, noms de fichiers, horodatage des presets).</summary>
    DateTimeOffset Now { get; }

    /// <summary>Valeur d'une variable d'environnement, ou null.</summary>
    string? GetEnvironmentVariable(string name);

    /// <summary>
    /// Chemin local d'un chemin produit par le moteur (toujours au format Windows) ; null si cet emplacement n'est pas
    /// accessible depuis ce système (lettre de lecteur ou partage UNC hors de Windows).
    /// </summary>
    string? ToLocalPath(string path);
}

/// <summary>Système réel.</summary>
internal sealed class SystemHostEnvironment : IHostEnvironment
{
    private readonly Lazy<ElevationStatus> _elevation = new(Ntlike.Platform.Windows.Elevation.GetStatus);

    public bool IsWindows => OperatingSystem.IsWindows();

    public ElevationStatus Elevation => _elevation.Value;

    public DateTimeOffset Now => DateTimeOffset.Now;

    public string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public string? ToLocalPath(string path) => HostPaths.ToLocal(path);
}

/// <summary>Refus des opérations impossibles sur cet hôte, avec un message français et le code de sortie adapté.</summary>
internal static class HostRequirements
{
    /// <summary>Exige Windows.</summary>
    /// <param name="host">Système hôte.</param>
    /// <param name="operation">Opération, au début d'une phrase (ex. « Le montage d'une image »).</param>
    /// <param name="advice">Solution de remplacement, le cas échéant.</param>
    public static void RequireWindows(this IHostEnvironment host, string operation, string? advice = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!host.IsWindows)
        {
            throw new CliException(ExitCodes.WindowsRequired, $"{operation} n'est possible que sous Windows.", advice);
        }
    }

    /// <summary>Exige Windows et un processus élevé (DISM refuse sinon avec l'erreur 740).</summary>
    /// <param name="host">Système hôte.</param>
    /// <param name="operation">Opération, au début d'une phrase (ex. « Le montage d'une image »).</param>
    /// <param name="advice">Solution de remplacement hors Windows, le cas échéant.</param>
    public static void RequireElevatedWindows(this IHostEnvironment host, string operation, string? advice = null)
    {
        host.RequireWindows(operation, advice);
        if (!host.Elevation.IsElevated)
        {
            throw new CliException(ExitCodes.NotElevated, $"{operation} exige les droits d'administrateur.", host.Elevation.Describe());
        }
    }
}
