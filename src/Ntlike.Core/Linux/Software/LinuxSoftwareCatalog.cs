using Ntlike.Core.Catalog;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;

namespace Ntlike.Core.Linux.Software;

/// <summary>Moyen d'installer un logiciel du catalogue Linux.</summary>
public enum LinuxSoftwareMethod
{
    /// <summary>Paquets de la distribution.</summary>
    Distribution,

    /// <summary>Dépôt de l'éditeur, puis ses paquets.</summary>
    Publisher,

    /// <summary>Paquet téléchargé chez l'éditeur.</summary>
    Download,

    Flatpak,

    Snap,
}

/// <summary>Logiciel connu du catalogue Linux.</summary>
public sealed class LinuxSoftwareEntry : CatalogEntry
{
    /// <summary>
    /// Paquets par distribution ou famille : <c>ubuntu</c>, <c>debian</c>, <c>fedora</c>, <c>rhel</c>, <c>suse</c>, <c>arch</c>. Un système de
    /// <see cref="LinuxVendorRepository.Versions"/> (<c>ubuntu 24.04</c>) passe avant ; sa liste est vide si cette version ne les fournit pas.
    /// </summary>
    public Dictionary<string, List<string>> Packages { get; set; } = new();

    /// <summary>Dépôt de l'éditeur (<see cref="LinuxPackageCatalog.Repositories"/>).</summary>
    public string? Repository { get; set; }

    public List<string> RepositoryPackages { get; set; } = new();

    /// <summary>Systèmes pour lesquels ce dépôt a ces paquets, comme <see cref="LinuxVendorRepository.Versions"/> ; vide = tous ceux du dépôt.</summary>
    public List<string> RepositorySystems { get; set; } = new();

    /// <summary>Identifiant sur Flathub.</summary>
    public string? Flatpak { get; set; }

    public LinuxSoftwareSnap? Snap { get; set; }

    /// <summary>Adresses fixes de la dernière version, par format : <c>deb</c>, <c>rpm</c>, <c>suse</c>.</summary>
    public Dictionary<string, string> Download { get; set; } = new();
}

/// <summary>Snap d'une entrée.</summary>
public sealed class LinuxSoftwareSnap
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Demande <c>--classic</c>.</summary>
    public bool Classic { get; set; }
}

/// <summary>Catalogue des logiciels Linux (<c>Catalog/Linux/software.json</c>). Choisir une entrée remplit des réglages explicites du preset.</summary>
public static class LinuxSoftwareCatalog
{
    private static readonly Lazy<Data> LazyData = new(() => EmbeddedCatalog.Load<Data>("Linux.software.json"));

    public static IReadOnlyList<LinuxSoftwareEntry> Entries => LazyData.Value.Software;

    public static LinuxSoftwareEntry? Find(string? id) => Entries.FirstOrDefault(e => string.Equals(e.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Moyens possibles pour une image, du plus simple au plus éloigné ; une image inconnue est supposée Ubuntu.</summary>
    public static IReadOnlyList<LinuxSoftwareMethod> Methods(LinuxSoftwareEntry entry, LinuxImageInfo? image)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var methods = new List<LinuxSoftwareMethod>();
        if (Packages(entry, image).Count > 0)
        {
            methods.Add(LinuxSoftwareMethod.Distribution);
        }

        if (Channel(entry, image) is { } channel && Serves(channel, image))
        {
            methods.Add(LinuxSoftwareMethod.Publisher);
        }

        if (Address(entry, image) is not null)
        {
            methods.Add(LinuxSoftwareMethod.Download);
        }

        if (!string.IsNullOrEmpty(entry.Flatpak))
        {
            methods.Add(LinuxSoftwareMethod.Flatpak);
        }

        if (entry.Snap is not null && Family(image) == LinuxFamily.Debian)
        {
            methods.Add(LinuxSoftwareMethod.Snap);
        }

        return methods;
    }

    /// <summary>Paquets de la distribution pour cette entrée ; vide si elle ne les fournit pas.</summary>
    public static IReadOnlyList<string> Packages(LinuxSoftwareEntry entry, LinuxImageInfo? image)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var distribution = Distribution(image);
        var (name, release) = LinuxVendorRepository.VendorSystem(Family(image), distribution, image?.Version);
        if (release is not null && entry.Packages.GetValueOrDefault($"{name} {release}") is { } versioned)
        {
            return versioned;
        }

        string[] keys = Family(image) switch
        {
            LinuxFamily.RedHat => [distribution == "fedora" ? "fedora" : "rhel"],
            LinuxFamily.Suse => ["suse"],
            LinuxFamily.Arch => ["arch"],
            _ => distribution == "debian" ? ["debian"] : ["ubuntu", "debian"],
        };
        return keys.Select(k => entry.Packages.GetValueOrDefault(k)).FirstOrDefault(p => p is not null) ?? [];
    }

