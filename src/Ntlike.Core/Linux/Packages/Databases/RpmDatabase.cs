using System.Buffers.Binary;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Packages.Databases;

/// <summary>Base de rpm lue directement : SQLite (Fedora, RHEL 9 et suivants) ou ndb (openSUSE). Berkeley DB (RHEL 8) n'est pas lue.</summary>
internal static partial class RpmDatabase
{
    private static readonly string[] Folders = ["/usr/lib/sysimage/rpm", "/var/lib/rpm", "/usr/share/rpm"];

    /// <summary>Exigence d'un script d'installation : elle ne sert plus une fois le paquet installé.</summary>
    private const long InstallFlags = (1 << 5) | (1 << 7) | (1 << 9) | (1 << 10);

    /// <summary>Tout ce qui fait d'une exigence plus qu'un besoin de l'installation : retrait, vérification, dépendance trouvée, préalable.</summary>
    private const long OtherFlags = (1 << 6) | (1 << 11) | (1 << 12) | (1 << 13) | (1 << 14) | (1 << 15) | (1 << 19) | (1 << 24) | (1 << 28) | (1 << 29);

    private const int Name = 1000, Version = 1001, Release = 1002, Epoch = 1003, Summary = 1004, Size = 1009, Group = 1016, Arch = 1022,
        ProvideName = 1047, RequireFlags = 1048, RequireName = 1049, DirectoryIndexes = 1116, BaseNames = 1117, DirectoryNames = 1118, LongSize = 5009, RecommendName = 5046,
        SuggestName = 5049;

    /// <summary>Forme riche la plus courante : « (a if b) », « (a or b) », « (a >= 1 with a &lt; 2) ».</summary>
    [GeneratedRegex(@"^\((\S+)(?: [<>=]+ \S+)? (if|unless|or|with|and) (\S+?)(?: [<>=]+ \S+?)?(?: .*)?\)$", RegexOptions.CultureInvariant)]
    private static partial Regex RichDependency();

