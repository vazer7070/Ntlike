using System.Globalization;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Deployment.Fog.Registration;

/// <summary>État d'un hôte comparé au preset.</summary>
public enum FogHostSyncState
{
    /// <summary>Conforme au preset.</summary>
    Unchanged,

    /// <summary>Diffère du preset.</summary>
    ToUpdate,

    /// <summary>Corrigé, puis relu.</summary>
    Updated,

    /// <summary>FOG a refusé la correction, ou ne l'a pas gardée.</summary>
    Failed,
}

/// <summary>Écart d'un hôte.</summary>
/// <param name="Label">Propriété, en français.</param>
/// <param name="Before">Valeur du serveur ; null si elle n'est pas lisible.</param>
/// <param name="After">Valeur du preset.</param>
public sealed record FogHostDifference(string Label, string? Before, string After);

/// <summary>Hôte d'un groupe du preset.</summary>
/// <param name="Id">Numéro de l'hôte.</param>
/// <param name="Name">Nom sur le serveur au moment de la lecture.</param>
/// <param name="State">État.</param>
/// <param name="Changes">Écarts.</param>
/// <param name="Notes">Ce qui n'a pas pu être décidé ou corrigé, et pourquoi.</param>
public sealed record FogHostSyncRow(int Id, string Name, FogHostSyncState State, IReadOnlyList<FogHostDifference> Changes, IReadOnlyList<string> Notes)
{
    /// <summary>Seules les propriétés qui diffèrent.</summary>
    internal FogHostUpdate? Update { get; init; }

    internal DockPlan? Docks { get; init; }

    /// <summary>Rang d'écriture : un nom libéré par un autre hôte est repris après lui.</summary>
    internal int Order { get; init; }
}

/// <summary>Choix d'une synchronisation.</summary>
public sealed class FogHostSyncOptions
{
    /// <summary>Renomme les hôtes d'après leur adresse principale et le modèle de nom du preset.</summary>
    public bool Rename { get; init; }

    /// <summary>Envoie le mot de passe de jonction à tous les hôtes : FOG ne dit pas lequel il garde.</summary>
    public bool SendPassword { get; init; }
}

/// <summary>
/// Compare les hôtes des groupes du preset à ce qu'il demande (image, domaine, nom), puis corrige les écarts. Seul ce qui diffère est
/// écrit, et chaque hôte est relu.
/// </summary>
public sealed class FogHostSync(FogApiClient client, Preset preset, FogPublishInputs inputs, FogHostSyncOptions options)
{
    private FogOptions Fog => preset.Deployment.Fog;

