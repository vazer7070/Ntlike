using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Updates;

/// <summary>Fichier à ajouter par DISM.</summary>
/// <param name="File">Mise à jour.</param>
/// <param name="Arguments">Arguments de DISM.</param>
internal sealed record PackageCall(UpdateFileInfo File, string Arguments)
{
    /// <summary>Pile de maintenance extraite d'une mise à jour qui contient autre chose : son ajout ne fait pas celui de la mise à jour.</summary>
    public bool IsPrerequisite { get; init; }
}

/// <summary>
/// Avant <c>/Add-Package</c> : un paquet que l'image a déjà, ou qu'un plus récent y remplace, n'est pas ajouté de nouveau ; un paquet extrait
/// (<see cref="PackageCache"/>) est ajouté depuis son dossier. Après : une ligne du rapport par paquet.
/// </summary>
internal sealed record UpdatePackageGuard(string MountDirectory, IReadOnlyList<PackageCall> Calls) : ActionGuard
{
    /// <summary>Début de la précision donnée au rapport pour un paquet que l'image a déjà.</summary>
    internal const string AlreadyPresent = "Déjà présent";

    /// <summary>
    /// Faux quand le paquet doit être ajouté de nouveau : une langue ou une fonctionnalité vient d'être ajoutée, et ses fichiers ne sont pas à jour.
    /// </summary>
    public bool CanSkip { get; init; } = true;

    /// <summary>L'action ne fait que préparer l'ajout (copie dans un dossier à part) : rien n'est dit au rapport.</summary>
    public bool IsPreparation { get; init; }

    /// <summary>Script qui ajoute plusieurs fichiers, dont certains peuvent ne pas s'appliquer : il donne lui-même ses lignes au rapport.</summary>
    public string? DismPath { get; init; }

    /// <summary>
    /// Fichier qu'une étape précédente écrit si elle a ajouté une langue ou une capacité prise dans un support : la même mise à jour cumulative est
    /// alors ajoutée de nouveau, bien que l'image l'ait. Null : sans objet.
    /// </summary>
    public string? AddedMarker { get; init; }

    /// <summary>Répare le magasin de composants d'un Windows installé, quand c'est lui qui refuse la mise à jour ; null pour une image.</summary>
    public PlanAction? StoreRepair { get; init; }

    public override PlanAction? RepairFor(uint code) => !IsPreparation && Dism.DismErrors.IsStoreDamaged(code) ? StoreRepair : null;

    public override async Task<PlanAction?> PrepareAsync(PlanAction action, IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(context);
        var image = CanSkip
            ? await ImageUpdates.ReadAsync(string.Empty, MountDirectory, context.GetService<IImageInventory>() ?? new OfflineImageInventory(context.Files), cancellationToken).ConfigureAwait(false)
            : null;
        var reapplies = AddedMarker is { } marker && context.Files.FileExists(marker);
        var packages = context.GetService<PackageCache>();
        var cache = IsPreparation ? null : packages;
        var expanded = new IReadOnlyList<ExpandedPackage>?[Calls.Count];
        if (cache is not null)
        {
            await Parallel.ForAsync(0, Calls.Count, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = cancellationToken }, async (i, token) =>
                expanded[i] = Find(image, Calls[i].File, null) is null ? await ExpandAsync(cache, Calls[i].File, context, token).ConfigureAwait(false) : null).ConfigureAwait(false);
        }

        var kept = new List<PackageCall>();
        for (var i = 0; i < Calls.Count; i++)
        {
            var call = Calls[i];
            var present = Find(image, call.File, expanded[i]);
            if (present is null && expanded[i] is null && packages is not null && image is { Error: null } && call.File is { Kind: UpdateKind.ServicingStack, IsFolder: false })
            {
                present = image.Find(UpdateKind.ServicingStack, null, await StacksAsync(packages, call.File, context, cancellationToken).ConfigureAwait(false));
            }

            if (present is not null)
            {
                if (reapplies && call.File.Kind == UpdateKind.Cumulative)
                {
                    if (IsSame(image!, present, call.File))
                    {
                        kept.Add(call);
                        continue;
                    }

                    if (!IsPreparation)
                    {
                        context.Warn($"Langues ou capacités ajoutées sans correctif : réinstallez la mise à jour cumulative {present.Version}.");
                    }
                }

                if (!IsPreparation)
                {
                    context.Report($"{Name(call.File)} : déjà présent ({present.Version}).");
                    context.Contribute(new ReportEntry(ReportSections.Updates, ReportStatus.Info, Name(call.File)) { Detail = $"{AlreadyPresent}, {present.StateText} : {present.Display} {present.Version}".TrimEnd() });
                }

                continue;
            }

            kept.AddRange(Replace(call, expanded[i], image));
        }

        if (kept.Count == 0)
        {
            return null;
        }

        if (kept.SequenceEqual(Calls))
        {
            return action;
        }

