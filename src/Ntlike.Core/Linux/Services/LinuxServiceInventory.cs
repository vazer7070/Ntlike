using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Services;

/// <summary>État d'une unité dans l'image, comme <c>systemctl is-enabled</c>.</summary>
public enum LinuxUnitState
{
    /// <summary>démarrée par d'autres</summary>
    Static,

    /// <summary>activée</summary>
    Enabled,

    /// <summary>désactivée</summary>
    Disabled,

    /// <summary>bloquée</summary>
    Masked,
}

/// <summary>Unité systemd de l'image.</summary>
/// <param name="Name">Nom complet, avec <c>user/</c> pour une unité des sessions.</param>
/// <param name="State">État.</param>
public sealed record LinuxUnit(string Name, LinuxUnitState State)
{
    public string? Description { get; init; }

    /// <summary>Paquet qui la contient ; null s'il est inconnu.</summary>
    public string? Package { get; init; }

    /// <summary>Fichier de l'unité, le lien de blocage pour une unité absente et bloquée.</summary>
    public required string Path { get; init; }

    /// <summary>Autres noms (<c>dbus-org.bluez.service</c>).</summary>
    public IReadOnlyList<string> Aliases { get; init; } = [];

    /// <summary>Cibles, prises, minuteries, chemins et services D-Bus (<c>dbus:NOM</c>) qui la démarrent.</summary>
    public IReadOnlyList<string> StartedBy { get; init; } = [];

    /// <summary>Un complément (<c>NOM.d/*.conf</c>) existe dans <c>/etc</c>.</summary>
    public bool IsModified { get; init; }

    /// <summary>Genre (<c>service</c>, <c>timer</c>).</summary>
    public string Kind => Name[(Name.LastIndexOf('.') + 1)..];

    public bool IsUser => Name.StartsWith(LinuxUnitName.User, StringComparison.Ordinal);

    /// <summary>Modèle d'instances (<c>getty@.service</c>).</summary>
    public bool IsTemplate => Name.Contains("@.", StringComparison.Ordinal);
}

/// <summary>Unités systemd d'une image, lues dans ses fichiers sans lancer systemd.</summary>
public sealed partial class LinuxServiceInventory
{
    private static readonly string[] Folders = ["/etc/systemd/", "/usr/local/lib/systemd/", "/usr/lib/systemd/", "/lib/systemd/"];

    private static readonly string[] Kinds = [".service", ".socket", ".timer", ".path", ".target", ".mount", ".automount", ".swap", ".slice"];

    private static readonly string[] Relations = [".wants", ".requires", ".upholds"];

    private readonly Dictionary<string, LinuxUnit> _byName;

    private LinuxServiceInventory(List<LinuxUnit> units, string? defaultTarget)
    {
        Units = units;
        DefaultTarget = defaultTarget;
        _byName = units.ToDictionary(u => u.Name, StringComparer.Ordinal);
        foreach (var unit in units)
        {
            foreach (var alias in unit.Aliases)
            {
                _byName.TryAdd((unit.IsUser ? LinuxUnitName.User : string.Empty) + alias, unit);
            }
        }
    }

    /// <summary>Unités, triées par nom ; celles des sessions en dernier.</summary>
    public IReadOnlyList<LinuxUnit> Units { get; }

    /// <summary>Cible que le système démarre ; null si elle n'est pas fixée.</summary>
    public string? DefaultTarget { get; }

    /// <summary>Unité de ce nom ou de cet alias ; une instance donne son modèle si elle n'est pas connue.</summary>
    public LinuxUnit? Find(string name) =>
        _byName.GetValueOrDefault(LinuxUnitName.Full(name)) ?? (LinuxUnitName.Template(name) is { } template ? _byName.GetValueOrDefault(template) : null);

    /// <summary>Unités désignées par un nom ou un motif du preset.</summary>
    public IEnumerable<LinuxUnit> Match(string pattern) => LinuxUnitName.Problem(pattern) is not null
        ? []
        : LinuxUnitName.IsPattern(pattern) ? Units.Where(u => LinuxUnitName.Matches(pattern, u.Name)) : Find(pattern) is { } unit ? [unit] : [];

