using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;

namespace Ntlike.Core.Downloads.Linux;

/// <summary>Façon de lire un site.</summary>
public enum LinuxSiteKind
{
    /// <summary>Dossiers d'un serveur de fichiers : un par version.</summary>
    Folders,

    /// <summary>Une seule page qui mène à toutes les versions.</summary>
    Files,

    /// <summary><c>releases.json</c> de Fedora.</summary>
    Fedora,

    /// <summary>Liste des versions d'Arch Linux.</summary>
    Arch,

    /// <summary>Page d'un canal de NixOS.</summary>
    NixOs,

    /// <summary><c>file-info.json</c> de Manjaro.</summary>
    Manjaro,

    /// <summary>Description d'une image de Pop!_OS.</summary>
    PopOs,
}

/// <summary>Version connue d'avance : nom de code, dates, maintenance.</summary>
public sealed class LinuxKnownVersion
{
    /// <summary>Identifiant ; vaut aussi pour les versions qui le prolongent (<c>13</c> pour <c>13.3.0</c>).</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>Nom affiché ; null = <see cref="Version"/>.</summary>
    public string? Name { get; set; }

    public string? Codename { get; set; }

    public DateOnly? Date { get; set; }

    public DateOnly? End { get; set; }

    /// <summary>Maintenue longtemps.</summary>
    public bool Lts { get; set; }

    /// <summary>Place d'une version sans numéro : positive avant les autres, négative après.</summary>
    public int Order { get; set; }

    /// <summary>Repère pour les versions qui la prolongent : elle n'est pas proposée elle-même.</summary>
    public bool IsSeries { get; set; }
}

/// <summary>Édition reconnue dans un nom de fichier.</summary>
public sealed class LinuxEditionRule
{
    /// <summary>Expression rationnelle cherchée dans le chemin du fichier, sans tenir compte de la casse.</summary>
    public string Match { get; set; } = string.Empty;

    /// <summary>Nom affiché.</summary>
    public string Name { get; set; } = string.Empty;
}

/// <summary>Fichier dont l'adresse est connue sans liste.</summary>
public sealed class LinuxKnownFile
{
    /// <summary>Versions concernées ; null = toutes.</summary>
    public string? Only { get; set; }

    public string Address { get; set; } = string.Empty;

    /// <summary>Adresse de l'empreinte ; commence par un point pour un suffixe.</summary>
    public string? Checksum { get; set; }
}

/// <summary>
/// Site où lire des versions et des fichiers. Repères acceptés dans les adresses : <c>{name}</c> (nom du dossier de la version), <c>{version}</c>,
/// <c>{major}</c>, <c>{minor}</c>, <c>{codename}</c>, <c>{id}</c> (système).
/// </summary>
public sealed class LinuxSite
{
    public LinuxSiteKind Kind { get; set; }

    /// <summary>Page des versions ; null = versions connues d'avance.</summary>
    public string? Index { get; set; }

    /// <summary>Versions de <see cref="Index"/> : expression avec le groupe <c>version</c> ou <c>codename</c>.</summary>
    public string? Match { get; set; }

    /// <summary>Versions connues concernées, sans <see cref="Index"/> ; null = toutes.</summary>
    public string? Only { get; set; }

    /// <summary>Seulement la dernière version de chaque série.</summary>
    public bool Newest { get; set; }

    /// <summary>Dossiers d'une version, relatifs à <see cref="Index"/> ou complets.</summary>
    public List<string> Folders { get; set; } = new();

    /// <summary>Sous-dossiers à ouvrir ; null = aucun.</summary>
    public string? Into { get; set; }

    /// <summary>Fichiers à garder ; null = toutes les images.</summary>
    public string? Include { get; set; }

    public string? Exclude { get; set; }

    /// <summary>Fichiers proposés quand le site ne donne aucune liste lisible.</summary>
    public List<LinuxKnownFile> Files { get; set; } = new();

    /// <summary>Images de tous les jours : une version pas encore sortie y est proposée aussi.</summary>
    public bool Unreleased { get; set; }

