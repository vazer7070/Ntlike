using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages.Databases;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Dépôt déclaré dans une image.</summary>
/// <param name="Id">Section du fichier (rpm, pacman), ou nom du fichier (deb).</param>
/// <param name="File">Fichier qui le déclare.</param>
/// <param name="Address">Adresse, ou liste de miroirs.</param>
public sealed record LinuxInstalledRepository(string Id, string File, string Address)
{
    /// <summary>Nom long, ou null.</summary>
    public string? Name { get; init; }

    /// <summary>Suites d'un dépôt deb.</summary>
    public IReadOnlyList<string> Suites { get; init; } = [];

    /// <summary>Sections d'un dépôt deb.</summary>
    public IReadOnlyList<string> Components { get; init; } = [];

    public bool IsEnabled { get; init; } = true;

    /// <summary>Ligne de <see cref="LinuxRepositoryOptions.Remove"/> qui désigne ce dépôt ; pour rpm, avec ceux du fichier de même nom.</summary>
    public string Pattern { get; init; } = Id;

    /// <summary>Vrai si une ligne de <c>remove</c>, de <c>disable</c> ou de <c>enable</c> désigne ce dépôt, comme <c>ntl_repositories_change</c>.</summary>
    public bool IsMatch(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var name = File[(File.LastIndexOf('/') + 1)..];
        if (File != LinuxRepositoryInventory.PacmanFile && (Matches(name[..Math.Max(name.LastIndexOf('.'), 0)], line, true) || Matches(name, line, true)))
        {
            return true;
        }

        var text = line.StartsWith("ppa:", StringComparison.Ordinal) ? $"/{line[4..]}/" : line;
        return Matches(Id, line, true) || (text.Length > 3 && text.AsSpan().IndexOfAny("./:*") >= 0 && Matches(Address + "/", text, false));
    }

    private static bool Matches(string text, string pattern, bool isWhole)
    {
        var expression = Regex.Escape(pattern).Replace(@"\*", ".*", StringComparison.Ordinal).Replace(@"\?", ".", StringComparison.Ordinal);
        return Regex.IsMatch(text, isWhole ? $"^{expression}$" : expression, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }
}

/// <summary>Dépôts d'une image, lus dans ses fichiers : apt, dnf, zypper et pacman.</summary>
public static partial class LinuxRepositoryInventory
{
    internal const string PacmanFile = "/etc/pacman.conf";

    private const string AptFolder = "/etc/apt/sources.list.d";

    /// <summary>« deb [options] adresse suite sections… ».</summary>
    [GeneratedRegex(@"^\s*(#\s*)?deb\s+(?:\[[^\]]*\]\s*)?(cdrom:\[[^\]]*\]\S*|\S+:\S+)\s+(\S+)\s*([^#]*)", RegexOptions.CultureInvariant)]
    private static partial Regex AptLine();

    [GeneratedRegex(@"^#?\[([^\]]+)\]", RegexOptions.CultureInvariant)]
    private static partial Regex SectionLine();

    public static IReadOnlyList<LinuxInstalledRepository> Read(ILinuxRoot root, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        cancellationToken.ThrowIfCancellationRequested();
        var repositories = new List<LinuxInstalledRepository>();
        foreach (var file in Files(root, AptFolder, ".list", ".sources").Prepend("/etc/apt/sources.list"))
        {
            repositories.AddRange(file.EndsWith(".sources", StringComparison.Ordinal) ? Stanzas(root, file) : Lines(root, file));
        }

        var overrides = Files(root, "/etc/dnf/repos.override.d", ".repo").SelectMany(f => Sections(root, f)).ToLookup(s => s.Id, s => s.Fields);
        foreach (var file in new[] { "/etc/yum.repos.d", "/usr/share/dnf5/repos.d", "/etc/zypp/repos.d" }.SelectMany(f => Files(root, f, ".repo")))
        {
            foreach (var (id, fields, _) in Sections(root, file).Where(s => s.Id != "main"))
            {
                var enabled = overrides[id].Select(f => f.GetValueOrDefault("enabled")).LastOrDefault(e => e is not null) ?? fields.GetValueOrDefault("enabled");
                repositories.Add(new LinuxInstalledRepository(id, file, Address(fields, "baseurl", "metalink", "mirrorlist")) { Name = fields.GetValueOrDefault("name"), IsEnabled = enabled is not ("0" or "false" or "no" or "off") });
            }
        }

        foreach (var (id, fields, isEnabled) in Sections(root, PacmanFile).Where(s => s.Id != "options"))
        {
            repositories.Add(new LinuxInstalledRepository(id, PacmanFile, Address(fields, "Server", "Include")) { IsEnabled = isEnabled });
        }

        return repositories;
    }