    /// <summary>Lit les unités du système et des sessions.</summary>
    /// <param name="root">Système racine.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static LinuxServiceInventory Read(ILinuxRoot root, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        var system = Scope(root, "system", cancellationToken);
        var user = Scope(root, "user", cancellationToken);
        var units = system.Concat(user.Select(u => u with { Name = LinuxUnitName.User + u.Name })).ToList();
        var packages = Packages(root, units.Select(u => u.Path).ToHashSet(StringComparer.Ordinal), cancellationToken);
        return new LinuxServiceInventory(
            units.Select(u => u with { Package = packages.GetValueOrDefault(u.Path) }).ToList(),
            Folders.Select(f => root.Find(f + "system/default.target", follow: false)).OfType<LinuxEntry>().FirstOrDefault()?.LinkTarget is { } target ? Last(target) : null);
    }

    /// <summary>Fichier retenu pour chaque nom, liens de blocage, alias et demandes des dossiers <c>*.wants</c>.</summary>
    private static List<LinuxUnit> Scope(ILinuxRoot root, string scope, CancellationToken cancellationToken)
    {
        var files = new Dictionary<string, (string Path, LinuxEntry Entry)>(StringComparer.Ordinal);
        var masked = new HashSet<string>(StringComparer.Ordinal);
        var aliases = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var enabled = new HashSet<string>(StringComparer.Ordinal);
        var started = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var modified = new HashSet<string>(StringComparer.Ordinal);
        var folders = Folders.Select(f => f + scope).ToList();
        if (root.Find("/lib", follow: false) is { Type: LinuxEntryType.Link })
        {
            folders.RemoveAt(folders.Count - 1);
        }

        foreach (var folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var local = folder.StartsWith("/etc/", StringComparison.Ordinal);
            foreach (var entry in root.List(folder))
            {
                var path = $"{folder}/{entry.Name}";
                if (Relations.FirstOrDefault(r => entry.Name.EndsWith(r, StringComparison.Ordinal)) is { } relation)
                {
                    foreach (var wanted in root.List(path))
                    {
                        Add(started, wanted.Name, entry.Name[..^relation.Length]);
                        if (local)
                        {
                            enabled.Add(wanted.Name);
                            if (wanted.LinkTarget is { } real)
                            {
                                enabled.Add(Last(real));
                            }
                        }
                    }
                }
                else if (entry.Name.EndsWith(".d", StringComparison.Ordinal) && local && IsUnit(entry.Name[..^2]))
                {
                    modified.Add(entry.Name[..^2]);
                }
                else if (IsUnit(entry.Name) && entry.Type != LinuxEntryType.Directory)
                {
                    if (entry is { Type: LinuxEntryType.Link, LinkTarget: { } target })
                    {
                        if (target == "/dev/null")
                        {
                            if (!files.ContainsKey(entry.Name))
                            {
                                masked.Add(entry.Name);
                            }

                            continue;
                        }

                        if (Last(target) != entry.Name)
                        {
                            // Alias, ou instance posée par son modèle.
                            Add(aliases, Last(target), entry.Name);
                            if (local)
                            {
                                enabled.Add(Last(target));
                            }

                            continue;
                        }
                    }

                    files.TryAdd(entry.Name, (path, entry));
                }
            }
        }

        var texts = files.ToDictionary(f => f.Key, f => Parse(root.ReadText(f.Value.Path) ?? string.Empty), StringComparer.Ordinal);
        cancellationToken.ThrowIfCancellationRequested();
        ReadActivation(root, scope, texts, aliases, started);
        var units = files.Select(file =>
        {
            var name = file.Key;
            var text = texts[name];
            var state = masked.Contains(name) || (file.Value.Entry is { Type: LinuxEntryType.File, Size: 0 }) ? LinuxUnitState.Masked
                : enabled.Contains(name) || (LinuxUnitName.Template(name) is null && name.Contains("@.", StringComparison.Ordinal) && enabled.Any(e => LinuxUnitName.Template(e) == name)) ? LinuxUnitState.Enabled
                : text.Installs ? LinuxUnitState.Disabled : LinuxUnitState.Static;
            return new LinuxUnit(name, state)
            {
                Path = file.Value.Path,
                Description = text.Description,
                Aliases = aliases.TryGetValue(name, out var names) ? [.. names] : [],
                StartedBy = started.TryGetValue(name, out var by) ? [.. by] : [],
                IsModified = modified.Contains(name),
            };
        });
        return units
            .Concat(masked.Where(m => !files.ContainsKey(m)).Select(m => new LinuxUnit(m, LinuxUnitState.Masked) { Path = $"{folders[0]}/{m}" }))
            .OrderBy(u => u.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Prises, minuteries, chemins et D-Bus qui démarrent une unité.</summary>
    private static void ReadActivation(
        ILinuxRoot root, string scope, Dictionary<string, UnitText> texts, Dictionary<string, SortedSet<string>> aliases, Dictionary<string, SortedSet<string>> started)
    {
        foreach (var (name, text) in texts)
        {
            if (name.EndsWith(".socket", StringComparison.Ordinal) || name.EndsWith(".timer", StringComparison.Ordinal) || name.EndsWith(".path", StringComparison.Ordinal))
            {
                Add(started, text.Starts ?? name[..name.LastIndexOf('.')] + (text.Accepts ? "@.service" : ".service"), name);
            }
        }

        foreach (var entry in root.List(scope == "user" ? "/usr/share/dbus-1/services" : "/usr/share/dbus-1/system-services"))
        {
            if (entry.Type == LinuxEntryType.File && root.ReadText($"/usr/share/dbus-1/{(scope == "user" ? "services" : "system-services")}/{entry.Name}") is { } text
                && Service().Match(text) is { Success: true } match)
            {
                var unit = match.Groups[1].Value;
                Add(started, aliases.FirstOrDefault(a => a.Value.Contains(unit)).Key ?? unit, "dbus:" + Path.GetFileNameWithoutExtension(entry.Name));
            }
        }
    }

    [GeneratedRegex(@"^SystemdService=(\S+)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Service();

    private readonly record struct UnitText(string? Description, bool Installs, string? Starts, bool Accepts);

    private static UnitText Parse(string text)
    {
        string? description = null, starts = null;
        var (installs, accepts, section) = (false, false, string.Empty);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line is ['[', .., ']'])
            {
                section = line;
                continue;
            }

            var split = line.IndexOf('=', StringComparison.Ordinal);
            if (split <= 0 || line[0] is '#' or ';')
            {
                continue;
            }

            var (key, value) = (line[..split].TrimEnd(), line[(split + 1)..].TrimStart());
            switch (section, key)
            {
                case ("[Unit]", "Description"):
                    description = value.Length > 0 ? value : null;
                    break;
                case ("[Install]", "WantedBy" or "RequiredBy" or "UpheldBy" or "Alias" or "Also"):
                    installs |= value.Length > 0;
                    break;
                case ("[Socket]", "Service") or ("[Timer]" or "[Path]", "Unit"):
                    starts = value.Length > 0 ? value : null;
                    break;
                case ("[Socket]", "Accept"):
                    accepts = value.ToLowerInvariant() is "yes" or "true" or "1" or "on";
                    break;
            }
        }

        return new UnitText(description, installs, starts, accepts);
    }

    /// <summary>Paquet de chaque fichier, d'après les listes de dpkg ou de pacman ; la base de rpm n'est pas lue.</summary>
    private static Dictionary<string, string> Packages(ILinuxRoot root, HashSet<string> paths, CancellationToken cancellationToken)
    {
        var packages = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in root.List("/var/lib/dpkg/info").Where(e => e.Name.EndsWith(".list", StringComparison.Ordinal)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Read($"/var/lib/dpkg/info/{entry.Name}", entry.Name[..^".list".Length].Split(':')[0], string.Empty);
        }

        foreach (var entry in root.List("/var/lib/pacman/local").Where(e => e.Type == LinuxEntryType.Directory && e.Name.Count(c => c == '-') >= 2))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Read($"/var/lib/pacman/local/{entry.Name}/files", entry.Name[..entry.Name.LastIndexOf('-', entry.Name.LastIndexOf('-') - 1)], "/");
        }

        return packages;

        void Read(string list, string package, string prefix)
        {
            foreach (var line in (root.ReadText(list) ?? string.Empty).Split('\n'))
            {
                if (line.Contains("/systemd/", StringComparison.Ordinal))
                {
                    var path = prefix + line;
                    if (!paths.Contains(path) && path.StartsWith("/lib/", StringComparison.Ordinal))
                    {
                        path = "/usr" + path;
                    }

                    if (paths.Contains(path))
                    {
                        packages[path] = package;
                    }
                }
            }
        }
    }

    private static bool IsUnit(string name) => Kinds.Any(k => name.Length > k.Length && name.EndsWith(k, StringComparison.Ordinal));

    private static string Last(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static void Add(Dictionary<string, SortedSet<string>> sets, string key, string value)
    {
        if (!sets.TryGetValue(key, out var set))
        {
            sets[key] = set = new SortedSet<string>(StringComparer.Ordinal);
        }

        set.Add(value);
    }
}