    /// <summary>L'entrée est déjà dans le preset, par ce moyen ou un autre.</summary>
    public static bool IsChosen(LinuxOptions options, LinuxSoftwareEntry entry, LinuxImageInfo? image)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(entry);
        bool Installs(IReadOnlyList<string> packages) => packages.Count > 0 && packages.All(p => options.Packages.Install.Contains(p, StringComparer.Ordinal));
        return options.Software.Items.Any(i => string.Equals(i.CatalogId, entry.Id, StringComparison.OrdinalIgnoreCase))
            || Installs(Packages(entry, image))
            || (Channel(entry, image) is not null && Installs(entry.RepositoryPackages));
    }

    /// <summary>
    /// Écrit une entrée dans le preset : dépôt dans <c>linux.repositories</c> et paquets dans <c>linux.packages</c>, le reste dans
    /// <c>linux.software</c>. Ce qui y est déjà n'est pas répété.
    /// </summary>
    /// <exception cref="ArgumentException">Moyen impossible pour cette image.</exception>
    public static void Add(LinuxOptions options, LinuxSoftwareEntry entry, LinuxSoftwareMethod method, LinuxImageInfo? image)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Methods(entry, image).Contains(method))
        {
            throw new ArgumentException($"« {entry.Name} » ne s'installe pas ainsi sur cette image.", nameof(method));
        }

        switch (method)
        {
            case LinuxSoftwareMethod.Distribution:
                Install(options, Packages(entry, image));
                break;
            case LinuxSoftwareMethod.Publisher:
                if (options.Repositories.Add.All(r => r.Name != entry.Repository))
                {
                    options.Repositories.Add.Add(LinuxPackageCatalog.Default.Repository(entry.Repository)!.Create(Family(image), image?.Distribution, image?.Version)!);
                }

                Install(options, entry.RepositoryPackages);
                break;
            default:
                options.Software.Items.RemoveAll(i => string.Equals(i.CatalogId, entry.Id, StringComparison.OrdinalIgnoreCase));
                options.Software.Items.Add(Item(entry, method, image));
                break;
        }
    }

    private static LinuxSoftwareItem Item(LinuxSoftwareEntry entry, LinuxSoftwareMethod method, LinuxImageInfo? image) => method switch
    {
        LinuxSoftwareMethod.Snap => new LinuxSoftwareItem
        {
            Name = entry.Name,
            CatalogId = entry.Id,
            Kind = LinuxSoftwareKind.Snap,
            Source = entry.Snap!.Name,
            Arguments = entry.Snap.Classic ? "--classic" : null,
            Moment = Planning.LinuxMoment.FirstBoot,
        },
        LinuxSoftwareMethod.Flatpak => new LinuxSoftwareItem { Name = entry.Name, CatalogId = entry.Id, Kind = LinuxSoftwareKind.Flatpak, Source = "flathub:" + entry.Flatpak },
        _ => new LinuxSoftwareItem { Name = entry.Name, CatalogId = entry.Id, Kind = LinuxSoftwareKind.Package, Source = Address(entry, image)! },
    };

    private static void Install(LinuxOptions options, IEnumerable<string> packages) =>
        options.Packages.Install.AddRange(packages.Where(p => !options.Packages.Install.Contains(p, StringComparer.Ordinal)).ToList());

    /// <summary>Dépôt de l'éditeur fait pour cette image, ou null.</summary>
    private static LinuxVendorSource? Channel(LinuxSoftwareEntry entry, LinuxImageInfo? image) =>
        LinuxPackageCatalog.Default.Repository(entry.Repository) is { } repository && repository.AppliesTo(Family(image), image?.Distribution, image?.Version)
                && LinuxVendorRepository.Covers(entry.RepositorySystems, Family(image), image?.Distribution, image?.Version)
            ? repository.For(Family(image))
            : null;

    private static bool Serves(LinuxVendorSource channel, LinuxImageInfo? image) =>
        image?.Architecture is not { } architecture || channel.Architectures.Count == 0 || channel.Architectures.Contains(architecture, StringComparer.OrdinalIgnoreCase);

    private static string? Address(LinuxSoftwareEntry entry, LinuxImageInfo? image) => image?.Architecture is null or "amd64"
        ? Family(image) switch
        {
            LinuxFamily.Debian => entry.Download.GetValueOrDefault("deb"),
            LinuxFamily.RedHat => entry.Download.GetValueOrDefault("rpm"),
            LinuxFamily.Suse => entry.Download.GetValueOrDefault("suse") ?? entry.Download.GetValueOrDefault("rpm"),
            _ => null,
        }
        : null;

    private static LinuxFamily Family(LinuxImageInfo? image) => image?.Family is { } family and not LinuxFamily.Unknown ? family : LinuxFamily.Debian;

    private static string Distribution(LinuxImageInfo? image) => image?.Distribution?.ToLowerInvariant() ?? "ubuntu";

    private sealed class Data
    {
        public List<LinuxSoftwareEntry> Software { get; set; } = new();
    }
}
