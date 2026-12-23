using System.Text.Json.Serialization;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;

namespace Ntlike.Core.Catalog.Linux;

/// <summary>Listes de noms par distribution : <c>debian</c>, <c>ubuntu</c>, <c>fedora</c>, <c>rhel</c>, <c>suse</c>, <c>arch</c>.</summary>
public sealed class LinuxNames : Dictionary<string, List<string>>
{
    /// <summary>Noms pour une image ; à défaut de liste propre, Ubuntu prend celle de Debian et RHEL celle de Fedora.</summary>
    public IReadOnlyList<string> For(LinuxFamily family, string? distribution) =>
        Keys(family, distribution).Select(k => this.GetValueOrDefault(k)).OfType<List<string>>().FirstOrDefault() ?? [];

    private static new string[] Keys(LinuxFamily family, string? distribution) => family switch
    {
        LinuxFamily.RedHat => string.Equals(distribution, "fedora", StringComparison.OrdinalIgnoreCase) || distribution is null ? ["fedora"] : ["rhel", "fedora"],
        LinuxFamily.Suse => ["suse"],
        LinuxFamily.Arch => ["arch"],
        _ => string.Equals(distribution, "debian", StringComparison.OrdinalIgnoreCase) || distribution is null ? ["debian"] : ["ubuntu", "debian"],
    };
}

/// <summary>Groupe de paquets à retirer.</summary>
public sealed class LinuxRemovalGroup : CatalogEntry
{
    /// <summary>Motifs de paquets.</summary>
    public LinuxNames Packages { get; set; } = new();

    /// <summary>Sections deb dont tous les paquets partent.</summary>
    public List<string> Sections { get; set; } = new();

    /// <summary>Motifs gardés malgré <see cref="Packages"/>.</summary>
    public List<string> Keep { get; set; } = new();

    /// <summary>Paquets dont le retour est empêché.</summary>
    public List<string> Block { get; set; } = new();

    /// <summary>Snaps du groupe ; <c>*</c> = tous, snapd compris.</summary>
    public List<string> Snaps { get; set; } = new();

    /// <summary>Applications Flatpak du groupe ; <c>*</c> = toutes.</summary>
    public List<string> Flatpaks { get; set; } = new();

    /// <summary>Fichiers et dossiers effacés après le retrait.</summary>
    public List<string> Files { get; set; } = new();

    /// <summary>Fichiers effacés et refusés aux mises à jour ; <c>{l}</c> = toute langue non gardée.</summary>
    public List<string> Exclude { get; set; } = new();

    /// <summary>Exceptions à <see cref="Exclude"/>.</summary>
    public List<string> Include { get; set; } = new();

    /// <summary>Distributions concernées ; vide = toutes.</summary>
    public List<string> Only { get; set; } = new();

    /// <summary>Architectures concernées ; vide = toutes.</summary>
    public List<string> Architectures { get; set; } = new();

    /// <summary>Lignes de <see cref="LinuxPackageOptions.Remove"/> équivalentes pour une image.</summary>
    public IReadOnlyList<string> Patterns(LinuxFamily family, string? distribution) =>
        [.. Packages.For(family, distribution), .. Sections.Select(s => "section:" + s), .. Keep.Select(k => "!" + k)];

    /// <summary>Vrai si le groupe a un sens pour une image ; une valeur inconnue convient.</summary>
    public bool AppliesTo(LinuxFamily family, string? distribution, string? architecture) =>
        (Only.Count == 0 || distribution is null || (Only.Contains("ubuntu") ? family == LinuxFamily.Debian && distribution != "debian" : Only.Contains(distribution)))
        && (Architectures.Count == 0 || architecture is null || Architectures.Contains(architecture))
        && (Exclude.Count > 0 || Files.Count > 0 || Snaps.Count > 0 || Flatpaks.Count > 0 || Sections.Count > 0 || Packages.For(family, distribution).Count > 0);
}

/// <summary>Groupe de paquets à ajouter : bureau, serveur, outils.</summary>
public sealed class LinuxInstallGroup : CatalogEntry
{
    /// <summary>Paquets ; <c>@nom</c> = groupe de dnf.</summary>
    public LinuxNames Packages { get; set; } = new();

    /// <summary>Version complète, si elle diffère.</summary>
    public LinuxNames Full { get; set; } = new();

    /// <summary>Services mis en marche.</summary>
    public LinuxNames Services { get; set; } = new();

