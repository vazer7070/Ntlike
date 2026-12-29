using System.Text.Json;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Deployment.Fog.ModelDrivers;

/// <summary>Poste d'un serveur FOG et modèle relevé par son inventaire.</summary>
/// <param name="Id">Numéro de l'hôte.</param>
/// <param name="Name">Nom de l'hôte.</param>
public sealed record FogFleetHost(int Id, string Name)
{
    public string? Manufacturer { get; init; }

    /// <summary><c>sysproduct</c> ; null si l'hôte n'a jamais été inventorié.</summary>
    public string? Model { get; init; }

    /// <summary><c>sysversion</c> : nom commercial chez Lenovo.</summary>
    public string? Version { get; init; }

    /// <summary><c>mbproductname</c>.</summary>
    public string? Board { get; init; }

    /// <summary>Noms que FOS compare aux modèles ; l'inventaire ne garde pas la référence (SKU), que FOS lit aussi.</summary>
    public IReadOnlyList<string> Names => [.. new[] { Model, Version, Board }.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim())];
}

/// <summary>État des pilotes d'un modèle dans les réglages FOG du preset.</summary>
public enum FogDriversState
{
    /// <summary>Aucune entrée du preset ne désigne ce modèle.</summary>
    NoEntry,

    /// <summary>Le dossier n'existe pas, ou le pack n'est pas encore téléchargé.</summary>
    FolderMissing,

    /// <summary>Le dossier n'a aucun pilote pour cette architecture.</summary>
    FolderEmpty,

    /// <summary>Des pilotes sont là, mais aucun matériel importé ne dit s'ils suffisent.</summary>
    NotChecked,

    /// <summary>Un périphérique de ce modèle reste sans pilote, à vérifier, ou servi par un pilote générique.</summary>
    Incomplete,

    /// <summary>Tous les périphériques ont un pilote.</summary>
    Complete,
}

/// <summary>Modèle du parc et ce que FOS lui déposera.</summary>
public sealed record FogFleetModel(string Name, FogDriversState State)
{
    public IReadOnlyList<FogFleetHost> Hosts { get; init; } = [];

    /// <summary>Entrées du preset qui le désignent.</summary>
    public IReadOnlyList<FogModelDrivers> Entries { get; init; } = [];

    /// <summary>Couverture de Windows installé ; null sans matériel importé pour ce modèle.</summary>
    public ImageCoverage? Coverage { get; init; }

    /// <summary>Les pilotes de l'image ont été lus.</summary>
    public bool IsImageKnown { get; init; }

    /// <summary>État en une ligne.</summary>
    public string Text => State switch
    {
        FogDriversState.NoEntry => "Aucun dossier de pilotes",
        FogDriversState.FolderMissing => Entries.Any(e => e.Pack is not null && string.IsNullOrWhiteSpace(e.Path)) ? "Pack à télécharger" : "Dossier introuvable",
        FogDriversState.FolderEmpty => "Aucun pilote dans le dossier",
        FogDriversState.NotChecked => "Matériel non importé",
        FogDriversState.Incomplete => Coverage switch
        {
            { Missing.Count: > 0 and var missing } => $"{missing} périphérique{(missing > 1 ? "s" : string.Empty)} sans pilote",
            { Unknown.Count: 0 } generic => PresetCoverage.TextOf(generic),
            _ => IsImageKnown ? "À vérifier" : "À vérifier avec une image",
        },
        _ => "Complet",
    };
}

/// <summary>Compare le parc d'un serveur FOG aux pilotes par modèle d'un preset.</summary>
public static class FogFleet
{
    /// <summary>Lit les hôtes et leur inventaire.</summary>
    public static async Task<IReadOnlyList<FogFleetHost>> ReadAsync(FogApiClient client, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var hosts = await client.ListAllAsync<FogHost>(FogClasses.Host, null, cancellationToken).ConfigureAwait(false);
        var rows = await client.ListAllAsync<Row>(FogClasses.Inventory, null, cancellationToken).ConfigureAwait(false);
        var inventory = new Dictionary<int, Row>();
        foreach (var row in rows)
        {
            if (Number(row, "hostID") is { } host)
            {
                inventory[host] = row;
            }
        }

        return [.. hosts.Where(h => h.Id is not null).Select(h =>
        {
            var row = inventory.GetValueOrDefault(h.Id!.Value);
            return new FogFleetHost(h.Id.Value, h.Name ?? string.Empty)
            {
                Manufacturer = Text(row, "sysman"),
                Model = Text(row, "sysproduct"),
                Version = Text(row, "sysversion"),
                Board = Text(row, "mbproductname"),
            };
        })];
    }

