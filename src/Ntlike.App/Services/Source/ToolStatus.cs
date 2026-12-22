using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Source;

/// <summary>État d'un outil utilisé par NTLike.</summary>
public enum ToolAvailability
{
    /// <summary>Disponible.</summary>
    Available,

    /// <summary>Absent, sans gêner l'essentiel (une solution de repli existe).</summary>
    Optional,

    /// <summary>Absent ou inutilisable : certaines opérations échoueront.</summary>
    Missing,

    /// <summary>Non vérifié (système autre que Windows).</summary>
    Unknown,
}

/// <summary>Un outil de la page « Espace de travail ».</summary>
/// <param name="Name">Nom affiché (ex. « DISM »).</param>
/// <param name="Availability">État.</param>
/// <param name="Summary">Version, origine ou conséquence de l'absence (français).</param>
/// <param name="Path">Chemin de l'outil, ou null.</param>
public sealed record ToolStatusItem(string Name, ToolAvailability Availability, string Summary, string? Path = null);

/// <summary>Outils retenus sur la machine et état de l'ADK.</summary>
/// <param name="Items">Outils, dans l'ordre d'affichage.</param>
/// <param name="IsAdkInstalled">Vrai si l'ADK est installé ; null si l'état est inconnu.</param>
/// <param name="AdkSummary">État de l'ADK en une phrase (français).</param>
public sealed record ToolStatusReport(IReadOnlyList<ToolStatusItem> Items, bool? IsAdkInstalled, string AdkSummary);

/// <summary>Droits du processus NTLike.</summary>
/// <param name="IsElevated">Vrai si NTLike s'exécute avec les droits d'administrateur.</param>
/// <param name="CanRestartElevated">Vrai si NTLike peut se relancer en administrateur (invite du contrôle de compte d'utilisateur).</param>
/// <param name="Description">Explication (français).</param>
public sealed record ElevationReport(bool IsElevated, bool CanRestartElevated, string Description);

/// <summary>
/// Outils et droits de la machine, pour la page « Espace de travail ». Ntlike.App ne référence pas la plateforme Windows :
/// l'hôte WPF fournit l'implémentation détaillée (ADK, versions, relance en administrateur).
/// </summary>
public interface IToolStatusProvider
{
    /// <summary>État des outils ; <paramref name="refresh"/> relit la machine (après l'installation de l'ADK, par exemple).</summary>
    ToolStatusReport GetTools(bool refresh = false);

    ElevationReport GetElevation();

    /// <summary>
    /// Lance une seconde instance de NTLike avec les droits d'administrateur.
    /// </summary>
    /// <returns>Faux si l'utilisateur a refusé l'invite du contrôle de compte d'utilisateur.</returns>
    /// <exception cref="InvalidOperationException">La relance n'est pas possible sur cette machine (message français).</exception>
    bool RestartElevated();
}

/// <summary>Dossier d'un ADK désigné par l'utilisateur (<see cref="AppSettings.AdkRoot"/>).</summary>
public static class AdkFolder
{
    /// <summary>Nom du dossier de l'ADK sous la racine des kits Windows.</summary>
    public const string Name = "Assessment and Deployment Kit";

    /// <summary>
    /// Racine des kits correspondant au dossier désigné, qui peut être cette racine ou le dossier « Assessment and Deployment Kit »
    /// lui-même.
    /// </summary>
    /// <param name="chosen">Dossier désigné, ou null.</param>
    /// <param name="directoryExists">Test d'existence d'un dossier.</param>
    /// <returns>Null si aucun dossier n'est désigné ou s'il ne contient pas l'ADK.</returns>
    public static string? FindKitsRoot(string? chosen, Func<string, bool> directoryExists)
    {
        ArgumentNullException.ThrowIfNull(directoryExists);
        if (string.IsNullOrWhiteSpace(chosen))
        {
            return null;
        }

        var root = WinPath.Normalize(chosen.Trim().Trim('"'));
        if (string.Equals(WinPath.GetFileName(root), Name, StringComparison.OrdinalIgnoreCase) && WinPath.GetDirectoryName(root) is { Length: > 0 } parent)
        {
            root = parent;
        }

        return WinPath.IsRooted(root) && directoryExists(WinPath.Combine(root, Name)) ? root : null;
    }
}

/// <summary>
/// Implémentation par défaut : ce que l'on sait des outils par <see cref="IToolLocator"/> et des droits par
/// <see cref="IHostEnvironment"/>, sans détail sur l'ADK ni relance en administrateur.
/// </summary>
public sealed class LocatorToolStatusProvider : IToolStatusProvider
{
    private readonly IToolLocator _tools;
    private readonly IHostEnvironment _host;

    public LocatorToolStatusProvider(IToolLocator tools, IHostEnvironment host)
    {
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    public ToolStatusReport GetTools(bool refresh = false)
    {
        var known = _host.IsWindows ? ToolAvailability.Available : ToolAvailability.Unknown;
        return new ToolStatusReport(
            [
                new ToolStatusItem("DISM", known, _tools.DismVersion is { } version ? $"Version {version}" : "Version inconnue", _tools.DismPath),
                new ToolStatusItem("Windows PowerShell", known, "Ouverture des ISO et scripts", _tools.PowerShellPath),
                OscdimgStatus(_tools.OscdimgPath),
                WinPEStatus(_tools.WinPEAddonPath),
            ],
            IsAdkInstalled: _tools.OscdimgPath is not null || _tools.WinPEAddonPath is not null ? true : null,
            AdkSummary: "L'ADK Windows fournit oscdimg (création d'ISO), un DISM plus récent et le module WinPE.");
    }

    public ElevationReport GetElevation() => new(
        _host.IsElevated,
        CanRestartElevated: false,
        HostRequirements.ExplainMissing(_host) ?? "NTLike s'exécute avec les droits d'administrateur.");

    public bool RestartElevated() =>
        throw new InvalidOperationException("Fermez NTLike, puis lancez-le avec « Exécuter en tant qu'administrateur ».");

    /// <summary>oscdimg : facultatif, NTLike sait créer un ISO avec les composants de Windows (IMAPI2).</summary>
    public static ToolStatusItem OscdimgStatus(string? path) => path is null
        ? new ToolStatusItem("oscdimg", ToolAvailability.Optional, "Absent : les ISO seront créés avec Windows (IMAPI2), plus lentement")
        : new ToolStatusItem("oscdimg", ToolAvailability.Available, "Création des ISO amorçables", path);

    /// <summary>Module WinPE : facultatif, le kit réseau peut partir du boot.wim du support.</summary>
    public static ToolStatusItem WinPEStatus(string? path) => path is null
        ? new ToolStatusItem("Module WinPE", ToolAvailability.Optional, "Absent : le kit réseau utilisera le boot.wim du support")
        : new ToolStatusItem("Module WinPE", ToolAvailability.Available, "Composants facultatifs de WinPE (PowerShell, réseau)", path);
}
