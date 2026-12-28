using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Fog.ModelDrivers;

namespace Ntlike.Core.Deployment.Fog.Capture;

/// <summary>Où les postes liront une image : le nœud maître de son groupe de stockage.</summary>
/// <param name="GroupId">Groupe de stockage ; null si FOG n'en montre aucun.</param>
/// <param name="Node">Nœud maître, ou le premier nœud actif ; null si le groupe n'en a pas.</param>
internal sealed record FogImageDestination(int? GroupId, FogStorageNode? Node)
{
    public string Root => Node?.Path ?? FogImagePublisher.DefaultRoot;

    /// <summary>Nom et adresse du nœud, pour un message.</summary>
    public string Label => $"« {Node?.Name} » ({Node?.Ip})";

    /// <summary>Groupe sans nœud ; null s'il en a un.</summary>
    public string? Problem => Node is null && GroupId is { } group ? $"Aucun nœud de stockage actif dans le groupe n° {group} : les postes ne trouveront pas l'image." : null;

    /// <summary>Cherche le groupe demandé, sinon celui où FOG lit l'image connue, sinon celui des nouvelles images.</summary>
    /// <param name="client">API du serveur.</param>
    /// <param name="asked">Groupe du preset.</param>
    /// <param name="imageId">Image connue.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static async Task<FogImageDestination> FindAsync(FogApiClient client, int? asked, int? imageId, CancellationToken cancellationToken)
    {
        var group = asked;
        if (group is null && imageId is { } id)
        {
            group = (await AssociationsAsync(client, id, cancellationToken).ConfigureAwait(false)).OrderByDescending(a => a.Primary == true).ThenBy(a => a.StorageGroupId).FirstOrDefault()?.StorageGroupId;
        }

        var all = await client.ListAllAsync<FogStorageNode>(FogClasses.StorageNode, null, cancellationToken).ConfigureAwait(false);
        group ??= await FirstGroupAsync(client, cancellationToken).ConfigureAwait(false) ?? all.Select(n => n.StorageGroupId).Where(i => i is > 0).Min();
        var nodes = all.Where(n => n.IsEnabled != false && !string.IsNullOrWhiteSpace(n.Path)
            && (group is null || n.StorageGroupId == group || (asked is null && n.StorageGroupId is null && all.Count == 1)));
        return new FogImageDestination(group, nodes.OrderByDescending(n => n.IsMaster == true).ThenBy(n => n.Id).FirstOrDefault());
    }