    /// <summary>Groupes du preset : ceux de la publication et ceux de l'inscription.</summary>
    public static IReadOnlyList<string> Groups(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var fog = preset.Deployment.Fog;
        return [.. fog.Publish.Groups.Concat(fog.Registration.Enabled ? fog.Registration.Groups : [])
            .Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Modèle qui nomme les hôtes : celui de l'inscription s'il emploie les mots de Windows, sinon celui du poste ; null sans modèle.</summary>
    public static ComputerNameRule? NameRule(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var registration = preset.Deployment.Fog.Registration;
        return registration.Enabled && registration.Plugin.Enabled && FogRegistrationPlugin.UsesWindowsTokens(registration.NameMask) && FogRegistrationPlugin.MaskError(registration) is null
            ? new ComputerNameRule(registration.NameMask.Trim(), ComputerNameAddress.FogHost, NetworkAddress.Prefixes(preset.Unattend.ComputerNameIgnoredAddresses), preset.Unattend.ComputerNameFallback)
            : ComputerNameRule.FromPreset(preset);
    }

    /// <summary>Le client FOG joint les hôtes au domaine du preset.</summary>
    private bool GivesDomain => !string.IsNullOrWhiteSpace(preset.Domain.Domain) && (preset.Domain.Mode == DomainJoinMode.FogClient || Fog.Publish.GroupActiveDirectory);

    /// <summary>Groupes du preset que la dernière lecture n'a pas trouvés sur le serveur.</summary>
    public IReadOnlyList<string> MissingGroups { get; private set; } = [];

    /// <summary>Lit les hôtes et leurs écarts, sans rien écrire.</summary>
    /// <exception cref="InvalidOperationException">Le preset ne désigne aucun groupe présent sur le serveur, ou aucun modèle pour renommer.</exception>
    public async Task<IReadOnlyList<FogHostSyncRow>> CheckAsync(CancellationToken cancellationToken = default)
    {
        var names = Groups(preset);
        if (names.Count == 0)
        {
            throw new InvalidOperationException("Le preset ne nomme aucun groupe FOG.");
        }

        var ids = new SortedSet<int>();
        var missing = new List<string>();
        foreach (var name in names)
        {
            if ((await client.FindGroupByNameAsync(name, cancellationToken).ConfigureAwait(false))?.Id is not { } group)
            {
                missing.Add(name);
                continue;
            }

            ids.UnionWith(await client.ListGroupHostIdsAsync(group, cancellationToken).ConfigureAwait(false));
        }

        MissingGroups = missing;
        if (missing.Count == names.Count)
        {
            throw new InvalidOperationException($"Aucun de ces groupes n'est sur le serveur : {string.Join(", ", names)}.");
        }

        var imageName = inputs.ImageName(preset);
        var image = ids.Count == 0 ? null : (await client.FindImageByNameAsync(imageName, cancellationToken).ConfigureAwait(false))?.Id;
        var busy = ids.Count == 0 ? [] : (await client.ListActiveTasksAsync(cancellationToken).ConfigureAwait(false)).Select(t => t.HostId ?? 0).ToHashSet();
        var domain = GivesDomain && ids.Count > 0 ? await DomainAsync(cancellationToken).ConfigureAwait(false) : null;
        var hosts = new List<FogHost>();
        foreach (var id in ids)
        {
            if (await client.GetHostAsync(id, cancellationToken).ConfigureAwait(false) is { } host)
            {
                hosts.Add(host);
            }
        }

        var ignored = NetworkAddress.Prefixes(preset.Unattend.ComputerNameIgnoredAddresses);
        var addresses = ignored.Count > 0 && hosts.Count > 0
            ? (await client.ListAllAsync<FogMacAddressAssociation>(FogClasses.MacAssociation, new FogQuery { Length = 500 }, cancellationToken).ConfigureAwait(false)).ToLookup(a => a.HostId ?? 0)
            : null;
        var rule = NameRule(preset);
        var expected = rule is not null && hosts.Count > 0 && (options.Rename || domain is not null) ? await ExpectedAsync(client, rule, hosts, cancellationToken).ConfigureAwait(false) : [];
        var renames = options.Rename && hosts.Count > 0 ? await RenamesAsync(hosts, expected, cancellationToken).ConfigureAwait(false) : [];
        return hosts.Select(h => Compare(h, imageName, image, busy.Contains(h.Id!.Value), domain, addresses is null ? null : FogDocks.Plan(addresses[h.Id!.Value], ignored), renames.GetValueOrDefault(h.Id!.Value), IsProvisional(h, rule, expected.GetValueOrDefault(h.Id!.Value)))).ToList();
    }

    /// <summary>Écrit les écarts des hôtes à corriger, puis relit chacun. L'échec d'un hôte n'arrête pas les autres.</summary>
    /// <param name="rows">Résultat de <see cref="CheckAsync"/>, que l'utilisateur a pu réduire.</param>
    /// <param name="progress">Chaque hôte traité.</param>
    /// <param name="cancellationToken">Annulation, entre deux hôtes.</param>
    public async Task<IReadOnlyList<FogHostSyncRow>> ApplyAsync(IReadOnlyList<FogHostSyncRow> rows, IProgress<FogHostSyncRow>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var results = rows.ToList();
        foreach (var row in rows.Where(r => r.State == FogHostSyncState.ToUpdate).OrderBy(r => r.Order).ThenBy(r => r.Id))
        {
            cancellationToken.ThrowIfCancellationRequested();
            FogHostSyncRow result;
            try
            {
                // La fiche passe d'abord : si un dock est refusé, le nom et le domaine sont déjà justes.
                if (row.Update is not null)
                {
                    await client.UpdateHostAsync(row.Id, row.Update, cancellationToken).ConfigureAwait(false);
                }

                if (row.Docks is { HasChanges: true } docks)
                {
                    await FogDocks.ApplyAsync(client, row.Id, docks, cancellationToken).ConfigureAwait(false);
                }

                var saved = await client.GetHostAsync(row.Id, cancellationToken).ConfigureAwait(false);
                result = Missing(row.Update ?? new FogHostUpdate(), saved) is { } missing
                    ? row with { State = FogHostSyncState.Failed, Notes = [.. row.Notes, $"FOG n'a pas gardé : {missing}."] }
                    : row with { State = FogHostSyncState.Updated };
            }
            catch (Exception ex) when (ex is FogApiException or ArgumentException or InvalidDataException)
            {
                result = row with { State = FogHostSyncState.Failed, Notes = [.. row.Notes, ex.Message] };
            }

            results[results.FindIndex(r => r.Id == row.Id)] = result;
            progress?.Report(result);
        }

        return results;
    }

    private FogHostSyncRow Compare(FogHost host, string imageName, int? image, bool isBusy, DomainSettings? domain, DockPlan? docks, Rename? rename, bool isProvisional)
    {
        var changes = new List<FogHostDifference>();
        var notes = new List<string>();
        var name = rename?.Name;
        if (rename?.Problem is { } problem)
        {
            notes.Add(problem);
        }
        else if (name is not null)
        {
            changes.Add(new FogHostDifference("nom", host.Name, name));
        }

        int? newImage = null;
        if (image is null)
        {
            notes.Add($"L'image « {imageName} » n'est pas sur le serveur.");
        }
        else if (host.ImageId != image)
        {
            // FOG refuse de changer l'image d'un hôte dont une tâche est en cours.
            if (isBusy)
            {
                notes.Add("Image gardée : une tâche est en cours.");
            }
            else
            {
                newImage = image;
                changes.Add(new FogHostDifference("image", host.ImageName is { Length: > 0 } before ? before : null, imageName));
            }
        }

        // Un compte d'ordinateur ne doit pas être créé sous un nom provisoire.
        var isNamed = name is not null || !isProvisional;
        bool? useAd = null, enforce = null;
        string? adDomain = null, unit = null, user = null;
        SecretValue? password = null;
        if (domain is not null && !isNamed)
        {
            notes.Add("Domaine non donné : le nom reste à donner.");
        }
        else if (domain is not null)
        {
            var wasJoining = host.UseAd == "1";
            useAd = Different("jonction", wasJoining ? "oui" : "non", "oui") is null ? null : true;
            adDomain = Different("domaine", host.AdDomain, domain.Name);
            unit = Different("unité d'organisation", host.AdOu, domain.Unit);
            user = domain.User.Length == 0 ? null : Different("compte de jonction", host.AdUser, domain.User);
            if (domain.Enforce && host.Enforce != true)
            {
                enforce = true;
                changes.Add(new FogHostDifference("imposé même avec une session ouverte", "non", "oui"));
            }

            if (options.SendPassword || useAd is not null || adDomain is not null || user is not null)
            {
                password = preset.Domain.Password is { IsEmpty: false } secret ? secret : null;
                if (password is not null)
                {
                    changes.Add(new FogHostDifference("mot de passe de jonction", null, "envoyé"));
                }
                else if (!wasJoining)
                {
                    notes.Add("Le preset n'a pas de mot de passe de jonction à donner à cet hôte.");
                }
            }
        }

        string? description = null;
        if (isNamed && FogRegistrationPlugin.IsMarked(host))
        {
            description = FogRegistrationPlugin.WithoutMark(host.Description!);
            changes.Add(new FogHostDifference("description", host.Description, description));
        }

        var updatesHost = changes.Count > 0;
        if (docks is { HasChanges: true })
        {
            changes.Add(new FogHostDifference("adresses ignorées", null, string.Join(", ", docks.Docks.Concat(docks.OldPrimaries).DistinctBy(d => d.Id).Select(d => d.Mac))));
        }

        return new FogHostSyncRow(host.Id!.Value, host.Name ?? string.Empty, changes.Count == 0 ? FogHostSyncState.Unchanged : FogHostSyncState.ToUpdate, changes, notes)
        {
            Order = rename?.Order ?? 0,
            Docks = docks,
            Update = !updatesHost
                ? null
                : new FogHostUpdate
                {
                    Name = name,
                    Description = description,
                    ImageId = newImage,
                    UseAd = useAd,
                    AdDomain = adDomain,
                    AdOu = unit,
                    AdUser = user,
                    AdPassword = password,
                    Enforce = enforce,
                },
        };

        string? Different(string label, string? before, string after)
        {
            if (string.Equals(before ?? string.Empty, after, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            changes.Add(new FogHostDifference(label, before, after));
            return after;
        }
    }

    /// <summary>Première propriété envoyée que FOG n'a pas gardée ; null si tout y est.</summary>
    private static string? Missing(FogHostUpdate sent, FogHost? saved) =>
        saved is null ? "l'hôte"
        : IsLost(sent.Name, saved.Name) ? "nom"
        : sent.ImageId is { } image && saved.ImageId != image ? "image"
        : sent.UseAd == true && saved.UseAd != "1" ? "jonction"
        : IsLost(sent.AdDomain, saved.AdDomain) ? "domaine"
        : IsLost(sent.AdOu, saved.AdOu) ? "unité d'organisation"
        : IsLost(sent.AdUser, saved.AdUser) ? "compte de jonction"
        : sent.Enforce == true && saved.Enforce != true ? "imposé même avec une session ouverte"
        : null;

    private static bool IsLost(string? sent, string? saved) => sent is not null && !string.Equals(sent, saved ?? string.Empty, StringComparison.Ordinal);

    /// <summary>Domaine du preset ; ce qu'il laisse vide vient des réglages de FOG, comme à l'inscription.</summary>
    private async Task<DomainSettings> DomainAsync(CancellationToken cancellationToken)
    {
        var unit = preset.Domain.OrganizationalUnit?.Trim() ?? string.Empty;
        var user = FogPublisher.JoinUser(preset.Domain) ?? string.Empty;
        if (unit.Length == 0 || user.Length == 0)
        {
            var settings = await client.ListSettingsAsync(cancellationToken).ConfigureAwait(false);
            user = user.Length > 0 ? user : settings.GetValueOrDefault("FOG_AD_DEFAULT_USER")?.Value?.Trim() ?? string.Empty;
            unit = unit.Length > 0 ? unit : DefaultUnit(settings.GetValueOrDefault("FOG_AD_DEFAULT_OU")?.Value);
        }

        return new DomainSettings(preset.Domain.Domain!.Trim(), unit, user, FogRegistrationPlugin.IsRequested(preset) && Fog.Registration.Plugin.Enforce);
    }

    /// <summary>Unité par défaut de FOG : liste séparée par « | », celle qui porte « ; » l'emporte sur la première.</summary>
    internal static string DefaultUnit(string? setting)
    {
        var units = (setting ?? string.Empty).Split('|');
        return (units.FirstOrDefault(u => u.Contains(';', StringComparison.Ordinal)) ?? units[0]).Replace(";", string.Empty, StringComparison.Ordinal).Trim();
    }

    /// <summary>Nom que la règle donne à chaque hôte, d'après son adresse et son numéro de série dans l'inventaire de FOG.</summary>
    internal static async Task<Dictionary<int, ExpectedComputerName>> ExpectedAsync(FogApiClient client, ComputerNameRule rule, IReadOnlyList<FogHost> hosts, CancellationToken cancellationToken)
    {
        var serials = rule.Pattern.Contains("{SERIAL", StringComparison.OrdinalIgnoreCase) || !rule.IsStrict
            ? (await client.ListAllAsync<FogInventorySerial>(FogClasses.Inventory, new FogQuery { Length = 500 }, cancellationToken).ConfigureAwait(false)).Where(i => i.HostId is not null).ToLookup(i => i.HostId!.Value, i => i.Serial)
            : null;
        return hosts.ToDictionary(h => h.Id!.Value, h => ComputerNameExpectation.Compute(rule, Reference(h, rule), serials?[h.Id!.Value].FirstOrDefault()));
    }

    /// <summary>
    /// L'hôte attend son nom : celui que l'extension n'a pas pu donner ou, s'il n'est pas encore joint, une adresse à la place d'un nom.
    /// Sans nom de repli, tout nom qui n'est pas celui du modèle.
    /// </summary>
    internal static bool IsProvisional(FogHost host, ComputerNameRule? rule, ExpectedComputerName? expected)
    {
        if (rule is null || host.UseAd == "1")
        {
            return FogRegistrationPlugin.IsToRename(host);
        }

        return FogRegistrationPlugin.IsToRename(host)
            || (!string.Equals(host.Name, expected?.Name, StringComparison.OrdinalIgnoreCase)
                && ((rule.IsStrict && expected?.Name is not null) || FogRegistrationPlugin.IsAddress(host.Name)));
    }

    /// <summary>Nouveaux noms, et ceux qui sont refusés : deux hôtes ne portent jamais le même.</summary>
    private async Task<Dictionary<int, Rename>> RenamesAsync(List<FogHost> hosts, Dictionary<int, ExpectedComputerName> names, CancellationToken cancellationToken)
    {
        if (names.Count == 0)
        {
            throw new InvalidOperationException("Le preset n'a pas de modèle de nom à appliquer.");
        }

        var owners = (await client.ListAllAsync<FogHost>(FogClasses.Host, new FogQuery { Length = 500 }, cancellationToken).ConfigureAwait(false))
            .Where(h => h is { Id: not null, Name.Length: > 0 }).DistinctBy(h => h.Id).ToLookup(h => h.Name!, h => h.Id!.Value, StringComparer.OrdinalIgnoreCase);
        var current = hosts.ToDictionary(h => h.Id!.Value, h => h.Name ?? string.Empty);
        var result = new Dictionary<int, Rename>();
        var wanted = new Dictionary<int, string>();
        foreach (var host in hosts)
        {
            var expected = names[host.Id!.Value];
            if (expected.Name is null)
            {
                result[host.Id!.Value] = new Rename(null, $"Nom gardé : {expected.Reason}.", 0);
            }
            else if (!expected.Name.Equals(host.Name, StringComparison.OrdinalIgnoreCase))
            {
                wanted[host.Id!.Value] = expected.Name;
            }
        }

        foreach (var same in wanted.GroupBy(w => w.Value, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
        {
            foreach (var (id, name) in same)
            {
                wanted.Remove(id);
                result[id] = new Rename(null, $"Nom gardé : {name} conviendrait aussi à {Other(same.First(s => s.Key != id).Key)}.", 0);
            }
        }

        // Un nom que son hôte va quitter devient libre pour le suivant.
        var left = new HashSet<int>();
        for (var order = 1; wanted.Count > 0; order++)
        {
            var free = wanted.Where(w => owners[w.Value].All(o => o == w.Key || left.Contains(o))).ToList();
            if (free.Count == 0)
            {
                break;
            }

            foreach (var (id, name) in free)
            {
                wanted.Remove(id);
                left.Add(id);
                result[id] = new Rename(name, null, order);
            }
        }

        foreach (var (id, name) in wanted)
        {
            result[id] = new Rename(null, $"Nom gardé : {name} appartient déjà à {Other(owners[name].First(o => o != id))}.", 0);
        }

        return result;

        string Other(int id) => current.TryGetValue(id, out var name) ? $"{name} (n° {id})" : string.Create(CultureInfo.InvariantCulture, $"l'hôte n° {id}");
    }

    /// <summary>Adresse principale de l'hôte, sinon sa première autre adresse qui n'est ni ignorée ni fabriquée par FOG.</summary>
    internal static string? Reference(FogHost host, ComputerNameRule rule)
    {
        // Derrière un dock partagé, FOG inscrit l'hôte sous une adresse 02:… que sa machine ne possède pas.
        var primary = NetworkAddress.Complete(host.PrimaryMac);
        return new[] { host.PrimaryMac }.Concat(host.Macs ?? []).Select(NetworkAddress.Complete).OfType<string>()
            .FirstOrDefault(a => !NetworkAddress.IsIgnored(a, rule.IgnoredAddresses) && !(a == primary && a.StartsWith("02", StringComparison.Ordinal)));
    }

    private sealed record DomainSettings(string Name, string Unit, string User, bool Enforce);

    private sealed record Rename(string? Name, string? Problem, int Order);
}
