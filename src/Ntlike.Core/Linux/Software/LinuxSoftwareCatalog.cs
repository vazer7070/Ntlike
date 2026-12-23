using Ntlike.Core.Catalog;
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
    /// <summary>Paquets par distribution ou famille : <c>ubuntu</c>, <c>debian</c>, <c>fedora</c>, <c>rhel</c>, <c>suse</c>, <c>arch</c>.</summary>
    public Dictionary<string, List<string>> Packages { get; set; } = new();

    /// <summary>Dépôt de l'éditeur (<see cref="LinuxSoftwareRepository.Id"/>).</summary>
    public string? Repository { get; set; }

    public List<string> RepositoryPackages { get; set; } = new();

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

/// <summary>Dépôt d'un éditeur. Jetons des adresses : <c>{id}</c>, <c>{version}</c>, <c>{codename}</c> de l'image.</summary>
public sealed class LinuxSoftwareRepository : CatalogEntry
{
    public LinuxSoftwareChannel? Deb { get; set; }

    public LinuxSoftwareChannel? Rpm { get; set; }
}

/// <summary>Dépôt pour un format de paquets.</summary>
public sealed class LinuxSoftwareChannel
{
    public string Url { get; set; } = string.Empty;

    public string? Suite { get; set; }

    public List<string> Components { get; set; } = new();

    /// <summary>Architectures servies ; vide = non précisé.</summary>
    public List<string> Architectures { get; set; } = new();

    public List<LinuxSoftwareKey> Keys { get; set; } = new();

    public int? Priority { get; set; }

    /// <summary>Le paquet déclare lui-même ce dépôt : le nôtre ne reste pas dans l'image, où apt refuserait les deux.</summary>
    public bool AddedByPackage { get; set; }
}

/// <summary>Clé d'un dépôt.</summary>
public sealed class LinuxSoftwareKey
{
    public string Address { get; set; } = string.Empty;

    /// <summary>Empreinte, si l'éditeur la publie.</summary>
    public string? Fingerprint { get; set; }

    /// <summary>Systèmes signés par cette clé (<c>ubuntu 26.04</c>) ; vide = tous.</summary>
    public List<string> Systems { get; set; } = new();
}

/// <summary>Catalogue des logiciels Linux (<c>Catalog/Linux/software.json</c>). Choisir une entrée remplit des réglages explicites du preset.</summary>
public static class LinuxSoftwareCatalog
{
    private static readonly Lazy<Data> LazyData = new(() => EmbeddedCatalog.Load<Data>("Linux.software.json"));

    public static IReadOnlyList<LinuxSoftwareEntry> Entries => LazyData.Value.Software;

    public static IReadOnlyList<LinuxSoftwareRepository> Repositories => LazyData.Value.Repositories;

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
                var channel = Channel(entry, image)!;
                if (options.Repositories.Add.All(r => !string.Equals(r.Name, entry.Repository, StringComparison.OrdinalIgnoreCase)))
                {
                    options.Repositories.Add.Add(Repository(entry.Repository!, channel, image));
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

    private static LinuxRepository Repository(string name, LinuxSoftwareChannel channel, LinuxImageInfo? image) => new()
    {
        Name = name,
        Url = Expand(channel.Url, image),
        Suite = channel.Suite is null or "{codename}" ? null : Expand(channel.Suite, image),
        Components = [.. channel.Components],
        Key = (channel.Keys.FirstOrDefault(k => k.Systems.Contains(System(image), StringComparer.OrdinalIgnoreCase)) ?? channel.Keys.FirstOrDefault())?.Address is { } key ? Expand(key, image) : null,
        Priority = channel.Priority,
        BuildOnly = channel.AddedByPackage,
    };

    private static void Install(LinuxOptions options, IEnumerable<string> packages) =>
        options.Packages.Install.AddRange(packages.Where(p => !options.Packages.Install.Contains(p, StringComparer.Ordinal)).ToList());

    private static LinuxSoftwareChannel? Channel(LinuxSoftwareEntry entry, LinuxImageInfo? image)
    {
        var repository = Repositories.FirstOrDefault(r => r.Id == entry.Repository);
        return Family(image) switch
        {
            LinuxFamily.Debian => repository?.Deb,
            LinuxFamily.RedHat or LinuxFamily.Suse => repository?.Rpm,
            _ => null,
        };
    }

    private static bool Serves(LinuxSoftwareChannel channel, LinuxImageInfo? image) =>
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

    /// <summary>Nom que les éditeurs donnent au système : une distribution dérivée prend celui de son modèle.</summary>
    private static string Vendor(LinuxImageInfo? image) => Family(image) switch
    {
        LinuxFamily.RedHat => Distribution(image) == "fedora" ? "fedora" : "rhel",
        LinuxFamily.Suse => "opensuse",
        LinuxFamily.Arch => "arch",
        _ => Distribution(image) == "debian" ? "debian" : "ubuntu",
    };

    /// <summary>Version au format des éditeurs : <c>26.04</c>, <c>13</c>, <c>10</c>.</summary>
    private static string Version(LinuxImageInfo? image)
    {
        var parts = (image?.Version ?? "26.04").Split('.');
        return Vendor(image) == "ubuntu" && parts.Length > 1 ? parts[0] + "." + parts[1] : parts[0];
    }

    private static string System(LinuxImageInfo? image) => Vendor(image) + " " + Version(image);

    private static string Expand(string text, LinuxImageInfo? image) => text
        .Replace("{id}", Vendor(image), StringComparison.Ordinal)
        .Replace("{version}", Version(image), StringComparison.Ordinal)
        .Replace("{codename}", image?.Codename ?? "resolute", StringComparison.Ordinal);

    private sealed class Data
    {
        public List<LinuxSoftwareRepository> Repositories { get; set; } = new();

        public List<LinuxSoftwareEntry> Software { get; set; } = new();
    }
}