    /// <summary>Bureau complet : l'image démarre ensuite en mode graphique.</summary>
    [JsonIgnore]
    public bool IsDesktop => Category == "Bureaux";
}

/// <summary>Conséquence du retrait de paquets.</summary>
public sealed class LinuxPackageWarning : CatalogEntry
{
    public LinuxNames Packages { get; set; } = new();
}

/// <summary>Dépôt d'un éditeur, prêt à ajouter. Seule source des dépôts d'éditeurs : les logiciels du catalogue le désignent par son identifiant.</summary>
public sealed class LinuxVendorRepository : CatalogEntry
{
    /// <summary>Systèmes concernés, comme les nomment les éditeurs : <c>rhel</c>, <c>ubuntu 26.04</c> ; vide = tous.</summary>
    public List<string> Versions { get; set; } = new();

    public LinuxVendorSource? Deb { get; set; }

    public LinuxVendorSource? Rpm { get; set; }

    public LinuxVendorSource? Pacman { get; set; }

    /// <summary>Adresse d'un fichier <c>.flatpakrepo</c>.</summary>
    public string? Flatpak { get; set; }

    public LinuxVendorSource? For(LinuxFamily family) => family switch
    {
        LinuxFamily.RedHat or LinuxFamily.Suse => Rpm,
        LinuxFamily.Arch => Pacman,
        _ => Deb,
    };

    /// <summary>Vrai si le dépôt existe pour cette image ; une distribution ou une version inconnue convient.</summary>
    public bool AppliesTo(LinuxFamily family, string? distribution, string? version)
    {
        return For(family) is not null && Covers(Versions, family, distribution, version);
    }

    /// <summary>Vrai si l'image fait partie de ces systèmes ; une liste vide, une distribution ou une version inconnue convient.</summary>
    internal static bool Covers(List<string> systems, LinuxFamily family, string? distribution, string? version)
    {
        if (systems.Count == 0 || distribution is null)
        {
            return true;
        }

        var (name, release) = VendorSystem(family, distribution, version);
        return systems.Exists(v => v == name || (release is null ? v.StartsWith(name + " ", StringComparison.Ordinal) : v == $"{name} {release}"));
    }

    /// <summary>Dépôt du preset équivalent. Les jetons de l'adresse restent : le preset sert à d'autres images.</summary>
    /// <param name="distribution">Distribution et version, quand elles changent l'adresse ou la clé ; null = la plus récente.</param>
    public LinuxRepository? Create(LinuxFamily family, string? distribution = null, string? version = null)
    {
        if (For(family) is not { } source)
        {
            return null;
        }

        var (name, release) = VendorSystem(family, distribution, version);
        var variant = distribution is null ? null : source.Variants.Find(v => v.Systems.Contains(name) || v.Systems.Contains($"{name} {release}"));
        return new LinuxRepository
        {
            Name = Id,
            Url = variant?.Url ?? source.Url,
            Suite = source.Suite == "{codename}" ? null : source.Suite,
            Components = [.. source.Components],
            Architectures = family == LinuxFamily.Debian ? [.. source.Architectures] : [],
            Key = variant?.Key ?? source.Key,
            Fingerprint = variant?.Fingerprint ?? source.Fingerprint,
            Priority = source.Priority,
            BuildOnly = source.AddedByPackage,
        };
    }

    /// <summary>Nom et version qu'un éditeur donne au système : ceux de la distribution d'origine pour une dérivée.</summary>
    internal static (string Name, string? Release) VendorSystem(LinuxFamily family, string? distribution, string? version)
    {
        var major = version?.Split('.')[0];
        return (family, distribution) switch
        {
            (LinuxFamily.RedHat, _) => (distribution is "fedora" ? "fedora" : "rhel", major),
            (LinuxFamily.Suse, _) => ("opensuse", major),
            (LinuxFamily.Arch, _) => ("arch", null),
            (_, "debian" or "kali" or "raspbian" or "devuan" or "mx" or "parrot") => ("debian", major),
            (_, "linuxmint") => major switch { "21" => ("ubuntu", "22.04"), "22" => ("ubuntu", "24.04"), "23" => ("ubuntu", "26.04"), "6" => ("debian", "12"), "7" => ("debian", "13"), _ => ("ubuntu", null) },
            (_, "zorin") => ("ubuntu", major switch { "17" => "22.04", "18" => "24.04", _ => null }),
            (_, "elementary") => ("ubuntu", major switch { "7" => "22.04", "8" => "24.04", _ => null }),
            _ => ("ubuntu", version is null ? null : string.Join('.', version.Split('.').Take(2))),
        };
    }
}

