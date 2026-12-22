using Ntlike.Core.Catalog;
using Ntlike.Core.Presets;

namespace Ntlike.Core.PostSetup;

/// <summary>Méthode d'installation choisie pour une entrée du catalogue de logiciels.</summary>
public enum SoftwareInstallMethod
{
    /// <summary>Paquet winget (<see cref="SoftwareCatalogEntry.WingetId"/>), téléchargé sur le poste.</summary>
    Winget,

    /// <summary>Paquet Chocolatey (<see cref="SoftwareCatalogEntry.ChocolateyId"/>), téléchargé sur le poste.</summary>
    Chocolatey,

    /// <summary>
    /// Installateur fourni par l'utilisateur (fichier local ou URL https) avec la recette silencieuse du catalogue
    /// (<see cref="SoftwareCatalogEntry.InstallerKind"/>, <see cref="SoftwareCatalogEntry.SilentArguments"/>).
    /// </summary>
    Installer,
}

/// <summary>Logiciel connu : identifiants de paquets et recette d'installation silencieuse vérifiée.</summary>
public sealed class SoftwareCatalogEntry : CatalogEntry
{
    /// <summary>Identifiant du paquet dans la source winget (ex. <c>7zip.7zip</c>).</summary>
    public string? WingetId { get; set; }

    /// <summary>Identifiant du paquet Chocolatey (ex. <c>7zip</c>).</summary>
    public string? ChocolateyId { get; set; }

    /// <summary>Type de l'installateur officiel (Msi ou Exe) ; null si aucune recette n'est connue.</summary>
    public SoftwareKind? InstallerKind { get; set; }

    /// <summary>
    /// Arguments silencieux de l'installateur officiel (Exe) ; pour un MSI, propriétés supplémentaires éventuelles (NTLike
    /// ajoute déjà <c>/qn /norestart</c>).
    /// </summary>
    public string? SilentArguments { get; set; }

    /// <summary>Codes de sortie de réussite de l'installateur ; null = valeur par défaut (0, 3010, 1641).</summary>
    public List<int>? SuccessExitCodes { get; set; }

    /// <summary>Site officiel (téléchargement de l'installateur).</summary>
    public string? Homepage { get; set; }

    /// <summary>Entrées du catalogue à installer avant celle-ci avec un installateur local (winget gère lui-même ses dépendances).</summary>
    public List<string> Requires { get; set; } = new();

    /// <summary>Le paquet ne s'installe que pour un utilisateur : <see cref="SoftwareCatalog.CreateItem(string, SoftwareInstallMethod, string?)"/>
    /// choisit la phase <see cref="PostSetupPhase.EveryUserFirstLogon"/>.</summary>
    public bool PerUser { get; set; }

    /// <summary>Indique si la méthode est disponible pour cette entrée.</summary>
    public bool Supports(SoftwareInstallMethod method) => method switch
    {
        SoftwareInstallMethod.Winget => !string.IsNullOrWhiteSpace(WingetId),
        SoftwareInstallMethod.Chocolatey => !string.IsNullOrWhiteSpace(ChocolateyId),
        SoftwareInstallMethod.Installer => InstallerKind is not null,
        _ => false,
    };
}

/// <summary>Catalogue intégré des logiciels (<c>Catalog/Data/software.json</c>) et création d'éléments de preset.</summary>
public static class SoftwareCatalog
{
    /// <summary>Nom du fichier de catalogue intégré.</summary>
    public const string FileName = "software.json";

    private static readonly Lazy<IReadOnlyList<SoftwareCatalogEntry>> LazyEntries =
        new(() => EmbeddedCatalog.Load<List<SoftwareCatalogEntry>>(FileName));

    /// <summary>Entrées du catalogue, dans l'ordre du fichier.</summary>
    public static IReadOnlyList<SoftwareCatalogEntry> Entries => LazyEntries.Value;

    /// <summary>Entrée d'identifiant <paramref name="id"/> (insensible à la casse), ou null.</summary>
    public static SoftwareCatalogEntry? Find(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : Entries.FirstOrDefault(e => string.Equals(e.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Crée un élément de preset à partir de l'entrée <paramref name="id"/>.</summary>
    /// <exception cref="KeyNotFoundException">Identifiant inconnu.</exception>
    public static SoftwareItem CreateItem(string id, SoftwareInstallMethod method, string? source = null) =>
        CreateItem(Find(id) ?? throw new KeyNotFoundException($"Logiciel inconnu dans le catalogue : {id}"), method, source);

    /// <summary>
    /// Crée un élément de preset (<see cref="SoftwareItem.CatalogId"/> renseigné) pour la méthode demandée. Pour
    /// <see cref="SoftwareInstallMethod.Installer"/>, <paramref name="source"/> désigne l'installateur (fichier local ou URL
    /// https) ; il est ignoré pour winget et Chocolatey.
    /// </summary>
    /// <exception cref="ArgumentException">Méthode non disponible pour cette entrée, ou source manquante.</exception>
    public static SoftwareItem CreateItem(SoftwareCatalogEntry entry, SoftwareInstallMethod method, string? source = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!entry.Supports(method))
        {
            throw new ArgumentException($"La méthode {method} n'est pas disponible pour « {entry.Name} ».", nameof(method));
        }

        var item = new SoftwareItem { Name = entry.Name, CatalogId = entry.Id };
        if (entry.PerUser)
        {
            item.Phase = PostSetupPhase.EveryUserFirstLogon;
        }

        switch (method)
        {
            case SoftwareInstallMethod.Winget:
                item.Kind = SoftwareKind.Winget;
                item.PackageId = entry.WingetId!.Trim();
                break;
            case SoftwareInstallMethod.Chocolatey:
                item.Kind = SoftwareKind.Chocolatey;
                item.PackageId = entry.ChocolateyId!.Trim();
                break;
            default:
                if (string.IsNullOrWhiteSpace(source))
                {
                    throw new ArgumentException($"Installateur de « {entry.Name} » obligatoire (fichier local ou URL https).", nameof(source));
                }

                item.Kind = entry.InstallerKind!.Value;
                item.Source = source.Trim();
                item.Arguments = string.IsNullOrWhiteSpace(entry.SilentArguments) ? null : entry.SilentArguments.Trim();
                if (entry.SuccessExitCodes is { Count: > 0 } codes)
                {
                    item.SuccessExitCodes = codes.Distinct().ToList();
                }

                break;
        }

        return item;
    }
}
