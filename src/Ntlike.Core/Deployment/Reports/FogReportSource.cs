using System.Globalization;
using System.Text.Json.Serialization;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Reports;

/// <summary>Hôte de FOG, avec les dates que le rapport complète.</summary>
internal sealed class FogReportHost : FogEntity
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("imageID")]
    public int? ImageId { get; set; }

    [JsonPropertyName("imagename")]
    public string? ImageName { get; set; }

    /// <summary>Absent des listes de FOG, comme le domaine et l'unité : seule la fiche de l'hôte les donne.</summary>
    [JsonPropertyName("useAD")]
    public string? UseAd { get; set; }

    [JsonPropertyName("ADDomain")]
    public string? AdDomain { get; set; }

    [JsonPropertyName("ADOU")]
    public string? AdOu { get; set; }

    [JsonPropertyName("deployed")]
    public DateTimeOffset? Deployed { get; set; }

    [JsonPropertyName("agentCheckin")]
    public DateTimeOffset? AgentCheckin { get; set; }

    /// <summary>Secure Boot vu par iPXE au dernier démarrage réseau, ou par l'agent.</summary>
    [JsonPropertyName("sbstate")]
    public string? SecureBootState { get; set; }
}

/// <summary>Exécution d'un snapin (<c>/snapintask</c>).</summary>
internal sealed class FogSnapinTask : FogEntity
{
    [JsonPropertyName("hostID")]
    public int? HostId { get; set; }

    [JsonPropertyName("snapinID")]
    public int? SnapinId { get; set; }

    [JsonPropertyName("checkin")]
    public DateTimeOffset? CheckedIn { get; set; }

    [JsonPropertyName("complete")]
    public DateTimeOffset? Completed { get; set; }

    /// <summary>Fin de la sortie du snapin (4096 octets).</summary>
    [JsonPropertyName("details")]
    public string? Details { get; set; }
}

/// <summary>Domaine vu par l'agent FOG (<c>/hostdirectory</c>).</summary>
internal sealed class FogHostDirectory : FogEntity
{
    [JsonPropertyName("hostID")]
    public int? HostId { get; set; }

    [JsonPropertyName("joined")]
    public bool? Joined { get; set; }

    [JsonPropertyName("domain")]
    public string? Domain { get; set; }
}

/// <summary>Matériel d'un hôte (<c>/inventory</c>).</summary>
internal sealed class FogHostHardware : FogEntity
{
    [JsonPropertyName("hostID")]
    public int? HostId { get; set; }

    [JsonPropertyName("sysman")]
    public string? Manufacturer { get; set; }

    [JsonPropertyName("sysproduct")]
    public string? Product { get; set; }

    [JsonPropertyName("sysserial")]
    public string? Serial { get; set; }
}

/// <summary>Association snapin ↔ hôte (<c>/snapinassociation</c>).</summary>
internal sealed class FogSnapinAssociation : FogEntity
{
    [JsonPropertyName("hostID")]
    public int? HostId { get; set; }

    [JsonPropertyName("snapinID")]
    public int? SnapinId { get; set; }
}

/// <summary>Demande de rapport envoyée à un hôte.</summary>
/// <param name="Host">Nom de l'hôte.</param>
/// <param name="Error">Refus de FOG ; null si la demande est partie.</param>
public sealed record FogReportRequest(string Host, string? Error);

/// <summary>
/// Rapports rendus à FOG par le snapin « NTLike - Rapport ». Un hôte déployé qui a ce snapin, ou l'image du preset, est dans la liste même sans
/// rapport ; l'agent FOG complète alors ce qu'il sait (modèle, domaine).
/// </summary>
public static class FogReportSource
{
    private const int PageSize = 200;

    /// <param name="client">Serveur.</param>
    /// <param name="preset">Preset auquel comparer ; null = seulement FOG.</param>
    /// <param name="onlyPreset">Seulement les ordinateurs de ce preset : son image dans FOG, ou dans leur rapport.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static async Task<IReadOnlyList<ComputerReportEntry>> ReadAsync(FogApiClient client, Preset? preset = null, bool onlyPreset = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var snapins = await SnapinsAsync(client, cancellationToken).ConfigureAwait(false);
        var tasks = new Dictionary<int, List<FogSnapinTask>>();
        var expected = new HashSet<int>();
        if (snapins.Count > 0)
        {
            var ids = string.Join(',', snapins.Select(s => Id(s.Id ?? 0)));
            foreach (var task in await client.ListAllAsync<FogSnapinTask>(FogClasses.SnapinTask, new FogQuery { Length = PageSize }.Where("snapinID", ids), cancellationToken).ConfigureAwait(false))
            {
                if (task.HostId is { } host)
                {
                    (tasks.TryGetValue(host, out var list) ? list : tasks[host] = []).Add(task);
                }
            }

            foreach (var association in await AssociationsAsync(client, snapins, cancellationToken).ConfigureAwait(false))
            {
                expected.Add(association.HostId ?? 0);
            }
        }

