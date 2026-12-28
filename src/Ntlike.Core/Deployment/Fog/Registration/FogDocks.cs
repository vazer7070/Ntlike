using System.Globalization;
using System.Text.Json.Nodes;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Deployment.Fog.Registration;

/// <summary>Conduite de FOG quand plusieurs ordinateurs démarrent par la même carte réseau (dock, adaptateur USB).</summary>
public static class FogDocks
{
    /// <summary>Réglage de FOG : usage de l'identité SMBIOS.</summary>
    public const string IdentitySetting = "FOG_HOST_IDENTIFY_SMBIOS";

    /// <summary>Valeur du réglage pour un choix du preset.</summary>
    public static string Value(FogSmbiosIdentity identity) => identity switch
    {
        FogSmbiosIdentity.Off => "off",
        FogSmbiosIdentity.Enforce => "enforce",
        FogSmbiosIdentity.Register => "register",
        _ => "log",
    };

    /// <summary>Choix correspondant à la valeur du serveur ; null pour une valeur inconnue. Vide = <see cref="FogSmbiosIdentity.Off"/>.</summary>
    public static FogSmbiosIdentity? Parse(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "REGISTER" => FogSmbiosIdentity.Register,
        "ENFORCE" => FogSmbiosIdentity.Enforce,
        "LOG" => FogSmbiosIdentity.Log,
        "OFF" or "" or null => FogSmbiosIdentity.Off,
        _ => null,
    };

    /// <summary>Ce qui arrive à un ordinateur neuf branché sur un dock que FOG connaît déjà.</summary>
    public static string Describe(FogSmbiosIdentity identity) => identity switch
    {
        FogSmbiosIdentity.Register => "un ordinateur neuf sur un dock connu s'inscrit à part.",
        FogSmbiosIdentity.Enforce => "un ordinateur connu est reconnu sur tout dock ; un neuf est pris pour l'hôte du dock.",
        _ => "un ordinateur neuf sur un dock connu est pris pour l'hôte de ce dock.",
    };

    /// <summary>Adresses d'un dock ou d'un adaptateur que l'hôte porte encore, et l'adresse qui doit devenir la principale.</summary>
    /// <param name="addresses">Adresses de l'hôte (<c>/macaddressassociation</c>).</param>
    /// <param name="ignored">Adresses et préfixes écartés (<see cref="NetworkAddress.Prefixes"/>).</param>
    internal static DockPlan Plan(IEnumerable<FogMacAddressAssociation> addresses, IReadOnlyList<string> ignored)
    {
        var docks = new List<FogMacAddressAssociation>();
        var others = new List<FogMacAddressAssociation>();
        foreach (var address in addresses.Where(a => a.Id is not null && NetworkAddress.Complete(a.Mac) is not null))
        {
            (NetworkAddress.IsIgnored(address.Mac, ignored) ? docks : others).Add(address);
        }

        // Sans autre adresse, FOG ne reconnaîtrait plus du tout l'ordinateur.
        var own = others.FirstOrDefault(a => a.Primary == true && a.Pending != true) ?? others.FirstOrDefault(a => a.Pending != true);
        return own is null
            ? new DockPlan([], null, [.. docks.Where(IsUsed)])
            : new DockPlan([.. docks.Where(IsUsed)], docks.Any(d => d.Primary == true) ? own : null, []) { OldPrimaries = [.. docks.Where(d => d.Primary == true)] };

        static bool IsUsed(FogMacAddressAssociation address) => address.ImageIgnore != true || address.ClientIgnore != true;
    }

    /// <summary>
    /// Écarte des adresses de l'imagerie et de l'agent, sans les retirer de l'hôte. L'adresse propre de l'ordinateur devient la
    /// principale au besoin.
    /// </summary>
    /// <param name="client">Serveur.</param>
    /// <param name="hostId">Hôte.</param>
    /// <param name="ignored">Adresses complètes ou préfixes de constructeur.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <returns>Adresses écartées ; vide si elles l'étaient déjà ou si l'hôte n'en a aucune.</returns>
    /// <exception cref="InvalidOperationException">L'hôte n'a pas d'autre adresse, ou FOG n'a pas gardé le changement.</exception>
    public static async Task<IReadOnlyList<string>> IgnoreAsync(FogApiClient client, int hostId, IReadOnlyList<string> ignored, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var prefixes = NetworkAddress.Prefixes(ignored);
        var plan = Plan(await ReadAsync(client, hostId, cancellationToken).ConfigureAwait(false), prefixes);
        if (plan.OnlyAddresses.Count > 0)
        {
            throw new InvalidOperationException($"{plan.OnlyAddresses[0].Mac} est la seule adresse de l'hôte : FOG ne le reconnaîtrait plus.");
        }

        await ApplyAsync(client, hostId, plan, cancellationToken).ConfigureAwait(false);
        if (plan.Docks.Count > 0 && Plan(await ReadAsync(client, hostId, cancellationToken).ConfigureAwait(false), prefixes) is { Docks.Count: > 0 } left)
        {
            throw new InvalidOperationException($"FOG n'a pas gardé l'adresse {left.Docks[0].Mac} comme ignorée.");
        }

        return [.. plan.Docks.Select(d => d.Mac!)];
    }

