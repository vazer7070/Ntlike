using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog.Registration;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Champ d'un hôte rempli par une colonne d'un fichier CSV.</summary>
public enum FogHostField
{
    Name,

    /// <summary>Une ou plusieurs adresses, séparées par une espace, <c>|</c>, une virgule ou un point-virgule.</summary>
    Macs,

    Description,

    /// <summary>Nom ou numéro de l'image.</summary>
    Image,

    /// <summary>Noms des groupes, séparés par <c>|</c> ou <c>,</c>.</summary>
    Groups,

    /// <summary>Noms ou numéros des snapins, séparés par <c>|</c> ou <c>,</c>.</summary>
    Snapins,

    Domain,
    OrganizationalUnit,

    /// <summary>Disque à effacer : « seul », « plus petit », « plus grand », <c>/dev/…</c> ou numéro de série.</summary>
    Disk,
}

/// <summary>
/// Fichier CSV lu : séparateur et présence d'une ligne de titres sont déduits du contenu. L'export d'hôtes de FOG est accepté
/// tel quel.
/// </summary>
public sealed class FogHostCsv
{
    /// <summary>Séparateurs de colonnes, du plus probable au moins probable.</summary>
    private static readonly char[] Separators = [';', ',', '\t', '|'];

    /// <summary>Séparateurs des adresses d'une même cellule ; FOG emploie <c>|</c>.</summary>
    private static readonly char[] AddressSeparators = [' ', '|', ',', ';', '\t', '\r', '\n'];

    private static readonly Dictionary<FogHostField, string[]> Aliases = new()
    {
        [FogHostField.Name] = ["name", "nom", "hostname", "host", "hote", "poste", "ordinateur", "computer", "computername", "nomduposte"],
        [FogHostField.Macs] = ["primac", "mac", "macs", "macaddress", "adressemac", "mac1", "adressesmac"],
        [FogHostField.Description] = ["description", "commentaire", "comment"],
        [FogHostField.Image] = ["imageid", "image", "imagename"],
        [FogHostField.Groups] = ["groups", "group", "groupe", "groupes", "salle"],
        [FogHostField.Snapins] = ["snapins", "snapin", "logiciels"],
        [FogHostField.Domain] = ["addomain", "domaine", "domain"],
        [FogHostField.OrganizationalUnit] = ["adou", "ou", "unitedorganisation", "organizationalunit"],
        [FogHostField.Disk] = ["disque", "disk", "disquecible", "targetdisk"],
    };

    /// <summary>
    /// Colonnes d'un export de FOG envoyées telles quelles. Le numéro d'une architecture et le nom d'un modèle sont cherchés sur le
    /// serveur (<see cref="FogHostImporter"/>).
    /// </summary>
    private static readonly string[] FogColumns =
    [
        "ip", "building", "ADUser", "printerLevel", "kernelArgs", "kernel", "kernelDevice", "init", "archID", "sbenrolled", "sbenrollcert",
        "sbenrollvia", "biosexit", "efiexit", "enforce", "agentDesiredVersion", "agentUpdateRing", "softwareLevel", "hardwareModelID",
        "hardwareModelManual", "pending", "createdTime", "createdBy", "deployed",
    ];

    /// <summary>Colonnes d'un export de FOG que le serveur remplit lui-même : le nouveau serveur aura les siennes.</summary>
    private static readonly string[] ObservedColumns =
    [
        "id", "pingstatus", "pingmethod", "lastping", "lastcheckin", "sbstate", "sbstatetime", "tokenlock", "tokenlocktime", "agentFingerprint",
        "agentNotAfter", "agentVersion", "agentCheckin", "agentUpdateState", "authFailSince", "authFailCode", "authFailCount", "authFailIP",
    ];

    private FogHostCsv(IReadOnlyList<string> headers, IReadOnlyList<(int Line, IReadOnlyList<string> Cells)> rows, char separator, bool hasHeader)
    {
        Headers = headers;
        Rows = rows;
        Separator = separator;
        HasHeader = hasHeader;
    }

    /// <summary>Titres des colonnes (<c>Colonne 1</c>… sans ligne de titres).</summary>
    public IReadOnlyList<string> Headers { get; }

    /// <summary>Lignes de données avec leur numéro dans le fichier.</summary>
    public IReadOnlyList<(int Line, IReadOnlyList<string> Cells)> Rows { get; }

    public char Separator { get; }

    public bool HasHeader { get; }

    /// <summary>Colonne <c>associations</c> d'un export de FOG (<c>groups:Salle 1|Salle 2;snapins:7-Zip</c>) ; −1 si elle manque.</summary>
    internal int AssociationsColumn => FindTitle("associations");

    /// <summary>Colonne <c>useAD</c> d'un export de FOG ; −1 si elle manque.</summary>
    internal int JoinsDomainColumn => FindTitle("useAD");

    /// <summary>Colonnes des réglages propres à FOG, sous leur nom dans son API ; celles de <paramref name="mapping"/> n'en sont pas.</summary>
    internal IReadOnlyDictionary<string, int> FogSettingColumns(IReadOnlyDictionary<FogHostField, int> mapping) =>
        FogColumns.Select(c => (Name: c, Column: FindTitle(c))).Where(c => c.Column >= 0 && !mapping.Values.Contains(c.Column)).ToDictionary(c => c.Name, c => c.Column);

