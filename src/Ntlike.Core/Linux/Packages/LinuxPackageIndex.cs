using System.Globalization;
using System.IO.Compression;
using Ntlike.Core.Linux.Packages.Databases;

namespace Ntlike.Core.Linux.Packages;

/// <summary>Paquet que les dépôts proposent.</summary>
/// <param name="Name">Nom à donner au gestionnaire de paquets.</param>
/// <param name="Version">Version la plus récente.</param>
/// <param name="Section">Section (<c>universe/net</c>) d'un dépôt deb, nom du dépôt ailleurs.</param>
/// <param name="Size">Place prise une fois installé, en octets ; 0 = inconnue.</param>
/// <param name="Summary">Résumé, dans la langue du dépôt.</param>
public sealed record LinuxAvailablePackage(string Name, string Version, string Section, long Size, string Summary);

/// <summary>Paquets disponibles pour une image, lus par <see cref="LinuxPackageIndexReader"/>.</summary>
public sealed class LinuxPackageIndex
{
    private const string Header = "#ntlike 1 ";
    private static readonly string[] Architectures = ["amd64", "arm64", "armhf", "i386", "ppc64el", "riscv64", "s390x"];
    private readonly Dictionary<string, LinuxAvailablePackage> _byName;
    private readonly HashSet<string> _virtual;

    /// <summary>Autres architectures dont les paquets sont dans la liste (« nom:i386 »).</summary>
    private readonly HashSet<string> _foreign;

    public LinuxPackageIndex(IEnumerable<LinuxAvailablePackage> packages, IEnumerable<string>? provided = null, DateTimeOffset date = default)
    {
        ArgumentNullException.ThrowIfNull(packages);
        _byName = new Dictionary<string, LinuxAvailablePackage>(StringComparer.Ordinal);
        foreach (var package in packages)
        {
            // Un dépôt garde souvent les versions précédentes ; celui des mises à jour en porte une autre.
            if (!_byName.TryGetValue(package.Name, out var known) || DebianVersion.Compare(package.Version, known.Version) > 0)
            {
                _byName[package.Name] = package;
            }
        }

        Packages = [.. _byName.Values.OrderBy(p => p.Name, StringComparer.Ordinal)];
        _virtual = provided?.ToHashSet(StringComparer.Ordinal) ?? [];
        _foreign = _virtual.Where(v => v.Contains(':', StringComparison.Ordinal)).Select(v => v[(v.LastIndexOf(':') + 1)..]).ToHashSet(StringComparer.Ordinal);
        Date = date;
    }

    /// <summary>Un par nom, dans l'ordre des noms.</summary>
    public IReadOnlyList<LinuxAvailablePackage> Packages { get; }

    /// <summary>Date de la lecture des dépôts.</summary>
    public DateTimeOffset Date { get; }

    /// <summary>Un dépôt du poste manque à la liste, ou elle n'a que les paquets du support : un nom absent n'est pas forcément inconnu.</summary>
    public bool IsPartial { get; init; }

    public LinuxAvailablePackage? Find(string name) => _byName.GetValueOrDefault(name);