    /// <summary>Adresses de l'hôte que FOG ignore pour l'imagerie et pour l'agent.</summary>
    public static async Task<IReadOnlyList<string>> ReadIgnoredAsync(FogApiClient client, int hostId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        return [.. (await ReadAsync(client, hostId, cancellationToken).ConfigureAwait(false)).Where(a => a is { Mac.Length: > 0, ImageIgnore: true, ClientIgnore: true }).Select(a => a.Mac!)];
    }

    /// <summary>Remet en service des adresses écartées par <see cref="IgnoreAsync"/>.</summary>
    public static async Task UseAsync(FogApiClient client, int hostId, IReadOnlyList<string> addresses, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var prefixes = NetworkAddress.Prefixes(addresses);
        foreach (var address in (await ReadAsync(client, hostId, cancellationToken).ConfigureAwait(false)).Where(a => a.Id is not null && NetworkAddress.IsIgnored(a.Mac, prefixes)))
        {
            await client.SendAsync(
                HttpMethod.Put,
                FogClasses.MacAssociation,
                address.Id!.Value,
                new JsonObject { ["imageIgnore"] = 0, ["clientIgnore"] = 0, ["hostID"] = hostId },
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<IReadOnlyList<FogMacAddressAssociation>> ReadAsync(FogApiClient client, int hostId, CancellationToken cancellationToken) =>
        [.. (await client.ListAllAsync<FogMacAddressAssociation>(
            FogClasses.MacAssociation,
            new FogQuery { Length = 500 }.Where("hostID", hostId.ToString(CultureInfo.InvariantCulture)),
            cancellationToken).ConfigureAwait(false)).Where(a => a.HostId is null || a.HostId == hostId)];

    internal static async Task ApplyAsync(FogApiClient client, int hostId, DockPlan plan, CancellationToken cancellationToken)
    {
        if (plan.NewPrimary is { } primary)
        {
            // Tant que deux adresses sont principales, FOG montre l'hôte deux fois : l'ancienne d'abord.
            foreach (var old in plan.OldPrimaries)
            {
                await SetAsync(old, new JsonObject { ["primary"] = 0 }).ConfigureAwait(false);
            }

            await SetAsync(primary, new JsonObject { ["primary"] = 1 }).ConfigureAwait(false);
        }

        foreach (var dock in plan.Docks)
        {
            await SetAsync(dock, new JsonObject { ["imageIgnore"] = 1, ["clientIgnore"] = 1 }).ConfigureAwait(false);
        }

        Task SetAsync(FogMacAddressAssociation address, JsonObject values)
        {
            values["hostID"] = hostId;
            return client.SendAsync(HttpMethod.Put, FogClasses.MacAssociation, address.Id!.Value, values, cancellationToken: cancellationToken);
        }
    }
}

/// <summary>Adresses d'un hôte à écarter.</summary>
/// <param name="Docks">Adresses à ignorer pour l'imagerie et l'agent.</param>
/// <param name="NewPrimary">Adresse qui devient la principale à la place d'un dock ; null si elle l'est déjà.</param>
/// <param name="OnlyAddresses">Adresses écartées laissées en service : l'hôte n'en a pas d'autre.</param>
internal sealed record DockPlan(IReadOnlyList<FogMacAddressAssociation> Docks, FogMacAddressAssociation? NewPrimary, IReadOnlyList<FogMacAddressAssociation> OnlyAddresses)
{
    /// <summary>Docks encore principaux.</summary>
    public IReadOnlyList<FogMacAddressAssociation> OldPrimaries { get; init; } = [];

    public bool HasChanges => Docks.Count > 0 || NewPrimary is not null;
}
