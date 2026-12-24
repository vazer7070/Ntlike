using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Ce qui part avec des paquets.</summary>
public sealed record LinuxRemovalEffect
{
    /// <summary>Paquets demandés présents dans l'image, retirés en entier.</summary>
    public IReadOnlyList<string> Asked { get; init; } = [];

    /// <summary>Paquets qui ne peuvent rester sans eux.</summary>
    public IReadOnlyList<string> Dependents { get; init; } = [];

    /// <summary>Paquets installés pour eux seuls.</summary>
    public IReadOnlyList<string> Unused { get; init; } = [];

    /// <summary>Paquets vidés mais encore connus du gestionnaire, pour que ce qui dépend d'eux reste.</summary>
    public IReadOnlyList<string> Alone { get; init; } = [];

    /// <summary>Espace libéré, en octets.</summary>
    public long Size { get; init; }

    public int Count => Asked.Count + Dependents.Count + Unused.Count + Alone.Count;

    /// <summary>Tout ce qui part.</summary>
    public IEnumerable<string> All => Asked.Concat(Dependents).Concat(Unused).Concat(Alone);
}

/// <summary>
/// Dépendances des paquets d'une image : calcule sans l'image ni son gestionnaire ce qu'un retrait emporte, comme <c>apt-get purge</c> et
/// <c>--autoremove</c>. Deux différences : un métapaquet retiré par son nom emporte tout ce qu'il était seul à demander ; un paquet de base
/// n'est jamais inutile.
/// </summary>
/// <remarks>Même calcul que <c>Templates/Linux/common/packages-effect.sh</c>, qui l'applique dans l'image.</remarks>
public sealed partial class LinuxPackageGraph
{
    private readonly Dictionary<string, LinuxPackage> _packages;

    /// <summary>Paquets dont une dépendance peut être satisfaite par la clé.</summary>
    private readonly Dictionary<string, List<LinuxPackage>> _users = new(StringComparer.Ordinal);

    private static readonly HashSet<string> Base = new(LinuxRemovalRequest.BasePackages, StringComparer.Ordinal);

    private readonly HashSet<string> _kernels;
    private readonly HashSet<string> _unusedBefore;

    /// <summary>
    /// Jamais inutiles : ceux de <c>/etc/apt/apt.conf.d/01autoremove</c>, et tout métapaquet de noyau (<c>linux-image-generic-hwe-24.04</c>), qui en
    /// apporte les mises à jour.
    /// </summary>
    [GeneratedRegex("^(firmware-linux.*|linux-firmware|linux-image-[a-z][a-z0-9.-]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex NeverUnused();

    [GeneratedRegex(@"^linux-image-([0-9]+\..*)$", RegexOptions.CultureInvariant)]
    private static partial Regex KernelImage();

    public LinuxPackageGraph(IEnumerable<LinuxPackage> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        _packages = new Dictionary<string, LinuxPackage>(StringComparer.Ordinal);
        foreach (var package in packages.OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            _packages.TryAdd(package.Name, package);
        }

        foreach (var package in _packages.Values)
        {
            foreach (var provider in package.Depends.SelectMany(g => g).Distinct(StringComparer.Ordinal))
            {
                if (!_users.TryGetValue(provider, out var users))
                {
                    _users.Add(provider, users = []);
                }

                users.Add(package);
            }
        }

        var versions = _packages.Keys.Select(n => KernelImage().Match(n)).Where(m => m.Success).Select(m => "-" + m.Groups[1].Value).ToList();
        _kernels = _packages.Keys.Where(n => versions.Any(v => IsKernelPart(n, v))).ToHashSet(StringComparer.Ordinal);
        _unusedBefore = Unused(new HashSet<string>(), new HashSet<string>(), []);
    }

    /// <summary>Paquets désignés par des lignes d'un preset, dans l'ordre : « ! » enlève ce que les précédentes ont choisi.</summary>
    public IReadOnlySet<string> Choose(IEnumerable<string> lines, IEnumerable<string>? keptLanguages = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var languages = keptLanguages?.ToList();
        var chosen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pattern in lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => new LinuxPackagePattern(l.Trim(), languages)))
        {
            var names = _packages.Values.Where(pattern.Matches).Select(p => p.Name);
            if (pattern.IsExcluded)
            {
                chosen.ExceptWith(names);
            }
            else
            {
                chosen.UnionWith(names);
            }
        }

        return chosen;
    }

