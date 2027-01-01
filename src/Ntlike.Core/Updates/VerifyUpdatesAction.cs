using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;

namespace Ntlike.Core.Updates;

/// <summary>Relit les mises à jour d'une image après l'intégration, et dit celles qui manquent.</summary>
/// <param name="Image">Nom de l'image.</param>
/// <param name="MountDirectory">Dossier où elle est montée.</param>
/// <param name="Expected">Mises à jour intégrées par le plan.</param>
public sealed record VerifyUpdatesAction(string Image, string MountDirectory, IReadOnlyList<UpdateFileInfo> Expected) : HostedAction
{
    /// <summary>Nom de la ligne du rapport qui donne tout ce que l'image contient.</summary>
    public const string ContentName = "Contenu de l'image";

    /// <summary>Révision de l'image avant l'intégration (<c>26100.<b>6584</b></c>) ; null si elle n'est pas connue.</summary>
    public int? RevisionBefore { get; init; }

    public override string Summary => $"Mises à jour présentes dans {Image}";

    public override IReadOnlyList<string> Details => [string.Join(", ", Expected.Select(UpdatePackageGuard.Name).Distinct(StringComparer.Ordinal))];

    public override string? Command => null;

    public override bool IsProgramOnly => true;

    public override bool HasChecks => false;

    /// <summary>L'image n'est que lue.</summary>
    public override bool CanRepeat => true;

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var updates = await ReadAsync(context.GetService<IImageInventory>() ?? new OfflineImageInventory(context.Files), context.GetService<PackageCache>(), cancellationToken).ConfigureAwait(false);
        if (updates.Error is { } error)
        {
            context.Warn("Mises à jour non relues : " + error);
            return;
        }

        var installed = updates.Updates.Where(u => u.State != 0).ToList();
        context.Contribute(new ReportEntry(ReportSections.Updates, ReportStatus.Info, ContentName)
        {
            Detail = installed.Count == 0 ? "aucune mise à jour" : string.Join('\n', installed.Select(u => $"{u.Display} {u.Version}, {u.StateText}")),
        });
        foreach (var missing in updates.Missing)
        {
            context.Warn($"{missing} : absent de l'image après l'intégration.");
            context.Contribute(new ReportEntry(ReportSections.Updates, ReportStatus.NotFound, missing) { Detail = "Absent de l'image après l'intégration" });
        }
    }

    /// <summary>Mises à jour de l'image, et celles du plan qui n'y sont pas.</summary>
    /// <param name="inventory">Lecture de l'image.</param>
    /// <param name="cache">Paquets extraits, dont l'identité est connue.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<ImageUpdates> ReadAsync(IImageInventory inventory, PackageCache? cache = null, CancellationToken cancellationToken = default)
    {
        var updates = await ImageUpdates.ReadAsync(Image, MountDirectory, inventory, cancellationToken).ConfigureAwait(false);
        if (updates.Error is not null)
        {
            return updates;
        }

        var missing = new List<string>();
        foreach (var file in Expected)
        {
            if (IsMissing(updates, file, await IdentitiesAsync(cache, file, cancellationToken).ConfigureAwait(false)))
            {
                missing.Add(UpdatePackageGuard.Name(file));
            }
        }

        return updates with { Missing = [.. missing.Distinct(StringComparer.Ordinal)] };
    }

    private static async Task<IReadOnlyList<CbsIdentity>> IdentitiesAsync(PackageCache? cache, UpdateFileInfo file, CancellationToken cancellationToken)
    {
        if (cache is null || file.Kind is not (UpdateKind.Cumulative or UpdateKind.ServicingStack))
        {
            return [];
        }

        try
        {
            return [.. (await cache.IdentitiesAsync(file.Path, cancellationToken).ConfigureAwait(false)).Where(i => i.Kind == file.Kind)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Vrai si l'absence est prouvée. Le numéro d'un fichier n'est pas toujours celui du paquet installé (.NET, points de contrôle remplacés) :
    /// il n'est retenu que pour les paquets qui le portent.
    /// </summary>
    private bool IsMissing(ImageUpdates image, UpdateFileInfo file, IReadOnlyList<CbsIdentity> identities)
    {
        if (identities.Count > 0)
        {
            return image.Find(file.Kind, null, identities) is null;
        }

        var installed = image.Updates.Where(u => u.IsInstalled).ToList();
        var same = installed.Where(u => u.Kind == file.Kind).ToList();
        return file.Kind switch
        {
            UpdateKind.ServicingStack or UpdateKind.DotNet or UpdateKind.SafeOS => same.Count == 0,
            // Un fichier dont le nom ne dit rien est tenu pour une mise à jour cumulative : un paquet d'une autre sorte se reconnaît à son numéro.
            UpdateKind.Cumulative when file.KbNumber is { } kb && installed.Exists(u => u.Kb == kb) => false,
            UpdateKind.Cumulative => same.Count == 0
                || (file.KbNumber is { } kb && same.TrueForAll(u => u.Kb is not null)
                    && (UpdateStore.RevisionOf(file.Path) is { } revision ? image.Revision < revision : HasNotRisen(image, same, kb))),
            UpdateKind.Enablement => file.KbNumber is { } number && !installed.Exists(u => u.Kb == number),
            _ => false,
        };
    }

    /// <summary>
    /// Fichier donné à la main, dont NTLike ne sait ni l'identité ni la révision : l'image est restée à sa révision d'avant. Rien n'est prouvé si
    /// cette révision n'est pas connue, si elle a monté (une autre mise à jour du preset l'a remplacé, peut-être) ou si l'image en a déjà une
    /// dont le numéro est plus grand, donc sans doute plus récente que lui.
    /// </summary>
    private bool HasNotRisen(ImageUpdates image, List<InstalledUpdate> same, int kb) =>
        RevisionBefore is { } before && image.Revision <= before && same.TrueForAll(u => u.Kb < kb);
}