    /// <summary>Contenu qui ne change plus : relu une fois par mois.</summary>
    public bool Archive { get; set; }

    /// <summary>D'où vient cette description, et si elle a été lue pour de vrai.</summary>
    public string Source { get; set; } = string.Empty;
}

/// <summary>Système et ses sources.</summary>
public sealed class LinuxSystemSource
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Page officielle.</summary>
    public string Page { get; set; } = string.Empty;

    /// <summary>Système dont les versions connues sont reprises.</summary>
    public string? VersionsOf { get; set; }

    public List<LinuxKnownVersion> Versions { get; set; } = new();

    /// <summary>Ensemble de sites commun à plusieurs systèmes.</summary>
    public string? Use { get; set; }

    public List<LinuxSite> Sites { get; set; } = new();

    /// <summary>Éditions ; la première qui convient l'emporte.</summary>
    public List<LinuxEditionRule> Editions { get; set; } = new();

    /// <summary>Éditions affichées d'abord ; les autres suivent dans l'ordre de <see cref="Editions"/>.</summary>
    public List<string> Order { get; set; } = new();

    /// <summary>Architecture des fichiers dont le nom n'en dit rien.</summary>
    public string? Architecture { get; set; }

    /// <summary>Fichiers proposés d'abord, par ordre de préférence.</summary>
    public List<string> Prefer { get; set; } = new();

    public string? Source { get; set; }

    internal LinuxDownloadSystem ToSystem() => new(Id, Name, Page, Sites.Count > 0);

    /// <summary>Fiche connue d'une version : la plus précise qui la nomme ou qu'elle prolonge.</summary>
    internal LinuxKnownVersion? Known(string version) =>
        Versions.Where(v => v.Version.Equals(version, StringComparison.OrdinalIgnoreCase) || version.StartsWith(v.Version + ".", StringComparison.OrdinalIgnoreCase)
                || version.StartsWith(v.Version + "-", StringComparison.OrdinalIgnoreCase))
            .MaxBy(v => v.Version.Length);
}

/// <summary>Catalogue des distributions (<c>Catalog/Linux/downloads.json</c>) : où lire, jamais quoi télécharger.</summary>
public sealed class LinuxDownloadSources
{
    private static readonly Lazy<LinuxDownloadSources> Loaded = new(static () => Parse(EmbeddedCatalog.ReadText("Linux.downloads.json")));

    /// <summary>Catalogue livré avec le programme.</summary>
    public static LinuxDownloadSources Default => Loaded.Value;

    /// <summary>Ensembles de sites partagés.</summary>
    public Dictionary<string, List<LinuxSite>> Shared { get; set; } = new();

    public List<LinuxSystemSource> Systems { get; set; } = new();

    /// <summary>Lit un catalogue et complète les systèmes qui en reprennent un autre.</summary>
    public static LinuxDownloadSources Parse(string json)
    {
        var sources = Serialization.NtlikeJson.Deserialize<LinuxDownloadSources>(json) ?? new LinuxDownloadSources();
        foreach (var system in sources.Systems)
        {
            if (system.Use is { } use)
            {
                system.Sites = [.. system.Sites, .. sources.Shared[use]];
            }

            if (system.VersionsOf is { } other)
            {
                system.Versions = [.. system.Versions, .. sources.Systems.Single(s => s.Id == other).Versions];
            }
        }

        return sources;
    }

    /// <summary>Remplace les repères d'une adresse.</summary>
    internal static string Expand(string template, string system, string version, string name, string? codename)
    {
        var parts = version.Split('.');
        return template.Replace("{name}", name, StringComparison.Ordinal)
            .Replace("{version}", version, StringComparison.Ordinal)
            .Replace("{major}", parts[0], StringComparison.Ordinal)
            .Replace("{minor}", parts.Length > 1 ? parts[1] : string.Empty, StringComparison.Ordinal)
            .Replace("{codename}", codename ?? string.Empty, StringComparison.Ordinal)
            .Replace("{id}", system, StringComparison.Ordinal);
    }

    internal static bool IsMatch(string? pattern, string text) =>
        pattern is null || Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}
