using Ntlike.Core.Catalog;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Linux.Services;
using Ntlike.Core.Linux.Settings;
using Ntlike.Core.Linux.Software;

namespace Ntlike.Cli.Commands.Catalog;

/// <summary>Catalogues Linux présentés par la ligne de commande.</summary>
internal static class LinuxCatalogs
{
    /// <summary>Distributions acceptées par <c>--distribution</c>.</summary>
    public const string Distributions = "ubuntu, debian, linuxmint, fedora, rhel, opensuse, arch";

    public static bool IsLinux(CatalogKind kind) => kind >= CatalogKind.LinuxSettings;

    /// <summary>Système désigné par <c>--distribution</c> (« ubuntu 24.04 ») ; null = aucun.</summary>
    /// <exception cref="CliException">Distribution inconnue.</exception>
    public static LinuxImageInfo? ParseDistribution(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var words = value.Trim().ToLowerInvariant().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var family = words[0] switch
        {
            "ubuntu" or "debian" or "linuxmint" or "zorin" or "elementary" or "pop" => LinuxFamily.Debian,
            "fedora" or "rhel" or "almalinux" or "rocky" or "centos" or "ol" => LinuxFamily.RedHat,
            "opensuse" or "suse" or "sles" => LinuxFamily.Suse,
            "arch" => LinuxFamily.Arch,
            _ => throw new CliException(ExitCodes.InvalidArguments, $"Distribution inconnue : « {value} ».", $"Valeurs : {Distributions}, suivies d'une version au besoin (« ubuntu 24.04 »)."),
        };
        return new LinuxImageInfo { Kind = LinuxImageKind.RootFileSystem, Family = family, Distribution = words[0], Version = words.Length > 1 ? words[1] : null };
    }

    /// <summary>Entrées d'un catalogue. Les paquets, dépôts et logiciels sont ceux de <paramref name="system"/>, à défaut ceux d'Ubuntu.</summary>
    /// <param name="kind">Catalogue Linux.</param>
    /// <param name="system">Système dont les entrées sont gardées ; null = toutes.</param>
    public static IReadOnlyList<CatalogItem> List(CatalogKind kind, LinuxImageInfo? system)
    {
        var family = system?.Family ?? LinuxFamily.Debian;
        var (distribution, version) = (system?.Distribution, system?.Version);
        var catalog = LinuxPackageCatalog.Default;
        return (kind switch
        {
            CatalogKind.LinuxSettings => LinuxSettingCatalog.Default.Settings
                .Where(s => system is null || s.Concerns(LinuxSettingCatalog.FamiliesOf(system)))
                .Select(s => Item(s, null, "linux.settings.apply", SettingValue(s))),
            CatalogKind.LinuxServices => LinuxServiceCatalog.Default.Services
                .Select(s => Item(s, string.Join(", ", s.Units), s.Mask ? "linux.services.mask" : "linux.services.disable", [.. s.Units])),
            CatalogKind.LinuxRemove => catalog.RemovalGroups
                .Where(g => system is null || g.AppliesTo(family, distribution, null))
                .Select(g => Item(g, null, "linux.packages.removeGroups", g.Id)),
            CatalogKind.LinuxInstall => catalog.InstallGroups
                .Where(g => system is null || g.Packages.For(family, distribution).Count > 0)
                .Select(g => Item(g, null, "linux.packages.installGroups", g.Id)),
            CatalogKind.LinuxRepositories => catalog.Repositories
                .Where(r => system is null || r.AppliesTo(family, distribution, version) || r.Flatpak is not null)
                .Select(r => Repository(r, family, distribution, version)),
            CatalogKind.LinuxSoftware => LinuxSoftwareCatalog.Entries
                .Where(e => system is null || LinuxSoftwareCatalog.Methods(e, system).Count > 0)
                .Select(e => Software(e, system)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        }).ToList();

        CatalogItem Item(CatalogEntry entry, string? reference, string path, params object[] values) => new(kind, entry, reference, path, values);
    }

    /// <summary>Paquets qu'une entrée retire ou ajoute sur ce système, à défaut sur Ubuntu.</summary>
    public static IReadOnlyList<string> Packages(CatalogEntry entry, LinuxImageInfo? system)
    {
        var (family, distribution) = (system?.Family ?? LinuxFamily.Debian, system is null ? "ubuntu" : system.Distribution);
        return entry switch
        {
            LinuxRemovalGroup group => group.Patterns(family, distribution),
            LinuxInstallGroup group => group.Packages.For(family, distribution),
            _ => [],
        };
    }

    /// <summary>Libellé français d'un moyen d'installation (identique à l'interface graphique).</summary>
    public static string MethodLabel(LinuxSoftwareMethod method) => method switch
    {
        LinuxSoftwareMethod.Distribution => "distribution",
        LinuxSoftwareMethod.Publisher => "dépôt de l'éditeur",
        LinuxSoftwareMethod.Download => "téléchargement",
        LinuxSoftwareMethod.Flatpak => "Flatpak",
        _ => "snap",
    };

    /// <summary>L'exemple est à remplacer : le catalogue n'a pas de valeur par défaut pour ces réglages.</summary>
    private static string SettingValue(LinuxSetting setting) => setting.Input is { } input ? $"{setting.Id}={input.Default ?? input.Example}" : setting.Id;

    private static CatalogItem Repository(LinuxVendorRepository repository, LinuxFamily family, string? distribution, string? version) =>
        repository.AppliesTo(family, distribution, version) && repository.Create(family, distribution, version) is { } value
            ? new CatalogItem(CatalogKind.LinuxRepositories, repository, value.Url, "linux.repositories.add", [value])
            : repository.Flatpak is { } address
                ? new CatalogItem(CatalogKind.LinuxRepositories, repository, address, "linux.flatpaks.remotes", [new LinuxFlatpakRemote { Name = repository.Id, Url = address }])
                : new CatalogItem(CatalogKind.LinuxRepositories, repository, (repository.Deb ?? repository.Rpm ?? repository.Pacman)?.Url, "linux.repositories.add", []);

    /// <summary>Un logiciel remplit plusieurs listes : dépôt de l'éditeur et paquets, ou logiciel hors dépôts.</summary>
    private static CatalogItem Software(LinuxSoftwareEntry entry, LinuxImageInfo? system)
    {
        var options = new LinuxOptions();
        if (LinuxSoftwareCatalog.Methods(entry, system) is [var method, ..])
        {
            LinuxSoftwareCatalog.Add(options, entry, method, system);
        }

        var writes = new List<CatalogWrite>
        {
            new("linux.packages.install", options.Packages.Install.ToList<object>()),
            new("linux.software.items", options.Software.Items.ToList<object>()),
            new("linux.repositories.add", options.Repositories.Add.ToList<object>()),
        }.FindAll(w => w.Values.Count > 0);
        var reference = options.Packages.Install.Count > 0 ? string.Join(", ", options.Packages.Install) : options.Software.Items.FirstOrDefault()?.Source;
        return new CatalogItem(CatalogKind.LinuxSoftware, entry, reference, writes.Count > 0 ? writes[0].Path : "linux.software.items", writes.Count > 0 ? writes[0].Values : [])
        {
            Also = writes.Skip(1).ToList(),
        };
    }
}
