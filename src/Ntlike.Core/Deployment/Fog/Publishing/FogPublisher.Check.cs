using System.Globalization;

namespace Ntlike.Core.Deployment.Fog.Publishing;

/// <content>Contrôle fait avant la construction.</content>
public sealed partial class FogPublisher
{
    /// <summary>Taille supposée d'un WinPE qui n'est pas encore construit.</summary>
    private const long WinPEBytes = 400L << 20;

    /// <summary>
    /// Compare le preset et le serveur comme un aperçu, sans les fichiers que la construction produira, puis contrôle les droits
    /// d'écriture nécessaires, le groupe de stockage et la place. Rien n'est écrit.
    /// </summary>
    /// <param name="fail">Reçoit chaque problème qui ferait échouer la publication.</param>
    /// <param name="warn">Reçoit chaque réserve.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="FogConnectionException">Serveur injoignable.</exception>
    /// <exception cref="FogApiException">Identifiants refusés.</exception>
    public async Task CheckAsync(Action<string> fail, Action<string> warn, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fail);
        ArgumentNullException.ThrowIfNull(warn);
        await _client.TestConnectionAsync(cancellationToken).ConfigureAwait(false);
        var run = new Run(this, apply: false, null, cancellationToken) { BeforeBuild = true };
        var report = await run.ExecuteAsync().ConfigureAwait(false);
        foreach (var item in report.Items)
        {
            if (item.Outcome == FogPublishOutcome.Failed)
            {
                fail($"{item.Title} : {item.Error}");
            }
            else if (item.Outcome == FogPublishOutcome.Skipped)
            {
                item.Warnings.ToList().ForEach(w => warn($"{item.Title} : {w}"));
            }
        }

        await CheckRightsAsync(_client, run.Rights, fail, cancellationToken).ConfigureAwait(false);
        if (_preset.Deployment.Fog.StorageGroupId is { } group
            && await _client.GetAsync<FogStorageGroup>(FogClasses.StorageGroup, group, cancellationToken).ConfigureAwait(false) is null)
        {
            fail($"Le groupe de stockage n° {group.ToString(CultureInfo.InvariantCulture)} n'existe pas dans FOG.");
        }

        await CheckSpaceAsync(report, warn, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Signale chaque droit que le compte de l'API n'a pas.</summary>
    internal static async Task CheckRightsAsync(FogApiClient client, IEnumerable<(string Class, FogRight Right)> rights, Action<string> fail, CancellationToken cancellationToken)
    {
        foreach (var (fogClass, right) in rights)
        {
            if (!await client.HasRightAsync(fogClass, right, cancellationToken).ConfigureAwait(false))
            {
                fail($"Le compte de l'API FOG n'a pas le droit de {Verb(right)} {Label(fogClass)}.");
            }
        }

        static string Verb(FogRight right) => right switch
        {
            FogRight.Create => "créer",
            FogRight.Edit => "modifier",
            _ => "démarrer une tâche sur",
        };

        static string Label(string fogClass) => fogClass switch
        {
            FogClasses.Image => "des images",
            FogClasses.Snapin => "des snapins",
            FogClasses.Group => "des groupes",
            FogClasses.Host => "des hôtes",
            FogClasses.Setting => "les réglages",
            FogClasses.PxeMenu => "des entrées de menu",
            FogClasses.RegistrationProfile => "des profils d'inscription",
            _ => fogClass,
        };
    }

    /// <summary>Place des nœuds principaux, si l'interface web est déjà ouverte : l'API ne la donne pas.</summary>
    private async Task CheckSpaceAsync(FogPublishReport report, Action<string> warn, CancellationToken cancellationToken)
    {
        var bytes = report.Items.Any(i => i is { Kind: FogPublishKind.WinPE, Outcome: FogPublishOutcome.Created }) ? WinPEBytes : 0;
        var created = report.Items.Where(i => i is { Kind: FogPublishKind.Snapin, Outcome: FogPublishOutcome.Created }).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bytes += FogSnapinPackage.List(_preset, _inputs.Expand).Where(p => created.Contains(p.Name)).Sum(Size);
        if (_session is null || bytes == 0)
        {
            return;
        }

        var group = _preset.Deployment.Fog.StorageGroupId;
        foreach (var node in await _client.ListAllAsync<FogStorageNode>(FogClasses.StorageNode, null, cancellationToken).ConfigureAwait(false))
        {
            if (node.IsMaster == false || node.IsEnabled == false || (group is not null && node.StorageGroupId is not null && node.StorageGroupId != group))
            {
                continue;
            }

            if (await _session.ReadDiskSpaceAsync(node, cancellationToken).ConfigureAwait(false) is { } space && space.Free < bytes)
            {
                warn($"Espace libre sur le nœud FOG « {node.Name} » : {Megabytes(space.Free)}, environ {Megabytes(bytes)} nécessaires.");
            }
        }
    }

    /// <summary>Taille des fichiers d'installation d'un snapin ; 0 s'ils ne sont pas sur cet ordinateur.</summary>
    private static long Size(FogSnapinPackage package)
    {
        try
        {
            return package.Source is not { } source || !File.Exists(source) ? 0
                : package.Software.CopyWholeFolder && Path.GetDirectoryName(Path.GetFullPath(source)) is { } folder
                    ? new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.None }).Sum(f => f.Length)
                    : new FileInfo(source).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    internal static string Megabytes(long bytes) =>
        (bytes / 1048576.0).ToString("#,##0", CultureInfo.GetCultureInfo("fr-FR")) + " Mo";
}
