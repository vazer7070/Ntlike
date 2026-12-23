using System.Text.Json;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages.Databases;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Paquets, applications, snaps et flatpaks d'un système, lus dans ses fichiers sans rien exécuter.</summary>
public sealed partial class LinuxPackageInventory
{
    /// <summary>« runtime=org.gnome.Platform/x86_64/48 ».</summary>
    [GeneratedRegex(@"^runtime=(\S+)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex FlatpakRuntime();

    /// <summary>« NOM_RÉVISION.snap ».</summary>
    [GeneratedRegex(@"_(x?\d+)\.snap$", RegexOptions.CultureInvariant)]
    private static partial Regex SnapRevision();

    private LinuxPackageGraph? _graph;

    /// <summary>Famille de la base lue ; <see cref="LinuxFamily.Unknown"/> si aucune n'a pu l'être.</summary>
    public LinuxFamily Family { get; init; }

    /// <summary>Architecture du système, avec le nom de sa distribution (<c>amd64</c>, <c>x86_64</c>).</summary>
    public string Architecture { get; init; } = string.Empty;

    /// <summary>Paquets installés, triés par nom.</summary>
    public IReadOnlyList<LinuxPackage> Packages { get; init; } = [];

    /// <summary>Applications du menu, triées par nom.</summary>
    public IReadOnlyList<LinuxApplication> Applications { get; init; } = [];

    public IReadOnlyList<LinuxInstalledSnap> Snaps { get; init; } = [];

    public IReadOnlyList<LinuxInstalledFlatpak> Flatpaks { get; init; } = [];

    /// <summary>Faux si la base existe dans un format non lu (Berkeley DB de RHEL 8) ou si elle est abîmée.</summary>
    public bool IsRead => Family != LinuxFamily.Unknown;

    /// <summary>Dépendances des paquets, calculées à la première demande.</summary>
    public LinuxPackageGraph Graph => _graph ??= new LinuxPackageGraph(Packages);

    /// <summary>Lit tout ce qui est installé dans un système.</summary>
    /// <param name="root">Système.</param>
    /// <param name="language">Langue des noms d'applications.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static LinuxPackageInventory Read(ILinuxRoot root, string language = "fr", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(language);
        var (family, architecture, packages) = ReadPackages(root, cancellationToken);
        var snaps = ReadSnaps(root);
        cancellationToken.ThrowIfCancellationRequested();
        return new LinuxPackageInventory
        {
            Family = family,
            Architecture = architecture,
            Packages = packages.OrderBy(p => p.Name, StringComparer.Ordinal).ToList(),
            Applications = ReadApplications(root, family, architecture, language, cancellationToken),
            Snaps = snaps,
            Flatpaks = ReadFlatpaks(root, language, cancellationToken),
        };
    }

    private static (LinuxFamily, string, IReadOnlyList<LinuxPackage>) ReadPackages(ILinuxRoot root, CancellationToken cancellationToken)
    {
        try
        {
            if (DpkgDatabase.Exists(root))
            {
                var (architecture, packages) = DpkgDatabase.Read(root, cancellationToken);
                return (LinuxFamily.Debian, architecture, packages);
            }

            if (PacmanDatabase.Exists(root))
            {
                var (architecture, packages) = PacmanDatabase.Read(root, cancellationToken);
                return (LinuxFamily.Arch, architecture, packages);
            }

            if (RpmDatabase.Exists(root))
            {
                var (architecture, packages) = RpmDatabase.Read(root, cancellationToken);
                return (root.Find("/usr/bin/zypper") is not null || root.Find("/etc/zypp") is not null ? LinuxFamily.Suse : LinuxFamily.RedHat, architecture, packages);
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            // Base abîmée ou d'un format inconnu : la page le dit, et le preset reste entièrement modifiable.
        }

        return (LinuxFamily.Unknown, string.Empty, []);
    }

    private static List<LinuxApplication> ReadApplications(ILinuxRoot root, LinuxFamily family, string architecture, string language, CancellationToken cancellationToken)
    {
        const string folder = "/usr/share/applications", snapFolder = "/var/lib/snapd/desktop/applications";
        var translations = new Translations(root, language);
        var found = new List<(LinuxApplication Application, string Path)>();
        foreach (var directory in new[] { folder, snapFolder })
        {
            foreach (var entry in root.List(directory).Where(e => e.Name.EndsWith(".desktop", StringComparison.Ordinal)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fields = DesktopEntry(root.ReadText($"{directory}/{entry.Name}"));
                if (fields.GetValueOrDefault("Type", "Application") != "Application" || fields.GetValueOrDefault("Hidden") == "true" || !fields.ContainsKey("Name"))
                {
                    continue;
                }

                found.Add((new LinuxApplication(entry.Name, translations.Name(fields))
                {
                    IsHidden = fields.GetValueOrDefault("NoDisplay") == "true",
                    Snap = directory == snapFolder ? fields.GetValueOrDefault("X-SnapInstanceName") ?? entry.Name.Split('_')[0] : null,
                }, $"{directory}/{entry.Name}"));
            }
        }

        if (found.Count == 0)
        {
            return [];
        }

        var wanted = found.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var owners = family switch
        {
            LinuxFamily.Debian => DpkgDatabase.Owners(root, architecture, wanted.Contains, cancellationToken),
            LinuxFamily.Arch => PacmanDatabase.Owners(root, wanted.Contains, cancellationToken),
            LinuxFamily.RedHat or LinuxFamily.Suse => RpmDatabase.Owners(root, wanted.Contains, cancellationToken),
            _ => [],
        };
        return found.Select(f => f.Application with { Package = owners.GetValueOrDefault(f.Path) }).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Snaps de la graine, installés au premier démarrage, et snaps déjà installés.</summary>
    private static List<LinuxInstalledSnap> ReadSnaps(ILinuxRoot root)
    {
        const string seed = "/var/lib/snapd/seed";
        var snaps = new Dictionary<string, LinuxInstalledSnap>(StringComparer.Ordinal);
        foreach (var fields in LinuxSnapSeed.Read(root.ReadText(seed + "/seed.yaml")))
        {
            if (fields.GetValueOrDefault("name") is { Length: > 0 } name)
            {
                var file = fields.GetValueOrDefault("file") ?? string.Empty;
                snaps[name] = new LinuxInstalledSnap(name, root.Find($"{seed}/snaps/{file}")?.Size ?? 0)
                {
                    Channel = fields.GetValueOrDefault("channel"),
                    Revision = SnapRevision().Match(file) is { Success: true } match ? match.Groups[1].Value : null,
                    IsClassic = fields.GetValueOrDefault("classic") == "true",
                    IsSeeded = true,
                };
            }
        }

        try
        {
            using var state = JsonDocument.Parse(root.ReadText("/var/lib/snapd/state.json") ?? "{}");
            if (state.RootElement.TryGetProperty("data", out var data) && data.TryGetProperty("snaps", out var installed) && installed.ValueKind == JsonValueKind.Object)
            {
                foreach (var snap in installed.EnumerateObject().Where(s => !snaps.ContainsKey(s.Name)))
                {
                    var revision = snap.Value.TryGetProperty("current", out var current) ? current.ToString() : null;
                    snaps[snap.Name] = new LinuxInstalledSnap(snap.Name, root.Find($"/var/lib/snapd/snaps/{snap.Name}_{revision}.snap")?.Size ?? 0)
                    {
                        Channel = snap.Value.TryGetProperty("channel", out var channel) ? channel.GetString() : null,
                        Revision = revision,
                        IsClassic = snap.Value.TryGetProperty("classic", out var classic) && classic.ValueKind == JsonValueKind.True,
                    };
                }
            }
        }
        catch (JsonException)
        {
            // État abîmé : les snaps de la graine suffisent.
        }

        return snaps.Values.OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
    }

    private static List<LinuxInstalledFlatpak> ReadFlatpaks(ILinuxRoot root, string language, CancellationToken cancellationToken)
    {
        const string installation = "/var/lib/flatpak";
        var translations = new Translations(root, language);
        var flatpaks = new List<LinuxInstalledFlatpak>();
        foreach (var kind in new[] { "app", "runtime" })
        {
            foreach (var application in Folders($"{installation}/{kind}"))
            {
                foreach (var architecture in Folders($"{installation}/{kind}/{application}"))
                {
                    foreach (var branch in Folders($"{installation}/{kind}/{application}/{architecture}"))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var folder = $"{installation}/{kind}/{application}/{architecture}/{branch}";

                        // « active » est un lien vers le dossier de la version.
                        if (root.Find(folder + "/active", follow: false)?.LinkTarget is not { } active)
                        {
                            continue;
                        }

                        folder = active.StartsWith('/') ? active : $"{folder}/{active}";
                        var fields = DesktopEntry(root.ReadText($"{folder}/export/share/applications/{application}.desktop"));
                        flatpaks.Add(new LinuxInstalledFlatpak(application, root.Walk(folder).Sum(i => i.Entry.Size))
                        {
                            Name = fields.ContainsKey("Name") ? translations.Name(fields) : null,
                            Architecture = architecture,
                            Branch = branch,
                            IsRuntime = kind == "runtime",
                            Runtime = kind == "app" && FlatpakRuntime().Match(root.ReadText(folder + "/metadata") ?? string.Empty) is { Success: true } match ? match.Groups[1].Value : null,
                        });
                    }
                }
            }
        }

        return flatpaks;

        IEnumerable<string> Folders(string path) => root.List(path).Where(e => e.Type == LinuxEntryType.Directory).Select(e => e.Name);
    }

    /// <summary>Champs de la section « [Desktop Entry] ».</summary>
    private static Dictionary<string, string> DesktopEntry(string? text)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var isInside = false;
        foreach (var line in (text ?? string.Empty).Split('\n').Select(l => l.Trim()))
        {
            if (line is ['[', .., ']'])
            {
                isInside = line == "[Desktop Entry]";
            }
            else if (isInside && line is [not '#', ..] && line.IndexOf('=', StringComparison.Ordinal) is var equals and > 0)
            {
                fields.TryAdd(line[..equals].TrimEnd(), line[(equals + 1)..].TrimStart());
            }
        }

        return fields;
    }

    /// <summary>Traductions gettext livrées par l'image : Ubuntu retire celles des fichiers du menu.</summary>
    private sealed class Translations(ILinuxRoot root, string language)
    {
        private static readonly string[] Folders = ["/usr/share/locale-langpack", "/usr/share/locale"];
        private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _domains = new(StringComparer.Ordinal);

        public string Name(Dictionary<string, string> fields)
        {
            var name = fields.GetValueOrDefault("Name", string.Empty);
            return fields.TryGetValue($"Name[{language}]", out var written) ? written
                : (fields.GetValueOrDefault("X-Ubuntu-Gettext-Domain") ?? fields.GetValueOrDefault("X-GNOME-Gettext-Domain")) is { Length: > 0 } domain && Domain(domain).TryGetValue(name, out var translated) ? translated
                : name;
        }

        private IReadOnlyDictionary<string, string> Domain(string domain)
        {
            if (!_domains.TryGetValue(domain, out var messages))
            {
                messages = Folders.Select(f => $"{f}/{language}/LC_MESSAGES/{domain}.mo").FirstOrDefault(p => root.Find(p) is { Type: LinuxEntryType.File }) is { } path
                    ? Read(path)
                    : new Dictionary<string, string>();
                _domains.Add(domain, messages);
            }

            return messages;
        }

        private IReadOnlyDictionary<string, string> Read(string path)
        {
            using var stream = root.OpenRead(path);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return GettextCatalog.Read(memory.ToArray());
        }
    }
}