    /// <summary>« nom.arch = {reason = "Dependency"} » de dnf 5.</summary>
    [GeneratedRegex("""^\s*"?([^"=\[\]\n]+)\.[a-z0-9_]+"?\s*=\s*\{\s*reason\s*=\s*"([^"]*)"|^\s*"?([^"=\[\]\n]+)\.[a-z0-9_]+"?\s*=\s*"([^"]*)"\s*$""", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Dnf5Reason();

    [GeneratedRegex(@"^[\w.+-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageName();

    public static bool Exists(ILinuxRoot root) => Find(root) is not null;

    /// <exception cref="InvalidDataException">Base abîmée.</exception>
    public static (string Architecture, IReadOnlyList<LinuxPackage> Packages) Read(ILinuxRoot root, CancellationToken cancellationToken)
    {
        var headers = Headers(root).Select(b => new RpmHeader(b)).Where(h => h.Text(Name) is not ("gpg-pubkey" or "")).ToList();
        var providers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var header in headers)
        {
            foreach (var provided in header.Texts(ProvideName).Append(header.Text(Name)).Distinct(StringComparer.Ordinal))
            {
                Provide(provided, header.Text(Name));
            }
        }

        // Chemins exigés que personne n'annonce : cherchés dans les fichiers des paquets.
        var paths = headers.SelectMany(h => h.Texts(RequireName).Concat(h.Texts(RecommendName)).Concat(h.Texts(SuggestName)))
            .Where(d => d.StartsWith('/') && !providers.ContainsKey(d)).ToHashSet(StringComparer.Ordinal);
        foreach (var header in headers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var file in Files(header).Where(paths.Contains))
            {
                Provide(file, header.Text(Name));
            }
        }

        var automatic = Automatic(root);
        var essential = Protected(root);
        var held = Held(root);
        var packages = headers.Select(header =>
        {
            var name = header.Text(Name);
            var required = header.Texts(RequireName);
            var flags = header.Numbers(RequireFlags);
            var depends = new DependencyGroups(name);
            var recommends = new DependencyGroups(name);
            for (var i = 0; i < required.Count; i++)
            {
                var flag = i < flags.Count ? flags[i] : 0;
                ((flag & InstallFlags) != 0 && (flag & OtherFlags) == 0 ? recommends : depends).Add(Resolve(required[i]));
            }

            foreach (var recommended in header.Texts(RecommendName))
            {
                recommends.Add(Resolve(recommended));
            }

            return new LinuxPackage
            {
                Name = name,
                Version = (header.Numbers(Epoch) is [var epoch and not 0, ..] ? epoch + ":" : string.Empty) + header.Text(Version) + "-" + header.Text(Release),
                Architecture = header.Text(Arch),
                Size = header.Numbers(LongSize) is [var large, ..] ? large : header.Numbers(Size) is [var size, ..] ? size : 0,
                Section = header.Text(Group) is "Unspecified" ? string.Empty : header.Text(Group),
                Summary = header.Text(Summary),
                IsAutomatic = automatic.Contains(name),
                IsEssential = essential.Contains(name),
                IsHeld = held.Contains(name),
                Depends = depends.ToList(),
                Recommends = recommends.ToList(),
            };
        }).ToList();
        return (packages.Select(p => p.Architecture).Where(a => a != "noarch").GroupBy(a => a).MaxBy(g => g.Count())?.Key ?? "noarch", packages);

        void Provide(string what, string provider)
        {
            if (!providers.TryGetValue(what, out var list))
            {
                providers.Add(what, list = []);
            }

            if (!list.Contains(provider))
            {
                list.Add(provider);
            }
        }

        List<string> Resolve(string dependency)
        {
            if (dependency is not ['(', ..])
            {
                return providers.GetValueOrDefault(dependency) ?? [];
            }

            if (RichDependency().Match(dependency) is not { Success: true } match)
            {
                return [];
            }

            var left = providers.GetValueOrDefault(match.Groups[1].Value) ?? [];
            var right = providers.GetValueOrDefault(match.Groups[3].Value) ?? [];
            return match.Groups[2].Value switch
            {
                "or" => left.Union(right, StringComparer.Ordinal).ToList(),
                "with" or "and" => left,
                "if" when right.Count > 0 => left,
                _ => [],
            };
        }
    }

    public static Dictionary<string, string> Owners(ILinuxRoot root, Func<string, bool> isWanted, CancellationToken cancellationToken)
    {
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var header in Headers(root).Select(b => new RpmHeader(b)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var file in Files(header).Where(isWanted))
            {
                owners.TryAdd(file, header.Text(Name));
            }
        }

        return owners;
    }

    private static string? Find(ILinuxRoot root) =>
        Folders.SelectMany(f => new[] { f + "/rpmdb.sqlite", f + "/Packages.db" }).FirstOrDefault(p => root.Find(p) is { Type: LinuxEntryType.File });

    private static IEnumerable<ReadOnlyMemory<byte>> Headers(ILinuxRoot root)
    {
        if (Find(root) is not { } path)
        {
            return [];
        }

        var file = Bytes(root, path)!;
        return path.EndsWith(".sqlite", StringComparison.Ordinal)
            ? new SqliteFile(file, Bytes(root, path + "-wal")).Rows("Packages").Select(r => r.GetValueOrDefault("blob") as byte[]).OfType<byte[]>().Select(b => (ReadOnlyMemory<byte>)b)
            : Ndb(file);
    }

    /// <summary>Base « ndb » de rpm : des pages de 4 Kio de places, puis les en-têtes par blocs de 16 octets.</summary>
    private static List<ReadOnlyMemory<byte>> Ndb(byte[] file)
    {
        const uint database = 0x506d7052, slot = 0x746f6c53, blob = 0x53626c42;
        if (file.Length < 32 || BinaryPrimitives.ReadUInt32LittleEndian(file) != database)
        {
            throw new InvalidDataException("Base de rpm abîmée.");
        }

        var headers = new List<ReadOnlyMemory<byte>>();
        var end = Math.Min(file.Length, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(12)) * 4096L);
        for (var at = 32; at + 16 <= end; at += 16)
        {
            var place = file.AsSpan(at, 16);
            var start = BinaryPrimitives.ReadUInt32LittleEndian(place[8..]) * 16L;
            if (BinaryPrimitives.ReadUInt32LittleEndian(place) != slot || start == 0 || start + 16 > file.Length)
            {
                continue;
            }

            var head = file.AsSpan((int)start, 16);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(head[12..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(head) == blob && start + 16 + length <= file.Length)
            {
                headers.Add(file.AsMemory((int)start + 16, (int)length));
            }
        }

        return headers;
    }

    private static IEnumerable<string> Files(RpmHeader header)
    {
        var names = header.Texts(BaseNames);
        var folders = header.Texts(DirectoryNames);
        var indexes = header.Numbers(DirectoryIndexes);
        for (var i = 0; i < names.Count && i < indexes.Count; i++)
        {
            if (indexes[i] < folders.Count)
            {
                yield return folders[(int)indexes[i]] + names[i];
            }
        }
    }

    /// <summary>Paquets installés comme dépendance, d'après dnf 5, dnf 4 ou zypper ; sans trace, tous sont demandés.</summary>
    private static HashSet<string> Automatic(ILinuxRoot root)
    {
        var automatic = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Dnf5Reason().Matches(root.ReadText("/usr/lib/sysimage/libdnf5/packages.toml") ?? string.Empty))
        {
            var (name, reason) = match.Groups[1].Success ? (match.Groups[1].Value, match.Groups[2].Value) : (match.Groups[3].Value, match.Groups[4].Value);
            if (reason.EndsWith("dependency", StringComparison.OrdinalIgnoreCase))
            {
                automatic.Add(name);
            }
        }

        const string history = "/var/lib/dnf/history.sqlite";
        if (automatic.Count == 0 && Bytes(root, history) is { } file)
        {
            try
            {
                var database = new SqliteFile(file, Bytes(root, history + "-wal"));
                var names = database.Rows("rpm").Where(r => r.GetValueOrDefault("item_id") is long).ToDictionary(r => (long)r["item_id"]!, r => r.GetValueOrDefault("name") as string ?? string.Empty);
                var last = new Dictionary<string, long>(StringComparer.Ordinal);

                // Installé, rétrogradé, remplaçant, mis à jour ou réinstallé : la dernière raison est la bonne.
                foreach (var item in database.Rows("trans_item").Where(r => r.GetValueOrDefault("action") is 1L or 3L or 5L or 6L or 8L or 9L))
                {
                    if (item.GetValueOrDefault("item_id") is long id && names.TryGetValue(id, out var name) && item.GetValueOrDefault("reason") is long reason)
                    {
                        last[name] = reason;
                    }
                }

                automatic.UnionWith(last.Where(r => r.Value is 1 or 4).Select(r => r.Key));
            }
            catch (InvalidDataException)
            {
                // Historique illisible : tous les paquets passent pour demandés.
            }
        }

        automatic.UnionWith(Lines(root.ReadText("/var/lib/zypp/AutoInstalled")));
        return automatic;
    }

