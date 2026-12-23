using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Packages.Databases;

/// <summary>Base locale de pacman : un dossier par paquet, avec ses fichiers <c>desc</c> et <c>files</c>.</summary>
internal static class PacmanDatabase
{
    private const string Folder = "/var/lib/pacman/local";

    public static bool Exists(ILinuxRoot root) => root.Find(Folder) is { Type: LinuxEntryType.Directory };

    public static (string Architecture, IReadOnlyList<LinuxPackage> Packages) Read(ILinuxRoot root, CancellationToken cancellationToken)
    {
        var installed = new List<Dictionary<string, List<string>>>();
        foreach (var entry in root.List(Folder).Where(e => e.Type == LinuxEntryType.Directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var description = Sections(root.ReadText($"{Folder}/{entry.Name}/desc"));
            if (One(description, "NAME").Length > 0)
            {
                installed.Add(description);
            }
        }

        var providers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var package in installed)
        {
            var name = One(package, "NAME");
            foreach (var provided in Many(package, "PROVIDES").Select(Bare).Prepend(name).Distinct(StringComparer.Ordinal))
            {
                if (!providers.TryGetValue(provided, out var list))
                {
                    providers.Add(provided, list = []);
                }

                list.Add(name);
            }
        }

        var configuration = root.ReadText("/etc/pacman.conf");
        var ignored = Words(configuration, "IgnorePkg");
        var held = Words(configuration, "HoldPkg");
        var packages = installed.Select(package =>
        {
            var name = One(package, "NAME");
            return new LinuxPackage
            {
                Name = name,
                Version = One(package, "VERSION"),
                Architecture = One(package, "ARCH"),
                Size = long.TryParse(One(package, "SIZE"), out var size) ? size : 0,
                Section = string.Join(' ', Many(package, "GROUPS")),
                Summary = One(package, "DESC"),
                IsAutomatic = One(package, "REASON") == "1",
                IsEssential = held.Contains(name),
                IsHeld = ignored.Contains(name),
                Depends = Groups(name, Many(package, "DEPENDS")),
                Suggests = Groups(name, Many(package, "OPTDEPENDS").Select(d => d.Split(':')[0])),
            };
        }).ToList();
        return (packages.Select(p => p.Architecture).Where(a => a != "any").GroupBy(a => a).MaxBy(g => g.Count())?.Key ?? "any", packages);

        IReadOnlyList<IReadOnlyList<string>> Groups(string self, IEnumerable<string> dependencies)
        {
            var groups = new DependencyGroups(self);
            foreach (var dependency in dependencies)
            {
                groups.Add(providers.GetValueOrDefault(Bare(dependency)) ?? []);
            }

            return groups.ToList();
        }
    }

    public static Dictionary<string, string> Owners(ILinuxRoot root, Func<string, bool> isWanted, CancellationToken cancellationToken)
    {
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in root.List(Folder).Where(e => e.Type == LinuxEntryType.Directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // « nom-version-révision »
            var name = entry.Name[..Math.Max(0, entry.Name.LastIndexOf('-', Math.Max(0, entry.Name.LastIndexOf('-') - 1)))];
            foreach (var path in Many(Sections(root.ReadText($"{Folder}/{entry.Name}/files")), "FILES").Select(f => "/" + f).Where(isWanted))
            {
                owners.TryAdd(path, name);
            }
        }

        return owners;
    }

    private static Dictionary<string, List<string>> Sections(string? text)
    {
        var sections = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        List<string>? current = null;
        foreach (var line in (text ?? string.Empty).Split('\n'))
        {
            if (line is ['%', _, .., '%'])
            {
                sections[line.Trim('%')] = current = [];
            }
            else if (line.Length > 0)
            {
                current?.Add(line);
            }
        }

        return sections;
    }

    private static string One(Dictionary<string, List<string>> sections, string name) => sections.TryGetValue(name, out var values) && values.Count > 0 ? values[0] : string.Empty;

    private static List<string> Many(Dictionary<string, List<string>> sections, string name) => sections.GetValueOrDefault(name) ?? [];

    /// <summary>Dépendance sans sa version (<c>glibc>=2.40</c>).</summary>
    private static string Bare(string dependency) => dependency.Split('<', '>', '=')[0].Trim();

    /// <summary>Mots d'un réglage de <c>pacman.conf</c>, qui peut être écrit plusieurs fois.</summary>
    private static HashSet<string> Words(string? configuration, string key) => (configuration ?? string.Empty).Split('\n')
        .Select(l => l.Trim())
        .Where(l => l.StartsWith(key, StringComparison.Ordinal) && l[key.Length..].TrimStart() is ['=', ..])
        .SelectMany(l => l[(l.IndexOf('=', StringComparison.Ordinal) + 1)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        .ToHashSet(StringComparer.Ordinal);
}