    /// <summary>Colonnes dont l'import ne fait rien.</summary>
    internal IReadOnlyList<int> UnusedColumns(IReadOnlyDictionary<FogHostField, int> mapping)
    {
        var used = mapping.Values
            .Concat(FogColumns.Concat(ObservedColumns).Select(FindTitle))
            .Concat([AssociationsColumn, JoinsDomainColumn])
            .ToHashSet();
        return Enumerable.Range(0, Headers.Count).Where(i => !used.Contains(i)).ToList();
    }

    /// <summary>Lit un texte CSV (guillemets acceptés, séparateur <c>;</c>, <c>,</c>, tabulation ou <c>|</c>).</summary>
    public static FogHostCsv Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.TrimStart('\uFEFF');
        var separator = FindSeparator(text);
        var rows = Split(text, separator);
        if (rows.Count == 0)
        {
            return new FogHostCsv([], [], separator, false);
        }

        // Une adresse mal saisie n'est pas un titre : le poste serait perdu sans un mot.
        var hasHeader = !rows[0].Cells.SelectMany(SplitAddresses).Any(LooksLikeAddress);
        var columns = rows.Max(r => r.Cells.Count);
        var headers = Enumerable.Range(0, columns)
            .Select(i => hasHeader && i < rows[0].Cells.Count && rows[0].Cells[i].Length > 0 ? rows[0].Cells[i] : $"Colonne {i + 1}")
            .ToList();
        return new FogHostCsv(headers, hasHeader ? rows.Skip(1).ToList() : rows, separator, hasHeader);
    }

    /// <summary>Correspondance proposée : d'après les titres, et d'après le contenu pour l'adresse MAC.</summary>
    public IReadOnlyDictionary<FogHostField, int> SuggestMapping()
    {
        var mapping = new Dictionary<FogHostField, int>();
        for (var i = 0; HasHeader && i < Headers.Count; i++)
        {
            var key = Simplify(Headers[i]);
            foreach (var (field, names) in Aliases)
            {
                if (names.Contains(key))
                {
                    mapping.TryAdd(field, i);
                }
            }
        }

        if (!mapping.ContainsKey(FogHostField.Macs))
        {
            Suggest(FogHostField.Macs, cells => cells.Count(IsAddressList));
        }

        if (!mapping.ContainsKey(FogHostField.Name) && !HasHeader)
        {
            Suggest(FogHostField.Name, cells => cells.Where(FogHostNames.IsValid).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }

        return mapping;

        // Colonne encore libre qui convient au plus grand nombre de lignes.
        void Suggest(FogHostField field, Func<IEnumerable<string>, int> score)
        {
            var best = Enumerable.Range(0, Headers.Count)
                .Where(i => !mapping.ContainsValue(i))
                .Select(i => (Column: i, Score: score(Rows.Take(100).Where(r => i < r.Cells.Count).Select(r => r.Cells[i]))))
                .DefaultIfEmpty((Column: -1, Score: 0))
                .MaxBy(c => c.Score);
            if (best.Score > 0)
            {
                mapping[field] = best.Column;
            }
        }
    }

    /// <summary>Adresses d'une cellule, telles qu'elles sont écrites.</summary>
    internal static string[] SplitAddresses(string? cell) => (cell ?? string.Empty).Split(AddressSeparators, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Lit une cellule <c>associations</c> de FOG ; une barre oblique inverse protège le caractère qui la suit.</summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadAssociations(string? cell)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in SplitEscaped(cell ?? string.Empty, ';'))
        {
            var colon = part.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                result[part[..colon].Trim()] = SplitEscaped(part[(colon + 1)..], '|')
                    .Select(v => Unescape(v).Trim())
                    .Where(v => v.Length > 0)
                    .ToList();
            }
        }

        return result;
    }

    /// <summary>
    /// Séparateur de colonnes : il coupe la première ligne, ne sépare pas une adresse MAC de la cellule qui la contient et donne le
    /// même nombre de colonnes partout.
    /// </summary>
    private static char FindSeparator(string text)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(20).ToList();
        if (lines.Count > 0 && IsAddressList(lines[0].Trim('"')))
        {
            // Une liste d'adresses sans autre colonne : ce qui les sépare n'est pas un séparateur de colonnes.
            return Separators.FirstOrDefault(s => !lines.Any(l => l.Contains(s, StringComparison.Ordinal)), '\t');
        }

        var candidates = Separators.Select(s => (Separator: s, Rows: Split(text, s).Take(20).Select(r => r.Cells).ToList())).ToList();
        var useful = candidates.Where(c => c.Rows.Count > 0 && c.Rows[0].Count > 1).ToList();
        return (useful.Count > 0 ? useful : candidates)
            .OrderBy(c => c.Rows.Sum(r => r.Count(IsMixed)))
            .ThenByDescending(c => c.Rows.Count(r => r.Count == c.Rows[0].Count))
            .ThenByDescending(c => c.Rows.Sum(r => r.Count))
            .First().Separator;
    }

    private static bool IsAddressList(string cell) =>
        SplitAddresses(cell) is { Length: > 0 } parts && parts.All(p => FogMacAddress.TryNormalize(p, out _));

    /// <summary>Une adresse MAC et autre chose : la cellule n'a pas été coupée au bon endroit.</summary>
    private static bool IsMixed(string cell) =>
        SplitAddresses(cell) is { Length: > 1 } parts && parts.Any(p => FogMacAddress.TryNormalize(p, out _)) && !parts.All(p => FogMacAddress.TryNormalize(p, out _));

    /// <summary>Adresse MAC, même incomplète, ou autre valeur en chiffres (adresse IP, date) : jamais un titre de colonne.</summary>
    private static bool LooksLikeAddress(string text) =>
        FogMacAddress.TryNormalize(text, out _)
        || (text.Length >= 8 && text.Any(char.IsAsciiDigit) && text.Count(c => c is ':' or '-' or '.') >= 2 && text.All(c => char.IsAsciiHexDigit(c) || c is ':' or '-' or '.'));

    private static IEnumerable<string> SplitEscaped(string text, char separator)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == separator)
            {
                yield return text[start..i];
                start = i + 1;
            }
        }

        yield return text[start..];
    }

    private static string Unescape(string text)
    {
        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            builder.Append(text[i] == '\\' && i + 1 < text.Length ? text[++i] : text[i]);
        }

        return builder.ToString();
    }

    private int FindTitle(string title)
    {
        for (var i = 0; HasHeader && i < Headers.Count; i++)
        {
            if (string.Equals(Headers[i], title, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static string Simplify(string header)
    {
        var builder = new StringBuilder();
        foreach (var c in header.Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }

    private static List<(int Line, IReadOnlyList<string> Cells)> Split(string text, char separator)
    {
        var rows = new List<(int Line, IReadOnlyList<string> Cells)>();
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        int line = 1, start = 1;

        void EndCell()
        {
            cells.Add(cell.ToString().Trim());
            cell.Clear();
        }

        void EndRow()
        {
            EndCell();
            if (cells.Any(c => c.Length > 0))
            {
                rows.Add((start, cells));
            }

            cells = [];
            start = line;
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\n')
            {
                line++;
            }

            if (quoted)
            {
                if (c != '"')
                {
                    cell.Append(c);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else
                {
                    quoted = false;
                }
            }
            else if (c == '"' && string.IsNullOrWhiteSpace(cell.ToString()))
            {
                cell.Clear();
                quoted = true;
            }
            else if (c == separator)
            {
                EndCell();
            }
            else if (c == '\n')
            {
                EndRow();
            }
            else if (c != '\r')
            {
                cell.Append(c);
            }
        }

        EndRow();
        return rows;
    }
}

/// <summary>Choix de l'import.</summary>
public sealed class FogHostImportOptions
{
    /// <summary>Colonne de chaque champ (<see cref="FogHostCsv.SuggestMapping"/>).</summary>
    public required IReadOnlyDictionary<FogHostField, int> Mapping { get; init; }

    /// <summary>Met à jour un hôte déjà enregistré (même adresse MAC ou même nom) ; sinon il est laissé de côté.</summary>
    public bool UpdateExisting { get; init; }

    /// <summary>Si renseigné, impose un nom formé du préfixe et de la première MAC de la ligne ; les autres sont des adresses supplémentaires.</summary>
    public string? MacNamePrefix { get; init; }

    /// <summary>1 à 3 caractères, dont une lettre, qui donnent avec une MAC un nom d'ordinateur valide.</summary>
    public static bool IsValidMacNamePrefix(string value) =>
        value.Any(char.IsAsciiLetter) && ComputerNameRules.Problems(value + "000000000000").Count == 0;

    /// <summary>Image des lignes qui n'en nomment pas.</summary>
    public int? DefaultImageId { get; init; }

    /// <summary>Groupes ajoutés à tous les hôtes.</summary>
    public IReadOnlyList<string> Groups { get; init; } = [];

    /// <summary>
    /// Adresses et préfixes de constructeur des docks : elles passent après les autres sur leur ligne, puis FOG les ignore pour
    /// l'imagerie et l'agent.
    /// </summary>
    public IReadOnlyList<string> IgnoredAddresses { get; init; } = [];

    /// <summary>Disque des lignes qui n'en donnent pas ; null = au choix de FOG. Un hôte garde le disque principal qu'il a déjà.</summary>
    public FogTargetDisk? DefaultDisk { get; init; }
}

/// <summary>Ce que l'import fera d'une ligne.</summary>
public enum FogHostImportAction
{
    Create,
    Update,

    /// <summary>Déjà enregistré.</summary>
    Skip,

    /// <summary>Ligne inutilisable (<see cref="FogHostImportRow.Problem"/>).</summary>
    Invalid,
}

/// <summary>Ligne contrôlée.</summary>
public sealed class FogHostImportRow
{
    /// <summary>Numéro de la ligne dans le fichier.</summary>
    public required int Line { get; init; }

    public required FogHostImportAction Action { get; init; }

    public string Name { get; init; } = string.Empty;

    public IReadOnlyList<string> Macs { get; init; } = [];

    /// <summary>Adresses de docks de la ligne, comprises dans <see cref="Macs"/>, que FOG doit ignorer.</summary>
    public IReadOnlyList<string> IgnoredMacs { get; init; } = [];

    public string? Description { get; init; }

    public string? ImageName { get; init; }

    public int? ImageId { get; init; }

    public IReadOnlyList<string> Groups { get; init; } = [];

    public IReadOnlyList<int> SnapinIds { get; init; } = [];

    public IReadOnlyList<int> PrinterIds { get; init; } = [];

    /// <summary>Modules du client FOG.</summary>
    public IReadOnlyList<int> ModuleIds { get; init; } = [];

    /// <summary>Autres réglages d'un export de FOG, sous leur nom dans son API.</summary>
    public IReadOnlyDictionary<string, string> OtherFields { get; init; } = new Dictionary<string, string>();

    /// <summary>Disque du poste, en un ou deux mots ; null = inchangé.</summary>
    public string? Disk { get; init; }

    /// <summary>Ce que l'import ne reprend pas : titre de colonne, ou nom d'un objet que le serveur n'a pas.</summary>
    public IReadOnlyList<string> Ignored { get; init; } = [];

    public string? Domain { get; init; }

    /// <summary>Le client FOG joint le poste au domaine ; null si la ligne ne donne pas de domaine.</summary>
    public bool? JoinsDomain { get; init; }

    public string? OrganizationalUnit { get; init; }

    /// <summary>Hôte déjà enregistré.</summary>
    public int? ExistingId { get; init; }

    /// <summary>Nom actuel de cet hôte s'il diffère de <see cref="Name"/>, sinon null.</summary>
    public string? ExistingName { get; init; }

    /// <summary>Motif d'une ligne inutilisable.</summary>
    public string? Problem { get; init; }
}

/// <summary>Résultat d'une ligne ; <paramref name="Error"/> est null en cas de succès.</summary>
public sealed record FogHostImportResult(FogHostImportRow Row, int? HostId, string? Error);

/// <summary>Import d'hôtes : contrôle de toutes les lignes, puis envoi. Relancer l'import après une coupure reprend où il en était.</summary>
public static class FogHostImporter
{
    /// <summary>Champs qui décrivent l'inscription d'origine : un hôte déjà inscrit garde les siens.</summary>
    private static readonly string[] RegistrationFields = ["pending", "createdTime", "createdBy", "deployed"];

    private static readonly string[] DateFields = ["createdTime", "deployed", "sbenrolled"];

    /// <summary>Avertissement sur ce que l'import ne reprend pas ; null si tout est repris.</summary>
    public static string? DescribeIgnored(IEnumerable<FogHostImportRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var ignored = rows.SelectMany(r => r.Ignored).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return ignored.Count == 0 ? null : "Non repris : " + string.Join(", ", ignored) + ".";
    }

    /// <summary>Contrôle chaque ligne contre le serveur, sans rien écrire.</summary>
    public static async Task<IReadOnlyList<FogHostImportRow>> CheckAsync(
        FogApiClient client,
        FogHostCsv csv,
        FogHostImportOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(csv);
        ArgumentNullException.ThrowIfNull(options);
        var prefix = options.MacNamePrefix;
        if (prefix is not null && !FogHostImportOptions.IsValidMacNamePrefix(prefix))
        {
            throw new ArgumentException("Le préfixe du nom attend 1 à 3 lettres, chiffres ou tirets, dont une lettre et sans tiret au début.", nameof(options));
        }

        var docks = NetworkAddress.Prefixes(options.IgnoredAddresses);
        var page = new FogQuery { Length = 500 };
        var hosts = await client.ListAllAsync<FogHost>(FogClasses.Host, page, cancellationToken).ConfigureAwait(false);
        var macs = await client.ListAllAsync<FogMacAddressAssociation>("macaddressassociation", page, cancellationToken).ConfigureAwait(false);
        var images = await client.ListAllAsync<FogImage>(FogClasses.Image, page, cancellationToken).ConfigureAwait(false);
        var snapins = options.Mapping.ContainsKey(FogHostField.Snapins) || csv.AssociationsColumn >= 0
            ? await client.ListAllAsync<FogSnapin>(FogClasses.Snapin, page, cancellationToken).ConfigureAwait(false)
            : [];

        var settingColumns = csv.FogSettingColumns(options.Mapping);
        var unusedColumns = csv.UnusedColumns(options.Mapping);
        var associated = csv.AssociationsColumn < 0
            ? []
            : csv.Rows.Where(r => csv.AssociationsColumn < r.Cells.Count).SelectMany(r => FogHostCsv.ReadAssociations(r.Cells[csv.AssociationsColumn]).Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var printers = await NamesAsync(FogClasses.Printer, associated.Contains("printers")).ConfigureAwait(false);
        var modules = await NamesAsync(FogClasses.Module, associated.Contains("modules")).ConfigureAwait(false);
        var references = new Dictionary<string, IReadOnlyList<FogNamedRow>>
        {
            ["archID"] = await NamesAsync(FogClasses.Architecture, IsFilled("archID")).ConfigureAwait(false),
            ["hardwareModelID"] = await NamesAsync(FogClasses.HardwareModel, IsFilled("hardwareModelID")).ConfigureAwait(false),
        };

        // Une adresse peut apparaître dans les deux inventaires. Garder tous ses propriétaires.
        var ownersByMac = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var unsuitable = new HashSet<string>(StringComparer.Ordinal);
        var primaryByHost = new Dictionary<int, string>();
        foreach (var host in hosts)
        {
            IndexMac(host.Id, host.PrimaryMac, host.Pending == true, primary: true);
            foreach (var address in host.Macs ?? [])
            {
                IndexMac(host.Id, address, host.Pending == true);
            }
        }

        foreach (var row in macs)
        {
            var excluded = row.Pending == true || row.Primary == false || row.ClientIgnore == true || row.ImageIgnore == true;
            IndexMac(row.HostId, row.Mac, excluded, row.Primary == true);
        }

        void IndexMac(int? id, string? value, bool excluded, bool primary = false)
        {
            if (!FogMacAddress.TryNormalize(value, out var mac))
            {
                return;
            }

            if (id is > 0)
            {
                if (!ownersByMac.TryGetValue(mac, out var owners))
                {
                    ownersByMac.Add(mac, owners = []);
                }

                owners.Add(id.Value);
                if (primary && !primaryByHost.TryAdd(id.Value, mac) && primaryByHost[id.Value] != mac)
                {
                    unsuitable.Add(primaryByHost[id.Value]);
                    unsuitable.Add(mac);
                }
            }

            if (excluded || id is not > 0)
            {
                unsuitable.Add(mac);
            }
        }

        // En mode strict, refuser aussi la première ligne d’un doublon, quel que soit l’ordre du fichier.
        var duplicates = new HashSet<string>(StringComparer.Ordinal);
        if (prefix is not null && options.Mapping.TryGetValue(FogHostField.Macs, out var index) && index >= 0)
        {
            var firstLine = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var (line, cells) in csv.Rows)
            {
                foreach (var part in FogHostCsv.SplitAddresses(index < cells.Count ? cells[index] : null))
                {
                    if (FogMacAddress.TryNormalize(part, out var mac) && !firstLine.TryAdd(mac, line) && firstLine[mac] != line)
                    {
                        duplicates.Add(mac);
                    }
                }
            }
        }

        var hostsByName = hosts.Where(h => h.Id is > 0 && !string.IsNullOrEmpty(h.Name))
            .ToLookup(h => h.Name!, h => h.Id!.Value, StringComparer.OrdinalIgnoreCase);
        var nameByHost = hosts.Where(h => h.Id is > 0 && !string.IsNullOrEmpty(h.Name)).DistinctBy(h => h.Id).ToDictionary(h => h.Id!.Value, h => h.Name!);
        var imageByName = ByName(images, i => i.Name);
        var snapinByName = ByName(snapins, s => s.Name);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        return csv.Rows.Select(r => Check(r.Line, r.Cells)).ToList();

        bool IsFilled(string name) => settingColumns.TryGetValue(name, out var column) && csv.Rows.Any(r => column < r.Cells.Count && r.Cells[column] is not ("" or "0"));

        async Task<IReadOnlyList<FogNamedRow>> NamesAsync(string fogClass, bool needed) =>
            needed ? await client.ListAllAsync<FogNamedRow>(fogClass, page, cancellationToken).ConfigureAwait(false) : [];

        FogHostImportRow Check(int line, IReadOnlyList<string> cells)
        {
            string? At(int column) => column >= 0 && column < cells.Count && cells[column].Length > 0 ? cells[column] : null;
            string? Cell(FogHostField field) => options.Mapping.TryGetValue(field, out var column) ? At(column) : null;

            // Une colonne choisie pour le champ l'emporte sur les associations d'un export de FOG.
            var associations = FogHostCsv.ReadAssociations(At(csv.AssociationsColumn));
            IEnumerable<string> Names(FogHostField field, string association) =>
                options.Mapping.ContainsKey(field) ? List(Cell(field)) : associations.GetValueOrDefault(association) ?? [];

            var name = Cell(FogHostField.Name);
            var addresses = new List<string>();
            FogHostImportRow Invalid(string problem) => new() { Line = line, Action = FogHostImportAction.Invalid, Name = name ?? string.Empty, Macs = addresses, Problem = problem };

            foreach (var part in FogHostCsv.SplitAddresses(Cell(FogHostField.Macs)))
            {
                if (!FogMacAddress.TryNormalize(part, out var mac))
                {
                    return Invalid($"Adresse MAC invalide : « {part} »");
                }

                if (!addresses.Contains(mac))
                {
                    addresses.Add(mac);
                }
            }

            if (addresses.Count == 0)
            {
                return Invalid("Aucune adresse MAC");
            }

            // L'adresse propre de l'ordinateur d'abord : FOG en fait la principale.
            var ignoredMacs = addresses.Where(a => NetworkAddress.IsIgnored(a, docks)).ToList();
            if (ignoredMacs.Count == addresses.Count)
            {
                return Invalid("Toutes les adresses de la ligne sont celles de docks");
            }

            // Un dock déjà donné à un autre hôte ne peut pas l'être deux fois : FOG refuserait la ligne.
            var own = addresses.Except(ignoredMacs).ToList();
            var ownHosts = own.Where(ownersByMac.ContainsKey).SelectMany(m => ownersByMac[m]).ToHashSet();
            ignoredMacs.RemoveAll(a => seen.ContainsKey(a) || (ownersByMac.TryGetValue(a, out var holders) && !holders.IsSubsetOf(ownHosts)));
            addresses = [.. own, .. ignoredMacs];

            if (prefix is not null)
            {
                var mac = addresses[0];
                if (addresses.Find(a => a == "00:00:00:00:00:00" || (int.Parse(a.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) & 1) != 0) is { } unusable)
                {
                    return Invalid($"L’adresse MAC {unusable} ne désigne pas une carte réseau.");
                }

                if (own.Find(duplicates.Contains) is { } shared)
                {
                    return Invalid($"L’adresse MAC {shared} figure sur plusieurs lignes.");
                }

                if (unsuitable.Contains(mac))
                {
                    return Invalid($"FOG ne confirme pas {mac} comme adresse de référence utilisable.");
                }

                var expected = prefix.ToUpperInvariant() + mac.Replace(":", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
                if (name is not null && !name.Equals(expected, StringComparison.OrdinalIgnoreCase))
                {
                    return Invalid($"Le nom « {name} » ne correspond pas au nom attendu « {expected} ».");
                }

                name = expected;
            }

            var owners = addresses.Where(ownersByMac.ContainsKey).SelectMany(m => ownersByMac[m]).Distinct().ToList();
            var current = name is null && owners.Count == 1 ? nameByHost.GetValueOrDefault(owners[0]) : null;

            // Un poste sans nom garde celui qu'il a dans FOG ; un nouveau prend son adresse MAC, comme FOG le fait.
            name ??= current ?? addresses[0].Replace(":", string.Empty, StringComparison.Ordinal);
            if (current is null && FogHostNames.Validate(name) is { } nameProblem)
            {
                return Invalid(nameProblem);
            }

            foreach (var key in addresses.Append(name))
            {
                if (seen.TryGetValue(key, out var other))
                {
                    return Invalid($"« {key} » est déjà à la ligne {other}");
                }
            }

            foreach (var key in addresses.Append(name))
            {
                seen[key] = line;
            }

            var imageName = Cell(FogHostField.Image);
            var imageId = options.DefaultImageId;
            if (imageName is not null)
            {
                if (Find(images, imageByName, imageName) is not { } image)
                {
                    return Invalid($"L'image « {imageName} » n'existe pas dans FOG");
                }

                imageId = image;
            }

            var snapinIds = new List<int>();
            foreach (var snapin in Names(FogHostField.Snapins, "snapins"))
            {
                if (Find(snapins, snapinByName, snapin) is not { } id)
                {
                    return Invalid($"Le snapin « {snapin} » n'existe pas dans FOG");
                }

                snapinIds.Add(id);
            }

            var groups = Names(FogHostField.Groups, "groups").Concat(options.Groups).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (groups.Find(g => g.Length > FogGroupDefinition.MaxNameLength) is { } tooLong)
            {
                return Invalid($"Le nom du groupe « {tooLong} » dépasse {FogGroupDefinition.MaxNameLength} caractères");
            }

            var namedHosts = hostsByName[name].Distinct().ToList();
            if (namedHosts.Count > 1)
            {
                return Invalid($"Le nom « {name} » appartient à plusieurs hôtes.");
            }

            int? sameName = namedHosts.Count == 1 ? namedHosts[0] : null;
            if (owners.Count > 1)
            {
                return Invalid("Ces adresses MAC sont à plusieurs hôtes");
            }

            if (owners.Count == 1 && sameName is { } named && named != owners[0])
            {
                return Invalid($"Le nom « {name} » est à un autre hôte");
            }

            if (prefix is not null)
            {
                if (owners.Count == 0 && sameName is not null)
                {
                    return Invalid($"Le nom « {name} » est déjà dans FOG avec une autre adresse MAC.");
                }

                // La première adresse peut manquer à l'hôte que désigne une adresse supplémentaire.
                if (owners.Count == 1 && (primaryByHost.TryGetValue(owners[0], out var primary) ? primary != addresses[0] : !ownersByMac.ContainsKey(addresses[0])))
                {
                    return Invalid($"La MAC principale de « {nameByHost.GetValueOrDefault(owners[0])} » dans FOG est {primary ?? "inconnue"}.");
                }
            }

            var existing = owners.Count == 1 ? owners[0] : sameName;
            var existingName = existing is { } known ? nameByHost.GetValueOrDefault(known) : null;
            var domain = Cell(FogHostField.Domain);
            var ignored = unusedColumns.Where(i => At(i) is not null).Select(i => csv.Headers[i]).ToList();
            var printerIds = Associated("printers", printers);
            var moduleIds = Associated("modules", modules);
            ignored.AddRange(associations.Where(a => a.Value.Count > 0 && a.Key.ToUpperInvariant() is not ("GROUPS" or "SNAPINS" or "PRINTERS" or "MODULES")).Select(a => a.Key));
            if (domain is null && At(csv.JoinsDomainColumn) is { } joins && joins != "0")
            {
                ignored.Add(csv.Headers[csv.JoinsDomainColumn]);
            }

            var otherFields = OtherFields(existing is null);
            string? diskText = null;
            if (Cell(FogHostField.Disk) is { } diskCell)
            {
                if (FogTargetDisk.Parse(diskCell) is not { } disk)
                {
                    return Invalid($"Disque « {diskCell} » : seul, plus petit, plus grand, /dev/… ou numéro de série attendu");
                }

                diskText = SetDisk(otherFields, existing, disk, keepsPrimary: false);
            }
            else if (options.DefaultDisk is { } disk)
            {
                diskText = SetDisk(otherFields, existing, disk, keepsPrimary: true);
            }

            return new FogHostImportRow
            {
                Line = line,
                Name = name,
                Macs = addresses,
                IgnoredMacs = ignoredMacs,
                Disk = diskText,
                Description = Cell(FogHostField.Description),
                ImageName = imageName,
                ImageId = imageId,
                Groups = groups,
                SnapinIds = snapinIds,
                PrinterIds = printerIds,
                ModuleIds = moduleIds,
                OtherFields = otherFields,
                Ignored = ignored,
                Domain = domain,
                JoinsDomain = domain is null ? null : At(csv.JoinsDomainColumn) != "0",
                OrganizationalUnit = Cell(FogHostField.OrganizationalUnit),
                ExistingId = existing,
                ExistingName = string.Equals(existingName, name, StringComparison.OrdinalIgnoreCase) ? null : existingName,
                Action = existing is null ? FogHostImportAction.Create : options.UpdateExisting ? FogHostImportAction.Update : FogHostImportAction.Skip,
            };

            // Les autres arguments du noyau restent ; un choix explicite remplace le disque principal que l'hôte avait.
            string? SetDisk(Dictionary<string, string> fields, int? hostId, FogTargetDisk disk, bool keepsPrimary)
            {
                var host = hostId is { } id ? hosts.FirstOrDefault(h => h.Id == id) : null;
                var primary = fields.GetValueOrDefault("kernelDevice") ?? host?.KernelDevice?.Trim() ?? string.Empty;
                if (keepsPrimary && primary.Length > 0)
                {
                    return null;
                }

                if (disk.KernelDevice != primary)
                {
                    fields["kernelDevice"] = disk.KernelDevice;
                }

                var arguments = fields.GetValueOrDefault("kernelArgs") ?? host?.KernelArgs?.Trim() ?? string.Empty;
                if (disk.MergeArguments(arguments) is var merged && merged != arguments)
                {
                    fields["kernelArgs"] = merged;
                }

                return disk.Text;
            }

            // Comme FOG : l'hôte est importé sans l'imprimante ou le modèle que ce serveur n'a pas.
            List<int> Associated(string label, IReadOnlyList<FogNamedRow> items)
            {
                var ids = new List<int>();
                foreach (var item in associations.GetValueOrDefault(label) ?? [])
                {
                    if (Find(items, ByName(items, i => i.Name), item) is { } id)
                    {
                        ids.Add(id);
                    }
                    else
                    {
                        ignored.Add($"{label} « {item} »");
                    }
                }

                return ids;
            }

            Dictionary<string, string> OtherFields(bool isNew)
            {
                var fields = new Dictionary<string, string>();
                var modelMissing = false;
                foreach (var (field, column) in settingColumns)
                {
                    if (At(column) is not { } value || (!isNew && RegistrationFields.Contains(field)))
                    {
                        continue;
                    }

                    if (references.TryGetValue(field, out var items))
                    {
                        if (value == "0")
                        {
                            continue;
                        }

                        if (Find(items, ByName(items, i => i.Name), value) is not { } id)
                        {
                            modelMissing |= field == "hardwareModelID";
                            ignored.Add($"{field} « {value} »");
                            continue;
                        }

                        value = id.ToString(CultureInfo.InvariantCulture);
                    }
                    else if (DateFields.Contains(field))
                    {
                        // L'API veut un fuseau ; FOG garde ses dates en UTC.
                        if (!DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date))
                        {
                            ignored.Add($"{field} « {value} »");
                            continue;
                        }

                        value = date.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
                    }

                    fields[field] = value;
                }

                // Comme FOG : sans son modèle, un hôte marqué « modèle choisi à la main » n'en recevrait plus jamais.
                if (modelMissing)
                {
                    fields.Remove("hardwareModelManual");
                }

                return fields;
            }
        }
    }

    /// <summary>
    /// Envoie les lignes à créer ou à mettre à jour. Les groupes qui manquent sont créés. L'échec d'une ligne n'arrête pas les
    /// suivantes.
    /// </summary>
    public static async Task<IReadOnlyList<FogHostImportResult>> ApplyAsync(
        FogApiClient client,
        IReadOnlyList<FogHostImportRow> rows,
        IProgress<FogHostImportResult>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(rows);
        var results = new List<FogHostImportResult>();
        var work = rows.Where(r => r.Action is FogHostImportAction.Create or FogHostImportAction.Update).ToList();
        var groups = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var refused = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in work.SelectMany(r => r.Groups).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var group = await client.FindGroupByNameAsync(name, cancellationToken).ConfigureAwait(false)
                    ?? await client.CreateGroupAsync(new FogGroupDefinition { Name = name }, cancellationToken).ConfigureAwait(false);
                if (group.Id is > 0 and { } id)
                {
                    groups[name] = id;
                }
                else
                {
                    refused[name] = "FOG n'a pas confirmé l'identifiant du groupe. Vérifiez le groupe avant de relancer l'import.";
                }
            }
            catch (Exception ex) when (ex is FogApiException or ArgumentException)
            {
                refused[name] = ex.Message;
            }
        }

        foreach (var row in work)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FogHostImportResult result;
            try
            {
                // Sans son groupe, le poste ne serait plus proposé à l'import suivant : la ligne entière attend.
                result = row.Groups.FirstOrDefault(refused.ContainsKey) is { } missing
                    ? new FogHostImportResult(row, row.ExistingId, $"groupe « {missing} » : {refused[missing]}")
                    : new FogHostImportResult(row, await SendAsync(client, row, groups, cancellationToken).ConfigureAwait(false), null);
                if (result is { Error: null, HostId: { } host } && row.IgnoredMacs.Count > 0)
                {
                    await FogDocks.IgnoreAsync(client, host, row.IgnoredMacs, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is FogApiException or ArgumentException or InvalidDataException or InvalidOperationException)
            {
                result = new FogHostImportResult(row, row.ExistingId, ex.Message);
            }

            results.Add(result);
            progress?.Report(result);
        }

        return results;
    }

    private static async Task<int> SendAsync(FogApiClient client, FogHostImportRow row, Dictionary<string, int> groups, CancellationToken cancellationToken)
    {
        var groupIds = row.Groups.Select(g => groups[g]).ToList();
        if (row.ExistingId is not { } id)
        {
            var created = await client.RegisterHostAsync(
                new FogHostRegistration
                {
                    Name = row.Name,
                    Macs = row.Macs,
                    Description = row.Description,
                    ImageId = row.ImageId,
                    AdDomain = row.Domain,
                    AdOu = row.OrganizationalUnit,
                    UseAd = row.JoinsDomain,
                    Groups = groupIds.Count == 0 ? null : groupIds,
                    Snapins = row.SnapinIds.Count == 0 ? null : row.SnapinIds,
                    Printers = row.PrinterIds.Count == 0 ? null : row.PrinterIds,
                    Modules = row.ModuleIds.Count == 0 ? null : row.ModuleIds,
                    OtherFields = row.OtherFields,
                },
                cancellationToken).ConfigureAwait(false);
            return ConfirmHost(created);
        }

        var host = await client.UpdateHostAsync(
            id,
            new FogHostUpdate
            {
                Name = row.Name,
                Description = row.Description,
                ImageId = row.ImageId,
                AdDomain = row.Domain,
                AdOu = row.OrganizationalUnit,
                UseAd = row.JoinsDomain,
                OtherFields = row.OtherFields,
            },
            cancellationToken).ConfigureAwait(false);
        ConfirmHost(host);
        var known = (host.Macs ?? []).Select(m => FogMacAddress.TryNormalize(m, out var mac) ? mac : m).ToList();
        if (known.Count > 0 && row.Macs.Except(known, StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } added)
        {
            var updated = await client.UpdateHostAsync(id, new FogHostUpdate { Macs = [.. known, .. added] }, cancellationToken).ConfigureAwait(false);
            ConfirmHost(updated);
        }

        foreach (var group in groupIds)
        {
            await client.AddHostsToGroupAsync(group, [id], cancellationToken).ConfigureAwait(false);
        }

        if (row.SnapinIds.Count > 0)
        {
            await client.AddSnapinsToHostsAsync([id], row.SnapinIds, cancellationToken).ConfigureAwait(false);
        }

        if (row.PrinterIds.Count > 0 || row.ModuleIds.Count > 0)
        {
            var links = new JsonObject();
            FogRequestJson.AddIds(links, "printers", row.PrinterIds.Count == 0 ? null : row.PrinterIds);
            FogRequestJson.AddIds(links, "modules", row.ModuleIds.Count == 0 ? null : row.ModuleIds);
            await client.JoinAsync(FogClasses.Host, [id], links, cancellationToken).ConfigureAwait(false);
        }

        return id;

        // Un PUT remplace toutes les MAC. Ne pas réutiliser les adresses d'une autre fiche.
        int ConfirmHost(FogHost saved)
        {
            if (saved.Id is > 0 and { } confirmed && (row.ExistingId is null || confirmed == row.ExistingId))
            {
                return confirmed;
            }

            throw new InvalidDataException("FOG n'a pas confirmé l'identifiant de l'hôte. Vérifiez sa fiche avant de relancer l'import.");
        }
    }

    /// <summary>Objet désigné par son nom, sinon par son numéro ; null s'il n'existe pas.</summary>
    private static int? Find<T>(IReadOnlyList<T> items, Dictionary<string, int> byName, string text)
        where T : FogEntity =>
        byName.TryGetValue(text, out var id) || (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && items.Any(i => i.Id == id)) ? id : null;

    private static IEnumerable<string> List(string? cell) =>
        (cell ?? string.Empty).Split(['|', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static Dictionary<string, int> ByName<T>(IEnumerable<T> items, Func<T, string?> name)
        where T : FogEntity
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item.Id is { } id && !string.IsNullOrEmpty(name(item)))
            {
                result.TryAdd(name(item)!, id);
            }
        }

        return result;
    }
}

/// <summary>Objet de FOG réduit à son nom (imprimante, module, architecture, modèle).</summary>
internal sealed class FogNamedRow : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }
}
