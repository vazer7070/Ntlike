using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Tout ce qu'un preset demande de retirer d'une image : lignes de l'utilisateur et contenu des groupes du catalogue.</summary>
public sealed record LinuxRemovalRequest
{
    /// <summary>Groupe qui retire snapd.</summary>
    public const string SnapdGroup = "snapd";

    /// <summary>Groupe qui retire les langues non gardées.</summary>
    internal const string LanguagesGroup = "other-languages";

    /// <summary>Paquets sans lesquels les étapes suivantes échoueraient : leur retrait attend la fin. Même liste que <c>NTL_BASE_PACKAGES</c>.</summary>
    internal static readonly string[] BasePackages =
    [
        "bash", "bash-sh", "dash", "coreutils", "coreutils-from-uutils", "rust-coreutils", "coreutils-single", "coreutils-systemd", "grep", "sed", "gawk", "mawk",
        "findutils", "util-linux", "tar", "gzip", "xz", "dpkg", "apt", "debconf", "perl-base", "dnf", "dnf5", "yum", "rpm", "zypper", "libzypp", "pacman", "systemd",
        "passwd", "login", "shadow", "shadow-utils", "sudo", "ca-certificates", "locales", "glibc", "libc6", "libc-bin", "filesystem", "base-files",
    ];

    /// <summary>Groupes retirés qui ont un sens pour l'image.</summary>
    public IReadOnlyList<LinuxRemovalGroup> Groups { get; init; } = [];

    /// <summary>Lignes venues des groupes, appliquées avant celles de l'utilisateur.</summary>
    public IReadOnlyList<string> GroupLines { get; init; } = [];

    /// <summary>Lignes de l'utilisateur.</summary>
    public IReadOnlyList<string> Lines { get; init; } = [];

    /// <summary>Paquets retirés seuls.</summary>
    public IReadOnlyList<string> Alone { get; init; } = [];

    /// <summary>Paquets jamais retirés par conséquence.</summary>
    public IReadOnlyList<string> Keep { get; init; } = [];

    /// <summary>Langues que <c>{l}</c> ne désigne pas.</summary>
    public IReadOnlyList<string> Languages { get; init; } = [];

    public bool RemoveUnused { get; init; } = true;

    /// <summary>Paquets dont le retour est empêché.</summary>
    public IReadOnlyList<string> Block { get; init; } = [];

    /// <summary>Fichiers effacés après les paquets.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>Fichiers effacés et refusés aux mises à jour.</summary>
    public IReadOnlyList<string> Exclude { get; init; } = [];

    /// <summary>Exceptions à <see cref="Exclude"/>.</summary>
    public IReadOnlyList<string> Include { get; init; } = [];

    /// <summary>Snaps des groupes, en plus de ceux du preset ; vide si snapd part avec tous les siens.</summary>
    public IReadOnlyList<string> GroupSnaps { get; init; } = [];

    /// <summary>Applications Flatpak des groupes.</summary>
    public IReadOnlyList<string> GroupFlatpaks { get; init; } = [];

    /// <summary>snapd part avec tous les snaps.</summary>
    public bool RemovesSnapd => Groups.Any(g => g.Id == SnapdGroup);

    /// <summary>Vrai si des paquets sont demandés.</summary>
    public bool HasPackages => GroupLines.Count + Lines.Count + Alone.Count > 0;