        var image = preset is null ? null : new FogPublishInputs().ImageName(preset);
        var entries = new List<ComputerReportEntry>();
        var reported = new List<(FogReportHost Host, ComputerReport Report)>();
        var missing = new List<(FogReportHost Host, ComputerReport? Old)>();
        foreach (var host in await client.ListAllAsync<FogReportHost>(FogClasses.Host, new FogQuery { Length = PageSize }, cancellationToken).ConfigureAwait(false))
        {
            var ran = tasks.GetValueOrDefault(host.Id ?? 0) ?? [];
            var last = ran
                .Select(t => (Task: t, Report: ComputerReport.ParseOutput(t.Details)))
                .Where(t => t.Report is not null)
                .OrderBy(t => t.Task.Completed ?? t.Task.CheckedIn ?? DateTimeOffset.MinValue).ThenBy(t => t.Task.Id)
                .LastOrDefault();
            var isPreset = image is not null && string.Equals(host.ImageName?.Trim(), image, StringComparison.OrdinalIgnoreCase);
            if (onlyPreset && !isPreset && !(last.Report is { } known && string.Equals(known.Image.Preset, preset!.Name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            // Ces dates sont à l'heure du serveur ; celle de l'ordinateur peut être fausse.
            if (last.Report is { } report && (host.Deployed is not { } deployed || (last.Task.Completed ?? last.Task.CheckedIn) is not { } received || received >= deployed))
            {
                reported.Add((host, report));
            }
            else if (host.Deployed is not null && (last.Report is not null || ran.Count > 0 || isPreset || expected.Contains(host.Id ?? 0)))
            {
                missing.Add((host, last.Report));
            }
        }

        await ReadDomainsAsync(client, reported, cancellationToken).ConfigureAwait(false);
        entries.AddRange(reported.Select(r => (ComputerReportEntry.Of(r.Report) with { HostId = r.Host.Id, Deployed = r.Host.Deployed, AgentSeen = r.Host.AgentCheckin, FogSecureBoot = SecureBootText(r.Host.SecureBootState) }).With(ComputerReportReview.Compare(r.Report, preset, r.Host, image))));
        if (missing.Count > 0)
        {
            entries.AddRange(await MissingAsync(client, missing, cancellationToken).ConfigureAwait(false));
        }

        return [.. entries.OrderBy(e => e.Name, ComputerReportEntry.NaturalOrder)];
    }

    /// <summary>Demande un nouveau rapport : une tâche du seul snapin de rapport, faite au prochain passage du client FOG.</summary>
    /// <param name="client">Serveur.</param>
    /// <param name="entries">Ordinateurs lus dans FOG.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static async Task<IReadOnlyList<FogReportRequest>> RequestAsync(FogApiClient client, IEnumerable<ComputerReportEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(entries);
        var snapins = await SnapinsAsync(client, cancellationToken).ConfigureAwait(false);
        var associations = (snapins.Count < 2 ? [] : await AssociationsAsync(client, snapins, cancellationToken).ConfigureAwait(false)).OrderByDescending(a => a.Id).ToLookup(a => a.HostId, a => a.SnapinId);
        var results = new List<FogReportRequest>();
        foreach (var entry in entries.Where(e => e.HostId is not null))
        {
            // Celui du preset qui a fait l'image, sinon celui que FOG donne à l'hôte. Le snapin d'un autre preset dirait autre chose, et celui
            // d'une image Linux ne se lance jamais sous Windows.
            var snapin = Named(entry.Report?.Image.Preset) ?? associations[entry.HostId].Select(id => snapins.FirstOrDefault(s => s.Id == id)).FirstOrDefault(s => s is not null)
                ?? Named(entry.Image) ?? (snapins.Count == 1 ? snapins[0] : null);
            if (snapin is null)
            {
                results.Add(new FogReportRequest(entry.Name, snapins.Count == 0 ? "Aucun snapin de rapport sur le serveur." : "Aucun snapin de rapport associé à cet hôte."));
                continue;
            }

            try
            {
                await client.LaunchTaskAsync(FogTaskTarget.Host(entry.HostId!.Value), new FogTaskOptions { TaskTypeId = FogTaskTypes.SingleSnapin, SnapinId = snapin.Id }, cancellationToken: cancellationToken).ConfigureAwait(false);
                results.Add(new FogReportRequest(entry.Name, null));
            }
            catch (Exception ex) when (ex is FogPreconditionException || ex is FogApiException { IsUnauthorized: false, IsForbidden: false })
            {
                results.Add(new FogReportRequest(entry.Name, ex.Message));
            }
        }

        return results;

        FogSnapin? Named(string? preset) => string.IsNullOrWhiteSpace(preset) ? null
            : snapins.FirstOrDefault(s => string.Equals(s.Name, FogReportSnapin.SnapinNameOf(new Preset { Name = preset }), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Domaine demandé par FOG, hôte par hôte ; inutile quand l'image attendait déjà un domaine, que l'ordinateur a comparé lui-même.</summary>
    private static Task ReadDomainsAsync(FogApiClient client, IEnumerable<(FogReportHost Host, ComputerReport Report)> hosts, CancellationToken cancellationToken) =>
        Parallel.ForEachAsync(
            hosts.Where(h => h.Report.Domain.Expected.Length == 0 && h.Host.UseAd is null),
            new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = cancellationToken },
            async (item, token) =>
            {
                if (await client.GetAsync<FogReportHost>(FogClasses.Host, item.Host.Id ?? 0, token).ConfigureAwait(false) is { } details)
                {
                    (item.Host.UseAd, item.Host.AdDomain, item.Host.AdOu) = (details.UseAd, details.AdDomain, details.AdOu);
                }
            });

    private static async Task<IReadOnlyList<FogSnapin>> SnapinsAsync(FogApiClient client, CancellationToken cancellationToken) =>
        [.. (await client.ListAllAsync<FogSnapin>(FogClasses.Snapin, new FogQuery { Length = PageSize }, cancellationToken).ConfigureAwait(false)).Where(FogReportSnapin.IsReport)];

    private static Task<IReadOnlyList<FogSnapinAssociation>> AssociationsAsync(FogApiClient client, IEnumerable<FogSnapin> snapins, CancellationToken cancellationToken) =>
        client.ListAllAsync<FogSnapinAssociation>(FogClasses.SnapinAssociation, new FogQuery { Length = PageSize }.Where("snapinID", string.Join(',', snapins.Select(s => Id(s.Id ?? 0)))), cancellationToken);

    private static async Task<IEnumerable<ComputerReportEntry>> MissingAsync(FogApiClient client, List<(FogReportHost Host, ComputerReport? Old)> missing, CancellationToken cancellationToken)
    {
        var hardware = (await OptionalAsync<FogHostHardware>(FogClasses.Inventory).ConfigureAwait(false)).Where(h => h.HostId is not null).GroupBy(h => h.HostId!.Value).ToDictionary(g => g.Key, g => g.Last());
        var directories = (await OptionalAsync<FogHostDirectory>(FogClasses.HostDirectory).ConfigureAwait(false)).Where(h => h.HostId is not null).GroupBy(h => h.HostId!.Value).ToDictionary(g => g.Key, g => g.Last());
        return missing.Select(m =>
        {
            var (host, old) = m;
            var known = hardware.GetValueOrDefault(host.Id ?? 0);
            return new ComputerReportEntry
            {
                Name = host.Name ?? Id(host.Id ?? 0),
                Verdict = ComputerVerdict.Missing,
                Reasons = [$"Aucun rapport depuis le déploiement du {FrenchFormat.DateAndTime(host.Deployed!.Value)}", .. host.AgentCheckin is { } seen && seen > host.Deployed ? new[] { $"Agent FOG vu le {FrenchFormat.DateAndTime(seen)}" } : []],
                Deployed = host.Deployed,
                AgentSeen = host.AgentCheckin,
                FogSecureBoot = SecureBootText(host.SecureBootState),
                HostId = host.Id,
                Image = host.ImageName ?? string.Empty,
                Model = known is not null ? ComputerReportText.Model(known.Manufacturer?.Trim() ?? string.Empty, known.Product?.Trim() ?? string.Empty) : old is not null ? ComputerReportText.Model(old.Computer.Manufacturer, old.Computer.Model) : string.Empty,
                Serial = known?.Serial?.Trim() ?? old?.Computer.Serial ?? string.Empty,
                Domain = directories.GetValueOrDefault(host.Id ?? 0) is { Joined: true, Domain: { } domain } ? domain : string.Empty,
            };
        });

        // Ces classes n'existent pas sur un ancien FOG, ou ne sont pas permises au jeton : la liste s'en passe.
        async Task<IReadOnlyList<T>> OptionalAsync<T>(string fogClass)
        {
            try
            {
                var found = new List<T>();
                foreach (var hosts in missing.Select(m => Id(m.Host.Id ?? 0)).Chunk(PageSize))
                {
                    found.AddRange(await client.ListAllAsync<T>(fogClass, new FogQuery { Length = PageSize }.Where("hostID", string.Join(',', hosts)), cancellationToken).ConfigureAwait(false));
                }

                return found;
            }
            catch (FogApiException)
            {
                return [];
            }
        }
    }

    private static string SecureBootText(string? state) => state switch { "enforcing" => "actif", "disabled" => "désactivé", "setup" => "mode configuration", _ => string.Empty };

    private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);
}