    /// <summary>Effet du retrait de paquets, désignés par leur nom exact.</summary>
    /// <param name="asked">Paquets retirés avec ce qui dépend d'eux.</param>
    /// <param name="alone">Paquets retirés seuls ; l'emporte sur <paramref name="asked"/>.</param>
    /// <param name="keep">Paquets qui ne partent jamais par conséquence, avec tout ce dont ils ont besoin.</param>
    /// <param name="removeUnused">Compte aussi ce qui devient inutile.</param>
    public LinuxRemovalEffect Effect(IEnumerable<string> asked, IEnumerable<string>? alone = null, IEnumerable<string>? keep = null, bool removeUnused = true)
    {
        ArgumentNullException.ThrowIfNull(asked);
        var single = Known(alone);
        var chosen = Known(asked);
        chosen.ExceptWith(single);
        var wanted = Known(keep);
        wanted.ExceptWith(chosen);
        var kept = Protect(wanted, chosen, single);
        chosen.ExceptWith(single);

        var gone = new HashSet<string>(chosen, StringComparer.Ordinal);
        var pending = new Queue<string>(gone);
        while (pending.TryDequeue(out var name))
        {
            foreach (var user in _users.GetValueOrDefault(name) ?? [])
            {
                if (!gone.Contains(user.Name) && !kept.Contains(user.Name) && !single.Contains(user.Name) && user.Depends.Any(g => g.All(gone.Contains)))
                {
                    gone.Add(user.Name);
                    pending.Enqueue(user.Name);
                }
            }
        }

        var unused = removeUnused ? Unused(gone, chosen, wanted.Union(single)) : [];
        unused.ExceptWith(_unusedBefore);
        return new LinuxRemovalEffect
        {
            Asked = Sorted(chosen),
            Dependents = Sorted(gone.Except(chosen)),
            Unused = Sorted(unused),
            Alone = Sorted(single),
            Size = gone.Concat(unused).Concat(single).Sum(n => _packages[n].Size),
        };
    }

    private HashSet<string> Known(IEnumerable<string>? names) => (names ?? []).Where(_packages.ContainsKey).ToHashSet(StringComparer.Ordinal);

    /// <summary>Paquets à garder et ce dont ils ont besoin ; ce qu'ils exigent parmi les paquets demandés n'est plus retiré que seul.</summary>
    private HashSet<string> Protect(HashSet<string> wanted, HashSet<string> chosen, HashSet<string> single)
    {
        var kept = new HashSet<string>(wanted, StringComparer.Ordinal);
        var pending = new Queue<string>(Sorted(wanted));
        while (pending.TryDequeue(out var name))
        {
            foreach (var group in _packages[name].Depends)
            {
                if (group.Any(p => kept.Contains(p) || single.Contains(p)))
                {
                    continue;
                }

                if (group.FirstOrDefault(p => !chosen.Contains(p)) is { } provider)
                {
                    kept.Add(provider);
                    pending.Enqueue(provider);
                }
                else
                {
                    single.Add(group[0]);
                }
            }
        }

        return kept;
    }

    /// <summary>Paquets que plus rien de demandé ne retient.</summary>
    private HashSet<string> Unused(HashSet<string> gone, HashSet<string> asked, IEnumerable<string> wanted)
    {
        var seen = _packages.Values
            .Where(p => !gone.Contains(p.Name) && (!p.IsAutomatic || p.IsEssential || p.IsRequired || p.IsHeld || Base.Contains(p.Name) || _kernels.Contains(p.Name) || NeverUnused().IsMatch(p.Name)))
            .Select(p => p.Name).Concat(wanted).ToHashSet(StringComparer.Ordinal);

        // Un métapaquet qui part par conséquence laisse ce qu'il demandait ; retiré par son nom, il l'emporte.
        foreach (var package in gone.Where(n => !asked.Contains(n)).Select(n => _packages[n]).Where(p => p.IsMeta))
        {
            seen.UnionWith(package.Depends.Concat(package.Recommends).SelectMany(g => g).Where(n => !gone.Contains(n)));
        }

        var pending = new Queue<string>(seen);
        while (pending.TryDequeue(out var name))
        {
            var package = _packages[name];
            foreach (var next in package.Depends.Concat(package.Recommends).Concat(package.Suggests).SelectMany(g => g))
            {
                if (!gone.Contains(next) && seen.Add(next))
                {
                    pending.Enqueue(next);
                }
            }
        }

        return _packages.Keys.Where(n => !seen.Contains(n) && !gone.Contains(n)).ToHashSet(StringComparer.Ordinal);
    }

    private static bool IsKernelPart(string name, string version) => name.EndsWith(version, StringComparison.Ordinal) && name[..^version.Length] is var start
        && (start.StartsWith("linux-", StringComparison.Ordinal) || start.EndsWith("-modules", StringComparison.Ordinal) || start.EndsWith("-kernel", StringComparison.Ordinal));

    private static List<string> Sorted(IEnumerable<string> names) => names.Order(StringComparer.Ordinal).ToList();
}