    /// <summary>Vrai si FOS déposerait les pilotes de cette entrée sur un poste qui porte l'un de ces noms.</summary>
    public static bool Matches(FogModelDrivers entry, IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(names);
        var wanted = entry.Model.Trim();
        return wanted.Length > 0 && names.Select(n => n.Trim()).Any(n => entry.Match switch
        {
            FogModelMatch.Prefix => n.StartsWith(wanted, StringComparison.OrdinalIgnoreCase),
            FogModelMatch.Contains => n.Contains(wanted, StringComparison.OrdinalIgnoreCase),
            _ => n.Equals(wanted, StringComparison.OrdinalIgnoreCase),
        });
    }

    /// <summary>
    /// Un élément par modèle : ceux du serveur, puis les entrées du preset et le matériel importé qu'aucun hôte ne porte. Les modèles à compléter d'abord.
    /// Les postes d'un modèle que les entrées ne désignent pas tous (types de machine de Lenovo) ont une ligne par dossier reçu.
    /// </summary>
    /// <param name="hosts">Postes du serveur ; vide sans serveur.</param>
    /// <param name="entries">Entrées du preset, packs déjà remplacés par leur dossier.</param>
    /// <param name="request">Matériel importé, sources et base de pilotes de l'image installée.</param>
    /// <param name="expand">Développe un chemin ; null = jeton sans valeur.</param>
    /// <param name="inputs">Fichiers.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static IReadOnlyList<FogFleetModel> Compare(
        IReadOnlyList<FogFleetHost> hosts,
        IEnumerable<FogModelDrivers> entries,
        CoverageRequest request,
        Func<string, string?> expand,
        IPlanInputs inputs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(expand);
        ArgumentNullException.ThrowIfNull(inputs);
        var active = entries.Where(e => e is { Enabled: true } && !string.IsNullOrWhiteSpace(e.Model)).ToList();
        var folders = active.ToDictionary(e => e, e => FolderOf(e, expand, inputs), (IEqualityComparer<FogModelDrivers>)ReferenceEqualityComparer.Instance);
        var hardware = request.Hardware.Models();
        var usedEntries = new HashSet<FogModelDrivers>(ReferenceEqualityComparer.Instance);
        var usedHardware = new HashSet<HardwareModel>(ReferenceEqualityComparer.Instance);
        var result = new List<FogFleetModel>();

        FogFleetModel Describe(string name, IReadOnlyList<string> names, IReadOnlyList<FogFleetHost> of, HardwareModel? model)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var matching = active.Where(e => Matches(e, names)).ToList();
            usedEntries.UnionWith(matching);
            var state = matching.Count == 0 ? FogDriversState.NoEntry
                : matching.Any(e => folders[e] is null) ? FogDriversState.FolderMissing
                : FogDriversState.NotChecked;
            ImageCoverage? coverage = null;
            var isKnown = request.Databases.ContainsKey(ImageTargets.Install);
            var own = matching.Where(e => folders[e] is not null).Select(e => new FogModelFolder(e, folders[e]!) { ServesAll = true }).ToList();
            if (state == FogDriversState.NotChecked && !own.Exists(f => DriverSet.Read(inputs, f.Path, true, FogModelFolder.SourceName, request.Platform, null, cancellationToken).Count > 0))
            {
                state = FogDriversState.FolderEmpty;
            }