    private static HashSet<string> Protected(ILinuxRoot root) =>
        root.List("/etc/dnf/protected.d").Where(e => e.Name.EndsWith(".conf", StringComparison.Ordinal))
            .SelectMany(e => Lines(root.ReadText("/etc/dnf/protected.d/" + e.Name)))
            .Where(l => PackageName().IsMatch(l))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Paquets retenus par les verrous de dnf ou de zypper.</summary>
    private static HashSet<string> Held(ILinuxRoot root)
    {
        var held = new HashSet<string>(StringComparer.Ordinal);
        held.UnionWith(Lines(root.ReadText("/etc/dnf/plugins/versionlock.list")).Where(l => !l.StartsWith('!')).Select(l => Regex.Replace(Regex.Replace(l, @"^\d+:", string.Empty), @"-(\d+:|\*:)?\d.*$", string.Empty)));
        held.UnionWith(Regex.Matches(root.ReadText("/etc/dnf/versionlock.toml") ?? string.Empty, "^\\s*name\\s*=\\s*\"([^\"]+)\"", RegexOptions.Multiline).Select(m => m.Groups[1].Value));
        held.UnionWith(Regex.Matches(root.ReadText("/etc/zypp/locks") ?? string.Empty, @"^\s*solvable_name:\s*(\S+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value));
        return held;
    }

    private static IEnumerable<string> Lines(string? text) => (text ?? string.Empty).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#');

    private static byte[]? Bytes(ILinuxRoot root, string path)
    {
        if (root.Find(path) is not { Type: LinuxEntryType.File })
        {
            return null;
        }

        using var stream = root.OpenRead(path);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