/// <summary>Dépôt d'un éditeur pour une famille ; adresses avec <c>{id}</c>, <c>{version}</c> et <c>{codename}</c>.</summary>
public sealed class LinuxVendorSource
{
    public string Url { get; set; } = string.Empty;

    public string? Suite { get; set; }

    public List<string> Components { get; set; } = new();

    /// <summary>Architectures servies ; vide = non précisé.</summary>
    public List<string> Architectures { get; set; } = new();

    public string? Key { get; set; }

    /// <summary>Empreinte de la clé ; plusieurs séparées par une virgule quand l'éditeur en emploie plusieurs.</summary>
    public string? Fingerprint { get; set; }

    public int? Priority { get; set; }

    /// <summary>Fichier vide qui empêche les paquets de l'éditeur d'ajouter eux-mêmes ce dépôt une seconde fois.</summary>
    public string? EmptyFile { get; set; }

    /// <summary>Réponse debconf qui a le même effet.</summary>
    public string? Debconf { get; set; }

    /// <summary>Le paquet déclare lui-même ce dépôt, sans moyen de l'empêcher : le nôtre ne sert qu'à la construction, apt refuserait les deux.</summary>
    public bool AddedByPackage { get; set; }

    /// <summary>Ce qui change pour certains systèmes.</summary>
    public List<LinuxVendorVariant> Variants { get; set; } = new();
}

/// <summary>Adresse ou clé propre à certains systèmes (<c>rhel</c>, <c>ubuntu 24.04</c>) ; null = celle du dépôt.</summary>
public sealed class LinuxVendorVariant
{
    public List<string> Systems { get; set; } = new();

    public string? Url { get; set; }

    public string? Key { get; set; }

    public string? Fingerprint { get; set; }
}

/// <summary>Catalogues de paquets Linux (<c>Catalog/Linux</c>).</summary>
public sealed class LinuxPackageCatalog
{
    private static readonly Lazy<LinuxPackageCatalog> Loaded = new(Load);

    private LinuxPackageCatalog(GroupFile groups, WarningFile warnings, RepositoryFile repositories)
    {
        RemovalGroups = groups.Remove;
        InstallGroups = groups.Add;
        Warnings = warnings.Warnings;
        Repositories = repositories.Repositories;
    }

    public static LinuxPackageCatalog Default => Loaded.Value;

    public IReadOnlyList<LinuxRemovalGroup> RemovalGroups { get; }

    public IReadOnlyList<LinuxInstallGroup> InstallGroups { get; }

    public IReadOnlyList<LinuxPackageWarning> Warnings { get; }

    public IReadOnlyList<LinuxVendorRepository> Repositories { get; }

    public LinuxVendorRepository? Repository(string? id) => Repositories.FirstOrDefault(r => r.Id == id);

    public LinuxRemovalGroup? RemovalGroup(string id) => RemovalGroups.FirstOrDefault(g => g.Id == id);

    /// <summary>Groupe à ajouter, par identifiant ; <c>identifiant:full</c> désigne sa version complète.</summary>
    public (LinuxInstallGroup? Group, bool IsFull) InstallGroup(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        const string full = ":full";
        var isFull = id.EndsWith(full, StringComparison.Ordinal);
        var name = isFull ? id[..^full.Length] : id;
        return (InstallGroups.FirstOrDefault(g => g.Id == name), isFull);
    }

    private static LinuxPackageCatalog Load() => new(
        EmbeddedCatalog.Load<GroupFile>("Linux.groups.json"),
        EmbeddedCatalog.Load<WarningFile>("Linux.packages.json"),
        EmbeddedCatalog.Load<RepositoryFile>("Linux.repositories.json"));

    private sealed class GroupFile
    {
        public int SchemaVersion { get; set; }

        public List<LinuxRemovalGroup> Remove { get; set; } = new();

        public List<LinuxInstallGroup> Add { get; set; } = new();
    }

    private sealed class WarningFile
    {
        public int SchemaVersion { get; set; }

        public List<LinuxPackageWarning> Warnings { get; set; } = new();
    }

    private sealed class RepositoryFile
    {
        public int SchemaVersion { get; set; }

        public List<LinuxVendorRepository> Repositories { get; set; } = new();
    }
}
