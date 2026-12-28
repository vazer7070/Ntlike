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
internal sealed record PackageCall(UpdateFileInfo File, string Arguments);

/// <summary>
/// Avant <c>/Add-Package</c> : un paquet que l'image a déjà, ou qu'un plus récent y remplace, n'est pas ajouté de nouveau ; un paquet extrait
/// (<see cref="PackageCache"/>) est ajouté depuis son dossier. Après : une ligne du rapport par paquet.
/// </summary>
internal sealed record UpdatePackageGuard(string MountDirectory, IReadOnlyList<PackageCall> Calls) : ActionGuard
{
    /// <summary>
    /// Faux quand le paquet doit être ajouté de nouveau : une langue ou une fonctionnalité vient d'être ajoutée, et ses fichiers ne sont pas à jour.
    /// </summary>
    public bool CanSkip { get; init; } = true;

    /// <summary>L'action ne fait que préparer l'ajout (copie dans un dossier à part) : rien n'est dit au rapport.</summary>
    public bool IsPreparation { get; init; }

    /// <summary>Script qui ajoute plusieurs fichiers, dont certains peuvent ne pas s'appliquer : il donne lui-même ses lignes au rapport.</summary>
    public string? DismPath { get; init; }

    public override async Task<PlanAction?> PrepareAsync(PlanAction action, IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(context);
        var image = CanSkip
            ? await ImageUpdates.ReadAsync(string.Empty, MountDirectory, context.GetService<IImageInventory>() ?? new OfflineImageInventory(context.Files), cancellationToken).ConfigureAwait(false)
            : null;
        var cache = IsPreparation ? null : context.GetService<PackageCache>();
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
            if (Find(image, call.File, expanded[i]) is { } present)
            {
                if (!IsPreparation)
                {
                    context.Report($"{Name(call.File)} : déjà présent ({present.Version}).");
                    context.Contribute(new ReportEntry(ReportSections.Updates, ReportStatus.Info, Name(call.File)) { Detail = $"Déjà présent, {present.StateText} : {present.Display} {present.Version}".TrimEnd() });
                }

                continue;
            }

            kept.AddRange(expanded[i] is { } packages && !call.File.IsFolder
                ? packages.Where(p => image is null || CbsIdentity.TryParse(p.Identity) is not { } identity || image.Find(UpdateKind.Other, null, [identity]) is null)
                    .Select(p => call with { Arguments = call.Arguments.Replace(CommandLine.QuoteAlways(call.File.Path), CommandLine.QuoteAlways(p.Path), StringComparison.Ordinal) })
                : [call]);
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
            RunProcessAction process => new PowerShellAction(UpdatePlanner.ApplicableScript(process.FileName, kept))
            {
                Description = action.Description, OutputKind = ProcessOutputKind.Dism, AllowFailure = process.AllowFailure,
            },
            _ => action,
        };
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

    private static InstalledUpdate? Find(ImageUpdates? image, UpdateFileInfo file, IReadOnlyList<ExpandedPackage>? expanded) =>
        image is null or { Error: not null }
            ? null
            : image.Find(file.Kind, file.KbNumber, [.. (expanded ?? []).Select(p => CbsIdentity.TryParse(p.Identity)).OfType<CbsIdentity>()], UpdateStore.RevisionOf(file.Path));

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
