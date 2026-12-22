using System.Text;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Champ d'un hôte rempli par une colonne d'un fichier CSV.</summary>
public enum FogHostField
{
    Name,

    /// <summary>Une ou plusieurs adresses, séparées par une espace, <c>|</c> ou une virgule.</summary>
    Macs,

    Description,

    /// <summary>Nom de l'image.</summary>
    Image,

    /// <summary>Noms des groupes, séparés par <c>|</c> ou <c>,</c>.</summary>
    Groups,

    /// <summary>Noms des snapins, séparés par <c>|</c> ou <c>,</c>.</summary>
    Snapins,

    Domain,
    OrganizationalUnit,
}

/// <summary>Fichier CSV lu : séparateur et présence d'une ligne de titres sont déduits du contenu.</summary>
public sealed class FogHostCsv
{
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
    };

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

    /// <summary>Lit un texte CSV (guillemets acceptés, séparateur <c>;</c>, <c>,</c>, tabulation ou <c>|</c>).</summary>
    public static FogHostCsv Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.TrimStart('\uFEFF');
        var separator = new[] { ';', ',', '\t', '|' }
            .Select(c => (Separator: c, Columns: Split(text, c).Take(20).Select(r => r.Cells.Count).DefaultIfEmpty(0).Min()))
            .MaxBy(c => c.Columns).Separator;
        var rows = Split(text, separator);
        if (rows.Count == 0)
        {
            return new FogHostCsv([], [], separator, false);
        }

        var hasHeader = !rows[0].Cells.Any(c => FogMacAddress.TryNormalize(c, out _));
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
            var column = Enumerable.Range(0, Headers.Count).FirstOrDefault(i => Rows.Take(20).Any(r => i < r.Cells.Count && FogMacAddress.TryNormalize(r.Cells[i], out _)), -1);
            if (column >= 0)
            {
                mapping[FogHostField.Macs] = column;
            }
        }

        if (!mapping.ContainsKey(FogHostField.Name) && !HasHeader)
        {
            var column = Enumerable.Range(0, Headers.Count)
                .FirstOrDefault(i => !mapping.ContainsValue(i) && Rows.Count > 0 && Rows.All(r => i < r.Cells.Count && FogHostNames.IsValid(r.Cells[i])), -1);
            if (column >= 0)
            {
                mapping[FogHostField.Name] = column;
            }
        }

        return mapping;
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

    /// <summary>Image des lignes qui n'en nomment pas.</summary>
    public int? DefaultImageId { get; init; }

    /// <summary>Groupes ajoutés à tous les hôtes.</summary>
    public IReadOnlyList<string> Groups { get; init; } = [];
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

    public string? Description { get; init; }

    public string? ImageName { get; init; }

    public int? ImageId { get; init; }

    public IReadOnlyList<string> Groups { get; init; } = [];

    public IReadOnlyList<int> SnapinIds { get; init; } = [];

    public string? Domain { get; init; }

    public string? OrganizationalUnit { get; init; }

    /// <summary>Hôte déjà enregistré.</summary>
    public int? ExistingId { get; init; }

    /// <summary>Motif d'une ligne inutilisable.</summary>
    public string? Problem { get; init; }
}

/// <summary>Résultat d'une ligne ; <paramref name="Error"/> est null en cas de succès.</summary>
public sealed record FogHostImportResult(FogHostImportRow Row, int? HostId, string? Error);

/// <summary>Import d'hôtes : contrôle de toutes les lignes, puis envoi. Relancer l'import après une coupure reprend où il en était.</summary>
public static class FogHostImporter
{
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
        var page = new FogQuery { Length = 500 };
        var hosts = await client.ListAllAsync<FogHost>(FogClasses.Host, page, cancellationToken).ConfigureAwait(false);
        var macs = await client.ListAllAsync<FogMacAddressAssociation>("macaddressassociation", page, cancellationToken).ConfigureAwait(false);
        var images = await client.ListAllAsync<FogImage>(FogClasses.Image, page, cancellationToken).ConfigureAwait(false);
        var snapins = options.Mapping.ContainsKey(FogHostField.Snapins)
            ? await client.ListAllAsync<FogSnapin>(FogClasses.Snapin, page, cancellationToken).ConfigureAwait(false)
            : [];

