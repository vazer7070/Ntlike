namespace Ntlike.Core.Deployment.Fog;

/// <summary>Service d'arrière-plan de FOG.</summary>
/// <param name="Setting">Réglage qui l'active.</param>
/// <param name="Label">Nom français.</param>
/// <param name="Enabled">Service activé dans les réglages de FOG (son processus n'est pas contrôlé).</param>
public sealed record FogServiceState(string Setting, string Label, bool Enabled);

/// <summary>Nœud de stockage.</summary>
/// <param name="Node">Fiche du nœud.</param>
/// <param name="Online">Le nœud répond ; null = inconnu.</param>
/// <param name="Space">Place disponible ; null sans compte de l'interface web.</param>
public sealed record FogNodeState(FogStorageNode Node, bool? Online, FogDiskSpace? Space);

/// <summary>État du serveur FOG.</summary>
public sealed record FogServerState(
    string? Version,
    IReadOnlyList<FogServiceState> Services,
    IReadOnlyList<FogNodeState> Nodes,
    FogPublishedAuthority? Authority)
{
    private const string EnabledSuffix = "GLOBALENABLED";

    private static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MULTICAST"] = "Multicast",
        ["SCHEDULER"] = "Tâches planifiées",
        ["SYNCREPLICATOR"] = "Réplication",
        ["IMAGESIZE"] = "Taille des images",
        ["IMAGEVERIFY"] = "Vérification des images",
        ["SNAPINHASH"] = "Empreintes des snapins",
        ["PINGHOST"] = "Présence des hôtes",
        ["FILEDELETEQUEUE"] = "Suppression des fichiers",
        ["RETENTION"] = "Durée de conservation",
        ["PLUGINRUNNER"] = "Extensions",
        ["WEBHOOKSENDER"] = "Webhooks",
        ["AGENTRELEASESYNC"] = "Versions du client",
    };

    /// <summary>Lit l'état du serveur.</summary>
    /// <param name="client">Client de l'API.</param>
    /// <param name="session">Session de l'interface web, pour la place disponible ; null = sans.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static async Task<FogServerState> ReadAsync(FogApiClient client, FogWebSession? session = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var info = await client.GetSystemInfoAsync(cancellationToken).ConfigureAwait(false);
        var settings = await client.ListSettingsAsync(cancellationToken).ConfigureAwait(false);
        var services = settings.Values
            .Where(s => s.Name!.EndsWith(EnabledSuffix, StringComparison.OrdinalIgnoreCase))
            .Select(s =>
            {
                var key = s.Name![..^EnabledSuffix.Length];
                return new FogServiceState(s.Name, Labels.GetValueOrDefault(key, key), s.Value?.Trim() == "1");
            })
            .OrderBy(s => s.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var nodes = new List<FogNodeState>();
        foreach (var row in await client.ListAllAsync<FogStorageNode>(FogClasses.StorageNode, null, cancellationToken).ConfigureAwait(false))
        {
            var node = row.Id is { } id ? await client.GetAsync<FogStorageNode>(FogClasses.StorageNode, id, cancellationToken).ConfigureAwait(false) ?? row : row;
            var space = session is null ? null : await session.ReadDiskSpaceAsync(node, cancellationToken).ConfigureAwait(false);
            nodes.Add(new FogNodeState(node, node.Online, space));
        }

        FogPublishedAuthority? authority = null;
        try
        {
            authority = await client.GetPublishedAuthorityAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FogApiException or FogCertificateException)
        {
            // Serveur sans autorité propre (certificat public) : rien à montrer.
        }

        return new FogServerState(info.Version, services, nodes, authority);
    }
}