    /// <summary>L'accès ouvert est-il celui de ce nœud ? Null si rien ne permet de le dire.</summary>
    /// <remarks>FOG et cet ordinateur peuvent nommer la même machine autrement : elle dit elle-même ses adresses.</remarks>
    public async Task<bool?> IsReachedByAsync(IFogServerShell shell, string host, CancellationToken cancellationToken)
    {
        if (Node?.Ip?.Trim() is not { Length: > 0 } address)
        {
            return null;
        }

        if (string.Equals(address, host, StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(address, out var ip) && IPAddress.IsLoopback(ip)))
        {
            return true;
        }

        var answer = await shell.RunAsync(
            $"n={FogDriverKit.ShellQuote(address)}; "
            + """
            if [ "$n" = "$(hostname 2>/dev/null)" ]; then echo here; exit 0; fi
            own=" $( { hostname -I || ip -o addr show | awk '{ sub("/.*", "", $4); print $4 }'; } 2>/dev/null | tr '\n' ' ') "; [ -n "$(echo $own)" ] || exit 0
            case $own in *" $n "*) echo here; exit 0 ;; esac
            for a in $(getent ahosts "$n" 2>/dev/null | awk '{ print $1 }'); do
                case $a in 127.*|::1) echo here; exit 0 ;; esac
                case $own in *" $a "*) echo here; exit 0 ;; esac
            done
            echo elsewhere
            """,
            null,
            cancellationToken).ConfigureAwait(false);
        if (answer.ExitCode == 0 && answer.Output.Trim() == "here")
        {
            return true;
        }

        // Une sonde sans résultat ne prouve pas que le serveur SSH héberge l’image.
        if (await HasAddressAsync(host, address, cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        return answer.ExitCode == 0 && answer.Output.Trim() == "elsewhere" ? false : null;
    }

    /// <summary>Donne l'image au groupe demandé, d'où les postes la liront : FOG recopierait sinon dans ce groupe l'image du groupe principal.</summary>
    public static async Task AttachAsync(FogApiClient client, int imageId, int groupId, CancellationToken cancellationToken)
    {
        var rows = await AssociationsAsync(client, imageId, cancellationToken).ConfigureAwait(false);
        if (rows.All(r => r.StorageGroupId != groupId))
        {
            await client.JoinAsync(FogClasses.Image, [imageId], new JsonObject { ["storagegroups"] = new JsonArray(groupId) }, cancellationToken).ConfigureAwait(false);
            rows = await AssociationsAsync(client, imageId, cancellationToken).ConfigureAwait(false);
        }

        // FOG peut accepter une requête sans avoir appliqué l’association. Relire avant de retirer l’ancien groupe.
        var targets = rows.Where(r => r.StorageGroupId == groupId).ToList();
        if (targets.Count != 1 || targets[0].Id is not > 0)
        {
            throw new InvalidOperationException($"FOG ne confirme pas une seule association de l’image au groupe n° {groupId}.");
        }

        if (targets[0].Primary != true)
        {
            await SetPrimaryAsync(targets[0], true).ConfigureAwait(false);
            rows = await AssociationsAsync(client, imageId, cancellationToken).ConfigureAwait(false);
            if (rows.Count(r => r.StorageGroupId == groupId) != 1
                || !rows.Any(r => r.Id == targets[0].Id && r.StorageGroupId == groupId && r.Primary == true))
            {
                throw new InvalidOperationException($"FOG n’a pas confirmé le groupe n° {groupId} comme groupe principal.");
            }
        }

        var old = rows.Where(r => r.StorageGroupId != groupId && r.Primary == true).ToList();
        foreach (var row in old)
        {
            await SetPrimaryAsync(row, false).ConfigureAwait(false);
        }

        if (old.Count > 0)
        {
            rows = await AssociationsAsync(client, imageId, cancellationToken).ConfigureAwait(false);
            if (rows.Count(r => r.Primary == true) != 1 || !rows.Any(r => r.StorageGroupId == groupId && r.Primary == true))
            {
                throw new InvalidOperationException($"FOG ne confirme pas le groupe n° {groupId} comme seul groupe principal.");
            }
        }

        async Task SetPrimaryAsync(FogStorageAssociation row, bool primary)
        {
            if (row.Id is not > 0)
            {
                throw new InvalidOperationException("Association FOG sans identifiant. Vérifiez les groupes de stockage.");
            }

            await client.SendAsync(
                HttpMethod.Put, FogClasses.ImageAssociation, row.Id, new JsonObject { ["primary"] = primary ? 1 : 0 }, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Groupe que FOG donne à une nouvelle image ; null si le compte ne lit pas les groupes : ceux des nœuds suffisent alors.</summary>
    private static async Task<int?> FirstGroupAsync(FogApiClient client, CancellationToken cancellationToken)
    {
        try
        {
            return (await client.ListAllAsync<FogStorageGroup>(FogClasses.StorageGroup, null, cancellationToken).ConfigureAwait(false)).Select(g => g.Id).Where(i => i is > 0).Min();
        }
        catch (FogApiException ex) when (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private static async Task<IReadOnlyList<FogStorageAssociation>> AssociationsAsync(FogApiClient client, int imageId, CancellationToken cancellationToken) =>
        (await client.ListAllAsync<FogStorageAssociation>(
            FogClasses.ImageAssociation, new FogQuery().Where("imageID", imageId.ToString(System.Globalization.CultureInfo.InvariantCulture)), cancellationToken).ConfigureAwait(false))
        .Where(a => a.ImageId == imageId && a.StorageGroupId is > 0).ToList();

    /// <summary>Vrai si le nom employé en SSH désigne, ici, l'adresse du nœud (serveur derrière une traduction d'adresses).</summary>
    private static async Task<bool> HasAddressAsync(string host, string address, CancellationToken cancellationToken)
    {
        if (!IPAddress.TryParse(address, out var node) || IPAddress.TryParse(host, out _))
        {
            return false;
        }

        using var delay = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        delay.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            return (await Dns.GetHostAddressesAsync(host, delay.Token).ConfigureAwait(false)).Contains(node);
        }
        catch (Exception ex) when (ex is SocketException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return false;
        }
    }
}