        var hostByMac = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in macs)
        {
            if (row.HostId is { } id && FogMacAddress.TryNormalize(row.Mac, out var mac))
            {
                hostByMac[mac] = id;
            }
        }

        var hostByName = ByName(hosts, h => h.Name);
        var imageByName = ByName(images, i => i.Name);
        var snapinByName = ByName(snapins, s => s.Name);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        return csv.Rows.Select(r => Check(r.Line, r.Cells)).ToList();

        FogHostImportRow Check(int line, IReadOnlyList<string> cells)
        {
            string? Cell(FogHostField field) =>
                options.Mapping.TryGetValue(field, out var column) && column >= 0 && column < cells.Count && cells[column].Length > 0 ? cells[column] : null;

            var name = Cell(FogHostField.Name);
            var addresses = new List<string>();
            FogHostImportRow Invalid(string problem) => new() { Line = line, Action = FogHostImportAction.Invalid, Name = name ?? string.Empty, Macs = addresses, Problem = problem };

            foreach (var part in (Cell(FogHostField.Macs) ?? string.Empty).Split([' ', '|', ','], StringSplitOptions.RemoveEmptyEntries))
            {
                if (!FogMacAddress.TryNormalize(part, out var mac))
                {
                    return Invalid($"adresse MAC invalide : « {part} »");
                }

                addresses.Add(mac);
            }

            if (addresses.Count == 0)
            {
                return Invalid("aucune adresse MAC");
            }

            // Comme FOG : un poste sans nom prend son adresse MAC.
            name ??= addresses[0].Replace(":", string.Empty, StringComparison.Ordinal);
            if (FogHostNames.Validate(name) is { } nameProblem)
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
                if (!imageByName.TryGetValue(imageName, out var image))
                {
                    return Invalid($"l'image « {imageName} » n'existe pas dans FOG");
                }

                imageId = image;
            }

            var snapinIds = new List<int>();
            foreach (var snapin in List(Cell(FogHostField.Snapins)))
            {
                if (!snapinByName.TryGetValue(snapin, out var id))
                {
                    return Invalid($"le snapin « {snapin} » n'existe pas dans FOG");
                }

                snapinIds.Add(id);
            }

            var owners = addresses.Where(hostByMac.ContainsKey).Select(m => hostByMac[m]).Distinct().ToList();
            var sameName = hostByName.TryGetValue(name, out var byName) ? byName : (int?)null;
            if (owners.Count > 1)
            {
                return Invalid("ces adresses MAC sont à plusieurs hôtes");
            }

            if (owners.Count == 1 && sameName is { } named && named != owners[0])
            {
                return Invalid($"le nom « {name} » est à un autre hôte");
            }

            var existing = owners.Count == 1 ? owners[0] : sameName;
            return new FogHostImportRow
            {
                Line = line,
                Name = name,
                Macs = addresses,
                Description = Cell(FogHostField.Description),
                ImageName = imageName,
                ImageId = imageId,
                Groups = List(Cell(FogHostField.Groups)).Concat(options.Groups).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                SnapinIds = snapinIds,
                Domain = Cell(FogHostField.Domain),
                OrganizationalUnit = Cell(FogHostField.OrganizationalUnit),
                ExistingId = existing,
                Action = existing is null ? FogHostImportAction.Create : options.UpdateExisting ? FogHostImportAction.Update : FogHostImportAction.Skip,
            };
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
        foreach (var name in work.SelectMany(r => r.Groups).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var group = await client.FindGroupByNameAsync(name, cancellationToken).ConfigureAwait(false)
                ?? await client.CreateGroupAsync(new FogGroupDefinition { Name = name }, cancellationToken).ConfigureAwait(false);
            if (group.Id is { } id)
            {
                groups[name] = id;
            }
        }

        foreach (var row in work)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FogHostImportResult result;
            try
            {
                result = new FogHostImportResult(row, await SendAsync(client, row, groups, cancellationToken).ConfigureAwait(false), null);
            }
            catch (Exception ex) when (ex is FogApiException or ArgumentException)
            {
                result = new FogHostImportResult(row, row.ExistingId, ex.Message);
            }

            results.Add(result);
            progress?.Report(result);
        }

        return results;
    }

    private static async Task<int?> SendAsync(FogApiClient client, FogHostImportRow row, Dictionary<string, int> groups, CancellationToken cancellationToken)
    {
        var groupIds = row.Groups.Where(groups.ContainsKey).Select(g => groups[g]).ToList();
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
                    UseAd = row.Domain is null ? null : true,
                    Groups = groupIds.Count == 0 ? null : groupIds,
                    Snapins = row.SnapinIds.Count == 0 ? null : row.SnapinIds,
                },
                cancellationToken).ConfigureAwait(false);
            return created.Id;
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
                UseAd = row.Domain is null ? null : true,
            },
            cancellationToken).ConfigureAwait(false);
        var known = (host.Macs ?? []).Select(m => FogMacAddress.TryNormalize(m, out var mac) ? mac : m).ToList();
        if (known.Count > 0 && row.Macs.Except(known, StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } added)
        {
            await client.UpdateHostAsync(id, new FogHostUpdate { Macs = [.. known, .. added] }, cancellationToken).ConfigureAwait(false);
        }

        foreach (var group in groupIds)
        {
            await client.AddHostsToGroupAsync(group, [id], cancellationToken).ConfigureAwait(false);
        }

        if (row.SnapinIds.Count > 0)
        {
            await client.AddSnapinsToHostsAsync([id], row.SnapinIds, cancellationToken).ConfigureAwait(false);
        }

        return id;
    }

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