    /// <summary>Demande d'un preset pour une image ; une valeur inconnue convient à tous les groupes.</summary>
    public static LinuxRemovalRequest Of(LinuxOptions options, LinuxFamily family, string? distribution = null, string? architecture = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var packages = options.Packages;
        var ids = options.Snaps.RemoveSnapd ? packages.RemoveGroups.Append(SnapdGroup) : packages.RemoveGroups;
        var groups = ids.Distinct(StringComparer.Ordinal).Select(LinuxPackageCatalog.Default.RemovalGroup).OfType<LinuxRemovalGroup>()
            .Where(g => g.AppliesTo(family, distribution, architecture)).ToList();
        var files = Clean(packages.ExcludeFiles);
        return new LinuxRemovalRequest
        {
            Groups = groups,
            GroupLines = All(g => g.Patterns(family, distribution)),
            Lines = Clean(packages.Remove),
            Alone = Clean(packages.RemoveOnly),
            Keep = Clean(packages.Keep),
            Languages = KeptLanguages(options),
            RemoveUnused = packages.RemoveUnused,
            Block = [.. All(g => g.Block).Concat(Clean(packages.Block)).Distinct(StringComparer.Ordinal)],
            Files = All(g => g.Files),
            Exclude = [.. All(g => g.Exclude).Concat(files.Where(f => f[0] != '!')).Distinct(StringComparer.Ordinal)],
            Include = [.. All(g => g.Include).Concat(files.Where(f => f[0] == '!').Select(f => f[1..].Trim())).Distinct(StringComparer.Ordinal)],
            GroupSnaps = groups.Any(g => g.Id == SnapdGroup) || family is not (LinuxFamily.Debian or LinuxFamily.Unknown) || distribution is "debian" or "linuxmint" ? [] : All(g => g.Snaps),
            GroupFlatpaks = All(g => g.Flatpaks),
        };

        List<string> All(Func<LinuxRemovalGroup, IEnumerable<string>> part) => groups.SelectMany(part).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>Langues gardées : celles du système et celles qui sont demandées.</summary>
    public static IReadOnlyList<string> KeptLanguages(LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return [.. new[] { options.Identity.Language }.Concat(options.Identity.Locales).Concat(options.Packages.Languages)
            .Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l!.Trim()).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Vrai si une ligne retire ce paquet par son nom ou un motif, sans lire l'image.</summary>
    public bool Names(string package)
    {
        ArgumentNullException.ThrowIfNull(package);
        return GroupLines.Concat(Lines).Concat(Alone).Select(l => new LinuxPackagePattern(l)).Any(p => p is { IsExcluded: false, IsSection: false } && p.Matches(package));
    }

    /// <summary>Vrai si une ligne peut viser un paquet qui vient avec le noyau d'Ubuntu : un installeur qui pose ce noyau le remettrait.</summary>
    internal bool ReachesKernel => GroupLines.Concat(Lines).Concat(Alone).Where(l => l[0] != '!').Any(l =>
        l[0] is '*' or '?' or '[' || l.StartsWith("section:", StringComparison.Ordinal) || l.StartsWith("linux-", StringComparison.Ordinal) || KernelCompanions.Any(new LinuxPackagePattern(l).Matches));

    /// <summary>Paquets demandés ou recommandés par les noyaux d'Ubuntu, de 20.04 à 26.04, en plus de ceux dont le nom commence par <c>linux-</c>.</summary>
    private static readonly string[] KernelCompanions =
    [
        "amd64-microcode", "bpfcc-tools", "bpftrace", "crda", "firmware-sof-signed", "hwdata", "ieee-data", "intel-microcode", "iucode-tool", "libbpfcc", "libc-dev-bin", "libc-devtools",
        "libc6-dev", "libclang-cpp18", "libclang1-18", "libcrypt-dev", "libllvm18", "manpages-dev", "python3-bpfcc", "python3-netaddr", "rpcsvc-proto", "thermald",
        "ubuntu-kernel-accessories", "wireless-regdb",
    ];

    /// <summary>Paquets qui partiront d'une image lue.</summary>
    public LinuxRemovalEffect Effect(LinuxPackageGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return graph.Effect(graph.Choose(GroupLines.Concat(Lines), Languages), graph.Choose(Alone, Languages), graph.Choose(Keep, Languages), RemoveUnused);
    }

    /// <summary>Arguments de <c>ntl_packages_remove</c>.</summary>
    internal List<string> Arguments(bool keepConfiguration)
    {
        var arguments = new List<string>();
        LinuxArguments.Add(arguments, "group", GroupLines);
        LinuxArguments.Add(arguments, "remove", Lines);
        LinuxArguments.Add(arguments, "alone", Alone);
        LinuxArguments.Add(arguments, "keep", Keep);
        LinuxArguments.Add(arguments, "language", Languages);
        LinuxArguments.Add(arguments, "unused", RemoveUnused ? null : "no");
        LinuxArguments.Add(arguments, "configuration", keepConfiguration ? "keep" : null);

        // Seule l'image dit ce qu'emporte un retrait : python3 part avec dnf. Ce qui atteint un paquet de base attend la dernière étape.
        LinuxArguments.Add(arguments, "last", "yes");
        return arguments;
    }

    private static List<string> Clean(IEnumerable<string?> lines) =>
        lines.Where(l => !string.IsNullOrWhiteSpace(l) && l.Trim() != "!").Select(l => l!.Trim()).Distinct(StringComparer.Ordinal).ToList();
}