    private static IEnumerable<string> Files(ILinuxRoot root, string folder, params string[] extensions) => root.List(folder)
        .Where(e => extensions.Any(x => e.Name.EndsWith(x, StringComparison.Ordinal))).Select(e => $"{folder}/{e.Name}").Order(StringComparer.Ordinal);

    private static string Address(Dictionary<string, string> fields, params string[] names) =>
        names.Select(n => fields.GetValueOrDefault(n)).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? string.Empty;

    /// <summary>Fichier au format deb822.</summary>
    private static List<LinuxInstalledRepository> Stanzas(ILinuxRoot root, string file)
    {
        var text = string.Join('\n', (root.ReadText(file) ?? string.Empty).Split('\n').Where(l => !l.StartsWith('#')));
        var found = new List<LinuxInstalledRepository>();
        foreach (var fields in DpkgDatabase.Paragraphs(text).Select(p => new Dictionary<string, string>(p, StringComparer.OrdinalIgnoreCase)))
        {
            if (fields.TryGetValue("URIs", out var addresses) && Words(fields.GetValueOrDefault("Types", "deb")).Contains("deb"))
            {
                found.Add(new LinuxInstalledRepository(Bare(file), file, string.Join(' ', Words(addresses)))
                {
                    Suites = Words(fields.GetValueOrDefault("Suites")),
                    Components = Words(fields.GetValueOrDefault("Components")),
                    IsEnabled = fields.GetValueOrDefault("Enabled")?.ToLowerInvariant() is not ("no" or "false" or "0"),
                });
            }
        }

        return Distinct(found);
    }

    /// <summary>Fichier d'une ligne par suite ; les lignes d'une même adresse forment un dépôt.</summary>
    private static List<LinuxInstalledRepository> Lines(ILinuxRoot root, string file) => Distinct((root.ReadText(file) ?? string.Empty).Split('\n')
        .Select(l => AptLine().Match(l)).Where(m => m.Success && !(m.Groups[1].Success && m.Groups[2].Value.StartsWith("cdrom:", StringComparison.Ordinal)))
        .GroupBy(m => (Address: m.Groups[2].Value.TrimEnd('/'), IsEnabled: !m.Groups[1].Success))
        .Select(g => new LinuxInstalledRepository(Bare(file), file, g.Key.Address)
        {
            Suites = g.Select(m => m.Groups[3].Value).Distinct(StringComparer.Ordinal).ToList(),
            Components = g.SelectMany(m => Words(m.Groups[4].Value)).Distinct(StringComparer.Ordinal).ToList(),
            IsEnabled = g.Key.IsEnabled,
        })
        .ToList());

    /// <summary>Plusieurs dépôts dans un fichier : son nom les désignerait tous, l'adresse n'en désigne qu'un.</summary>
    private static List<LinuxInstalledRepository> Distinct(List<LinuxInstalledRepository> repositories) =>
        repositories.Count < 2 && repositories.All(r => r.File != "/etc/apt/sources.list") ? repositories
            : repositories.ConvertAll(r => r with { Pattern = r.Address.Split(' ')[0].TrimEnd('/') + "/" });

    /// <summary>Sections « [nom] » ; une section de pacman est désactivée par un « # » devant chaque ligne.</summary>
    private static IEnumerable<(string Id, Dictionary<string, string> Fields, bool IsEnabled)> Sections(ILinuxRoot root, string file)
    {
        (string Id, Dictionary<string, string> Fields, bool IsEnabled)? current = null;
        var isPacman = file == PacmanFile;
        foreach (var line in (root.ReadText(file) ?? string.Empty).Split('\n').Select(l => l.Trim()))
        {
            if (SectionLine().Match(line) is { Success: true } match && (isPacman || !line.StartsWith('#')))
            {
                if (current is { } finished)
                {
                    yield return finished;
                }

                current = (match.Groups[1].Value, new Dictionary<string, string>(StringComparer.Ordinal), !line.StartsWith('#'));
            }
            else if (current is { } open && (!line.StartsWith('#') || (isPacman && !open.IsEnabled)) && line.IndexOf('=', StringComparison.Ordinal) is var equals and > 0)
            {
                open.Fields.TryAdd(line[..equals].TrimStart('#').Trim(), line[(equals + 1)..].Trim());
            }
        }

        if (current is { } last)
        {
            yield return last;
        }
    }

    private static string Bare(string file) => file[(file.LastIndexOf('/') + 1)..] is var name && name.LastIndexOf('.') is var dot and > 0 ? name[..dot] : file;

    private static string[] Words(string? text) => (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}