    /// <summary>Paquets dont le nom ou le résumé contient tous les mots, les noms les plus proches d'abord ; tous sans texte.</summary>
    public IReadOnlyList<LinuxAvailablePackage> Search(string? text)
    {
        var words = (text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
        {
            return Packages;
        }

        var found = new List<(int Rank, LinuxAvailablePackage Package)>();
        foreach (var package in Packages)
        {
            var isNamed = true;
            var isFound = true;
            foreach (var word in words)
            {
                if (!package.Name.Contains(word, StringComparison.OrdinalIgnoreCase))
                {
                    isNamed = false;
                    if (!package.Summary.Contains(word, StringComparison.OrdinalIgnoreCase))
                    {
                        isFound = false;
                        break;
                    }
                }
            }

            if (isFound)
            {
                found.Add((!isNamed ? 3 : package.Name.Equals(words[0], StringComparison.OrdinalIgnoreCase) ? 0 : package.Name.StartsWith(words[0], StringComparison.OrdinalIgnoreCase) ? 1 : 2, package));
            }
        }

        return [.. found.OrderBy(f => f.Rank).Select(f => f.Package)];
    }

    /// <summary>
    /// Vrai si les dépôts connaissent ce que cette ligne de <c>linux.packages.install</c> désigne : paquet, version, architecture, nom fourni par un
    /// autre paquet. Un groupe, une tâche, un motif et un fichier ne se jugent pas : ils sont dits connus.
    /// </summary>
    public bool Knows(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var name = line.Trim();
        if (IsPartial || name.Length == 0 || name[0] is '@' or '/' or '-' || name[^1] == '^' || name.AsSpan().IndexOfAny("*?[") >= 0 || Has(name))
        {
            return true;
        }

        var end = name.AsSpan().IndexOfAny("=<>");
        name = end > 0 ? name[..end].Trim() : name;

        // Un paquet d'une autre architecture n'est dans la liste que si l'image l'accepte déjà.
        if (name.Split(':') is [_, var arch] && arch is not ("any" or "all" or "native") && Architectures.Contains(arch) && !_foreign.Contains(arch)
            || name[(name.LastIndexOf('.') + 1)..] is "i686")
        {
            return true;
        }

        // « nom/suite », « dépôt/nom », « nom:architecture », « dépôt:nom », « pattern:nom ».
        if (name.StartsWith("pattern:", StringComparison.Ordinal) || Has(name) || name.Split('/', ':').Any(Has))
        {
            return true;
        }

        // « nom-version » et « nom.architecture » de dnf.
        for (var i = name.Length - 1; i > 0; i--)
        {
            if ((name[i] == '-' && i + 1 < name.Length && char.IsAsciiDigit(name[i + 1]) || name[i] == '.') && Has(name[..i]))
            {
                return true;
            }
        }

        return false;

        bool Has(string text) => _byName.ContainsKey(text) || _virtual.Contains(text);
    }

    /// <summary>Noms les plus proches d'un nom inconnu, le plus probable d'abord.</summary>
    public IReadOnlyList<string> Nearest(string name, int count = 3)
    {
        ArgumentNullException.ThrowIfNull(name);
        var wanted = name.Trim().Split('=', '/', ':')[0].ToLowerInvariant();
        var limit = Math.Clamp(wanted.Length / 3, 1, 3);
        return
        [
            .. Packages.Where(p => Math.Abs(p.Name.Length - wanted.Length) <= limit)
                .Select(p => (p.Name, Distance: Distance(wanted, p.Name, limit))).Where(p => p.Distance <= limit)
                .OrderBy(p => p.Distance).ThenBy(p => p.Name[0] == wanted[0] ? 0 : 1).ThenBy(p => p.Name, StringComparer.Ordinal)
                .Take(count).Select(p => p.Name),
        ];
    }

    /// <summary>Lit une liste écrite par <c>ntl_index</c>, compressée par gzip.</summary>
    /// <exception cref="InvalidDataException">Autre chose qu'une liste, ou liste coupée.</exception>
    public static LinuxPackageIndex Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var zip = new GZipStream(stream, CompressionMode.Decompress, leaveOpen: true);
        using var reader = new StreamReader(zip);
        if (reader.ReadLine() is not { } header || !header.StartsWith(Header, StringComparison.Ordinal)
            || header[Header.Length..].Split(' ') is not [var written, .. var marks]
            || !DateTimeOffset.TryParse(written, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
        {
            throw new InvalidDataException("Liste de paquets illisible.");
        }

        var packages = new List<LinuxAvailablePackage>();
        var provided = new List<string>();

        // Les sections se répètent des dizaines de milliers de fois.
        var sections = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith('='))
            {
                provided.Add(line[1..]);
                continue;
            }

            var fields = line.Split('\t', 5);
            if (fields.Length == 5 && fields[0].Length > 0)
            {
                if (!sections.TryGetValue(fields[2], out var section))
                {
                    sections.Add(fields[2], section = fields[2]);
                }

                packages.Add(new LinuxAvailablePackage(fields[0], fields[1], section, long.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : 0, fields[4]));
            }
        }

        return new LinuxPackageIndex(packages, provided, date) { IsPartial = marks.Contains("partial") };
    }

    /// <summary>Nombre de fautes entre deux noms (lettre en trop, absente, changée, deux lettres échangées), ou <paramref name="limit"/> + 1 au-delà.</summary>
    private static int Distance(string first, string second, int limit)
    {
        var (before, previous, current) = (new int[second.Length + 1], new int[second.Length + 1], new int[second.Length + 1]);
        for (var j = 0; j <= second.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= first.Length; i++)
        {
            current[0] = i;
            var best = i;
            for (var j = 1; j <= second.Length; j++)
            {
                var cost = first[i - 1] == second[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + cost);
                if (i > 1 && j > 1 && first[i - 1] == second[j - 2] && first[i - 2] == second[j - 1])
                {
                    current[j] = Math.Min(current[j], before[j - 2] + 1);
                }

                best = Math.Min(best, current[j]);
            }

            if (best > limit)
            {
                return limit + 1;
            }

            (before, previous, current) = (previous, current, before);
        }

        return previous[second.Length];
    }
}
