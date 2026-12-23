using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Packages.Databases;

/// <summary>Base de dpkg et d'apt, lue directement : ni dpkg ni l'image ne sont exécutés.</summary>
internal static partial class DpkgDatabase
{
    private const string StatusFile = "/var/lib/dpkg/status";

    /// <summary>Un fichier par paquet, dans les images réduites (« distroless »).</summary>
    private const string StatusFolder = "/var/lib/dpkg/status.d";

    /// <summary>« nom:arch (>= version) ».</summary>
    [GeneratedRegex(@"^\s*([a-z0-9][a-z0-9+.-]*)(?::[a-z0-9-]+)?(?:\s*\(\s*(<<|<=|=|>=|>>)\s*([^)\s]+)\s*\))?", RegexOptions.CultureInvariant)]
    private static partial Regex Dependency();

    public static bool Exists(ILinuxRoot root) => root.Find(StatusFile) is { Type: LinuxEntryType.File } || root.Find(StatusFolder) is { Type: LinuxEntryType.Directory };

    public static (string Architecture, IReadOnlyList<LinuxPackage> Packages) Read(ILinuxRoot root, CancellationToken cancellationToken)
    {
        var installed = Paragraphs(root.ReadText(StatusFile)).Where(p => p.GetValueOrDefault("Status", string.Empty).EndsWith(" installed", StringComparison.Ordinal)).ToList();
        if (installed.Count == 0)
        {
            installed = root.List(StatusFolder).Where(e => !e.Name.EndsWith(".md5sums", StringComparison.Ordinal))
                .SelectMany(e => Paragraphs(root.ReadText($"{StatusFolder}/{e.Name}"))).ToList();
        }

        installed.RemoveAll(p => !p.ContainsKey("Package"));
        var native = root.ReadText("/var/lib/dpkg/arch")?.Split('\n')[0].Trim() is { Length: > 0 } written ? written
            : installed.Select(Architecture).Where(a => a != "all").GroupBy(a => a).MaxBy(g => g.Count())?.Key ?? "all";
        var automatic = Paragraphs(root.ReadText("/var/lib/apt/extended_states"))
            .Where(p => p.GetValueOrDefault("Auto-Installed") == "1")
            .Select(p => (p.GetValueOrDefault("Package", string.Empty), p.GetValueOrDefault("Architecture", native)))
            .ToHashSet();
        var providers = new Dictionary<string, List<(string Name, string? Version)>>(StringComparer.Ordinal);
        foreach (var package in installed)
        {
            var key = Key(package, native);
            Provide(package["Package"], key, package.GetValueOrDefault("Version"));
            foreach (var provided in package.GetValueOrDefault("Provides", string.Empty).Split(','))
            {
                if (Dependency().Match(provided) is { Success: true } match)
                {
                    Provide(match.Groups[1].Value, key, match.Groups[3].Success ? match.Groups[3].Value : null);
                }
            }
        }

        var packages = new List<LinuxPackage>(installed.Count);
        foreach (var package in installed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Key(package, native);
            var architecture = Architecture(package);
            packages.Add(new LinuxPackage
            {
                Name = name,
                Version = package.GetValueOrDefault("Version", string.Empty),
                Architecture = architecture,
                Size = long.TryParse(package.GetValueOrDefault("Installed-Size"), out var kilobytes) ? kilobytes * 1024 : 0,
                Section = package.GetValueOrDefault("Section", string.Empty),
                Summary = package.GetValueOrDefault("Description", string.Empty).Split('\n')[0],
                IsAutomatic = automatic.Contains((package["Package"], architecture == "all" ? native : architecture)) || automatic.Contains((package["Package"], "all")),
                IsEssential = package.GetValueOrDefault("Essential") == "yes" || package.GetValueOrDefault("Protected") == "yes" || package.GetValueOrDefault("Important") == "yes",
                IsRequired = package.GetValueOrDefault("Priority") == "required",
                IsHeld = package.GetValueOrDefault("Status", string.Empty).StartsWith("hold", StringComparison.Ordinal),
                Depends = Groups(name, package.GetValueOrDefault("Pre-Depends"), package.GetValueOrDefault("Depends")),
                Recommends = Groups(name, package.GetValueOrDefault("Recommends")),
                Suggests = Groups(name, package.GetValueOrDefault("Suggests")),
            });
        }

        return (native, packages);

        void Provide(string name, string provider, string? version)
        {
            if (!providers.TryGetValue(name, out var list))
            {
                providers.Add(name, list = []);
            }

            list.Add((provider, version));
        }

        IReadOnlyList<IReadOnlyList<string>> Groups(string self, params string?[] fields)
        {
            var groups = new DependencyGroups(self);
            foreach (var dependency in fields.OfType<string>().SelectMany(f => f.Split(',')))
            {
                var found = new List<string>();
                foreach (var choice in dependency.Split('|'))
                {
                    if (Dependency().Match(choice) is { Success: true } match && providers.TryGetValue(match.Groups[1].Value, out var candidates))
                    {
                        found.AddRange(candidates
                            .Where(c => !found.Contains(c.Name) && DebianVersion.Satisfies(c.Version, match.Groups[2].Value, match.Groups[3].Value))
                            .Select(c => c.Name));
                    }
                }

                groups.Add(found);
            }

            return groups.ToList();
        }
    }