        return action switch
        {
            PowerShellAction script when DismPath is { } dism => script with { Script = UpdatePlanner.ApplicableScript(dism, kept) },
            RunProcessAction process when kept.Count == 1 => process with { Arguments = kept[0].Arguments },

            // Un .msu extrait en plusieurs paquets (pile de maintenance, puis cumulative) : le même script, qui tolère ce qui ne s'applique pas.
            RunProcessAction process => new PowerShellAction(UpdatePlanner.ApplicableScript(process.FileName, kept, mustApply: true))
            {
                Description = action.Description, OutputKind = ProcessOutputKind.Dism, AllowFailure = process.AllowFailure,
            },
            _ => action,
        };
    }

    /// <summary>
    /// Appels des paquets extraits d'un fichier ; le fichier lui-même s'il ne s'extrait pas. Quand seule la pile de maintenance est voulue (WinRE),
    /// le reste du fichier n'est pas ajouté.
    /// </summary>
    private static IReadOnlyList<PackageCall> Replace(PackageCall call, IReadOnlyList<ExpandedPackage>? expanded, ImageUpdates? image)
    {
        var path = CommandLine.QuoteAlways(call.File.Path);
        if (expanded is null || !call.Arguments.Contains(path, StringComparison.Ordinal))
        {
            return [call];
        }

        var packages = expanded.Select(p => (p.Path, Identity: CbsIdentity.TryParse(p.Identity))).ToList();
        if (call.File.Kind == UpdateKind.ServicingStack)
        {
            packages.RemoveAll(p => p.Identity?.Kind != UpdateKind.ServicingStack);
            if (packages.Count == 0)
            {
                return [call];
            }
        }

        packages.RemoveAll(p => image is not null && p.Identity is { } identity && image.Find(UpdateKind.Other, null, [identity]) is not null);
        var hasMain = packages.Exists(p => p.Identity?.Kind != UpdateKind.ServicingStack);
        return [.. packages.Select(p => call with
        {
            Arguments = call.Arguments.Replace(path, CommandLine.QuoteAlways(p.Path), StringComparison.Ordinal),
            IsPrerequisite = hasMain && p.Identity?.Kind == UpdateKind.ServicingStack,
        })];
    }

    public override void Succeeded(PlanAction action, IHostedActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (IsPreparation || action is PowerShellAction)
        {
            return;
        }

        foreach (var call in Calls)
        {
            context.Contribute(new ReportEntry(ReportSections.Updates, ReportStatus.Added, Name(call.File)));
        }
    }

    public override void Failed(PlanAction action, string reason, IHostedActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (IsPreparation)
        {
            return;
        }

        foreach (var name in Calls.Select(c => Name(c.File)).Distinct(StringComparer.Ordinal))
        {
            context.Contribute(new ReportEntry(ReportSections.Updates, ReportStatus.Refused, name) { Detail = reason });
        }
    }

    /// <summary>« KB5048667 (mise à jour cumulative) ».</summary>
    internal static string Name(UpdateFileInfo file) =>
        (file.KbNumber is { } kb ? $"KB{kb}" : file.FileName) + (file.Kind == UpdateKind.Other ? string.Empty : $" ({UpdateClassifier.KindLabel(file.Kind)})");

    /// <summary>Le paquet présent est celui du fichier, pas un plus récent.</summary>
    private static bool IsSame(ImageUpdates image, InstalledUpdate present, UpdateFileInfo file) =>
        (present.Kb is { } kb && kb == file.KbNumber) || (UpdateStore.RevisionOf(file.Path) is { } revision && revision == image.Revision);

    private static InstalledUpdate? Find(ImageUpdates? image, UpdateFileInfo file, IReadOnlyList<ExpandedPackage>? expanded) =>
        image is null or { Error: not null }
            ? null
            : image.Find(file.Kind, file.KbNumber, [.. (expanded ?? []).Select(p => CbsIdentity.TryParse(p.Identity)).OfType<CbsIdentity>()], UpdateStore.RevisionOf(file.Path));

    private async Task<IReadOnlyList<CbsIdentity>> StacksAsync(PackageCache cache, UpdateFileInfo file, IHostedActionContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await cache.ServicingStacksAsync(file.Path, context.Processes, context.Tools, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!IsPreparation)
            {
                context.Report($"{file.FileName} : {ex.Message} Le fichier d'origine est ajouté.");
            }

            return [];
        }
    }

    private static async Task<IReadOnlyList<ExpandedPackage>?> ExpandAsync(PackageCache cache, UpdateFileInfo file, IHostedActionContext context, CancellationToken cancellationToken)
    {
        // Un paquet de langue ou une fonctionnalité a ses satellites à côté de lui : il s'ajoute depuis son dossier d'origine.
        if (file.IsFolder || file.Kind is UpdateKind.LanguagePack or UpdateKind.FeatureOnDemand or UpdateKind.WinPEComponent)
        {
            return null;
        }

        try
        {
            return await cache.ExpandAsync(file.Path, context.Processes, context.Tools, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Report($"{file.FileName} : {ex.Message} Le fichier d'origine est ajouté.");
            return null;
        }
    }
}