            if (model is not null)
            {
                usedHardware.Add(model);
                var needs = request with { Hardware = new HardwareList { Computers = model.Computers }, ModelFolders = own, Images = [ImageTargets.Install] };
                if (model.Computers.FirstOrDefault(c => !c.Accepts(request.ImageArchitecture)) is { } other)
                {
                    // Cette image n'ira pas sur ce modèle : seul son dossier compte, pour son architecture.
                    isKnown = false;
                    needs = needs with { ImageArchitecture = other.Architecture, Platform = request.Platform with { Architecture = other.Architecture }, Sources = [], Databases = new Dictionary<ImageTargets, DriverDatabase>() };
                }

                coverage = PresetCoverage.Of(needs, inputs, cancellationToken).Models[0].Images[0];

                // Un modèle que l'image couvre déjà n'a pas besoin de dossier, même avec un pilote générique.
                var isCovered = coverage.Devices.Count > 0 && coverage.Missing.Count + coverage.Unknown.Count == 0;
                state = isCovered && (state is FogDriversState.NoEntry or FogDriversState.NotChecked) ? (coverage.IsComplete ? FogDriversState.Complete : FogDriversState.Incomplete)
                    : state == FogDriversState.NotChecked ? FogDriversState.Incomplete
                    : state;
            }

            return new FogFleetModel(name, state) { Hosts = of, Entries = matching, Coverage = coverage, IsImageKnown = isKnown };
        }

        // Entrées qui désignent un poste : FOS lui copie ces dossiers, et aucun autre.
        string Matching(IReadOnlyList<string> names) => string.Join('|', active.Select((e, i) => Matches(e, names) ? i : -1).Where(i => i >= 0));
        foreach (var model in hosts.Where(h => h.Names.Count > 0).GroupBy(ModelNameOf, StringComparer.OrdinalIgnoreCase))
        {
            var groups = model.GroupBy(h => Matching(h.Names)).ToList();
            foreach (var group in groups)
            {
                var first = group.First();
                var known = hardware.FirstOrDefault(m => m.Name.Equals(model.Key, StringComparison.OrdinalIgnoreCase))
                    ?? hardware.FirstOrDefault(m => m.Computers.Any(c => c.Model is { } name && name.Trim().Equals(first.Model, StringComparison.OrdinalIgnoreCase)));
                var types = groups.Count > 1 ? $" ({string.Join(", ", group.Select(h => h.Names[0]).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(3))})" : string.Empty;
                result.Add(Describe((IdentityOf(first)?.Display ?? first.Names[0]) + types, first.Names, [.. group.OrderBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase)], known));
            }
        }

        foreach (var model in hardware.Where(m => !usedHardware.Contains(m)).ToList())
        {
            foreach (var group in model.Computers.GroupBy(c => Matching(NamesOf(c))))
            {
                result.Add(Describe(model.Name, NamesOf(group.First()), [], new HardwareModel(model.Name, [.. group])));
            }
        }

        foreach (var entry in active.Where(e => !usedEntries.Contains(e)))
        {
            result.Add(Describe(entry.Model.Trim(), [entry.Model], [], null));
        }

        return [.. result.OrderBy(r => r.State).ThenByDescending(r => r.Hosts.Count).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static Downloads.Drivers.ComputerIdentity? IdentityOf(FogFleetHost host) => Downloads.Drivers.ComputerIdentity.From(host.Manufacturer, host.Model, host.Version, null, host.Board);

    /// <summary>Le même nom que pour le matériel importé : constructeur et nom commercial.</summary>
    private static string ModelNameOf(FogFleetHost host) => new HardwareComputer { Name = host.Names[0], Manufacturer = host.Manufacturer, Model = host.Model, Version = host.Version, Board = host.Board }.ModelName;

    /// <summary>Noms que FOS compare aux modèles.</summary>
    internal static IReadOnlyList<string> NamesOf(HardwareComputer computer) =>
        [.. new[] { computer.Model, computer.Version, computer.Sku, computer.Board }.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Dossier d'une entrée ; null s'il n'existe pas ou si son pack n'est pas téléchargé.</summary>
    internal static string? FolderOf(FogModelDrivers entry, Func<string, string?> expand, IPlanInputs inputs) =>
        string.IsNullOrWhiteSpace(entry.Path) || expand(entry.Path) is not { } path || !inputs.DirectoryExists(path) ? null : path;

    private static string? Text(Row? row, string name) =>
        row?.Extra is { } values && values.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString()?.Trim() is { Length: > 0 } text ? text : null;

    private static int? Number(Row row, string name) => row.Extra is not { } values || !values.TryGetValue(name, out var value) ? null : value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt32(out var number) => number,
        JsonValueKind.String when int.TryParse(value.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var number) => number,
        _ => null,
    };

    private sealed class Row : FogEntity;
}