    /// <summary>Paquet de chaque fichier voulu, d'après les listes de dpkg.</summary>
    public static Dictionary<string, string> Owners(ILinuxRoot root, string native, Func<string, bool> isWanted, CancellationToken cancellationToken)
    {
        const string folder = "/var/lib/dpkg/info";
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in root.List(folder).Where(e => e.Name.EndsWith(".list", StringComparison.Ordinal)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = entry.Name[..^5];
            name = name.EndsWith(":" + native, StringComparison.Ordinal) ? name[..^(native.Length + 1)] : name;
            using var reader = new StreamReader(root.OpenRead($"{folder}/{entry.Name}"));
            while (reader.ReadLine() is { } line)
            {
                if (isWanted(line))
                {
                    owners.TryAdd(line, name);
                }
            }
        }

        return owners;
    }

    /// <summary>Fiches « Champ: valeur » séparées par une ligne vide ; une ligne qui commence par un espace continue le champ.</summary>
    internal static IEnumerable<Dictionary<string, string>> Paragraphs(string? text)
    {
        var current = new Dictionary<string, string>(StringComparer.Ordinal);
        string? field = null;
        using var reader = new StringReader(text ?? string.Empty);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
            {
                if (current.Count > 0)
                {
                    yield return current;
                    current = new Dictionary<string, string>(StringComparer.Ordinal);
                }

                field = null;
            }
            else if (line[0] is ' ' or '\t')
            {
                if (field is not null)
                {
                    current[field] += "\n" + line;
                }
            }
            else if (line.IndexOf(':', StringComparison.Ordinal) is var colon and > 0)
            {
                field = line[..colon];
                current[field] = line[(colon + 1)..].Trim();
            }
        }

        if (current.Count > 0)
        {
            yield return current;
        }
    }

    private static string Architecture(Dictionary<string, string> package) => package.GetValueOrDefault("Architecture", "all");

    private static string Key(Dictionary<string, string> package, string native) =>
        Architecture(package) is var architecture && (architecture == "all" || architecture == native) ? package["Package"] : $"{package["Package"]}:{architecture}";
}

/// <summary>Dépendances d'un paquet : sans les listes vides, celles qu'il satisfait lui-même et les doublons.</summary>
internal sealed class DependencyGroups(string self)
{
    private readonly List<IReadOnlyList<string>> _groups = [];
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);

    public void Add(IReadOnlyList<string> providers)
    {
        if (providers.Count > 0 && !providers.Contains(self) && _known.Add(string.Join('|', providers)))
        {
            _groups.Add(providers);
        }
    }

    public IReadOnlyList<IReadOnlyList<string>> ToList() => _groups;
}
