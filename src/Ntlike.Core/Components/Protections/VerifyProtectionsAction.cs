using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Components.Protections;

/// <summary>
/// Contrôle des fonctions protégées dans l'image montée : le contenu d'origine est lu avant les retraits, puis comparé à celui de
/// l'image terminée (<c>ntlike image verify</c>).
/// </summary>
/// <param name="Functions">Identifiants des fonctions protégées.</param>
/// <param name="MountDirectory">Dossier de montage.</param>
/// <param name="Layout">Espace de travail, où sont gardés le contenu d'origine et le résultat.</param>
/// <param name="Index">Édition.</param>
public sealed record VerifyProtectionsAction(IReadOnlyList<string> Functions, string MountDirectory, WorkspaceLayout Layout, int Index) : HostedAction
{
    /// <summary>Vrai avant les retraits : le contenu d'origine est lu et gardé, rien n'est comparé.</summary>
    public bool ReadsSource { get; init; }

    public string? Edition { get; init; }

    /// <summary>
    /// Contenu d'origine, gardé avec la construction : une reprise peut refaire la comparaison. Null pour <c>ntlike image verify</c>, qui le
    /// garde dans l'espace de travail jusqu'à la comparaison.
    /// </summary>
    public string? SourceFile { get; init; }

    /// <summary>Retraits du preset que les protections empêchent.</summary>
    public IReadOnlyList<KeptRemoval> Kept { get; init; } = [];

    /// <summary>Retraits que le preset fait encore : ce qu'un service protégé en garde n'est connu que dans l'image.</summary>
    public RequestedRemovals? Requested { get; init; }

    public override string Summary => ReadsSource ? "Contenu d'origine des fonctions protégées" : "Fonctions protégées comparées à l'image d'origine";

    public override IReadOnlyList<string> Details => [PlanningSupport.FormatList(Selected.Select(f => f.Name), 10)];

    public override string Command => "image verify";

    public override string CommandOptions => $"--mounted {CommandLine.QuoteAlways(MountDirectory)} --index {Index}{(ReadsSource ? " --before" : string.Empty)}";

    public override bool AsksConfirmation => false;

    public override bool HasChecks => false;

    public override bool AllowFailure => true;

    /// <summary>L'image n'est que lue.</summary>
    public override bool CanRepeat => true;

    public override bool OnlyReads => true;

    public override IEnumerable<string?> Definition => [.. base.Definition, .. Functions, .. Kept.Select(k => $"{k.Function.Id} {k.List} {k.Name}"), .. Requested?.Services ?? [], .. Requested?.Paths ?? []];

    private IReadOnlyList<ProtectedFunction> Selected => ProtectionCatalog.Default.Resolve(Functions);

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ProtectionReport? report;
        try
        {
            report = await VerifyAsync(context.Files, context.GetService<IImageInventory>(), context.GetService<IDismService>(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Un contrôle impossible n'arrête pas la construction.
            context.Warn("Fonctions protégées non contrôlées : " + ex.Message);
            return;
        }

        if (report is null)
        {
            return;
        }

        foreach (var (line, isWarning) in Describe(report))
        {
            if (isWarning)
            {
                context.Warn(line);
            }
            else
            {
                context.Report(line);
            }
        }

        foreach (var function in report.Functions)
        {
            var status = function.State switch
            {
                ProtectionState.Incomplete => ReportStatus.Failed,
                ProtectionState.Absent => ReportStatus.NotFound,
                _ => ReportStatus.Done,
            };
            context.Contribute(new ReportEntry(ReportSections.Protections, status, function.Name) { Detail = function.Result() });
            foreach (var name in function.Kept)
            {
                context.Contribute(new ReportEntry(ReportSections.Protections, ReportStatus.Kept, name) { Detail = "Conservé pour " + ProtectionCatalog.Default.Find(function.Id)?.Purpose });
            }
        }

        if (report.Unread.Count > 0)
        {
            context.Contribute(new ReportEntry(ReportSections.Protections, ReportStatus.Info, "Non contrôlé") { Detail = Unread(report) });
        }
    }

    /// <summary>Lit l'image, écrit le résultat dans l'espace de travail et le rend ; null avant les retraits.</summary>
    public async Task<ProtectionReport?> VerifyAsync(IFileSystem files, IImageInventory? inventory, IDismService? dism, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        var functions = Selected;
        var source = SourceFile ?? ProtectionReport.SourceFileFor(Layout, Index);
        var before = ReadsSource ? null : ProtectionReport.ReadJson<ProtectedImageContent>(files, source);
        var content = await ProtectedImageContent.ReadAsync(
            functions, inventory ?? new OfflineImageInventory(files), dism, LocalPathFileSystem.PathForThisComputer(MountDirectory), cancellationToken, before).ConfigureAwait(false);
        if (ReadsSource)
        {
            files.CreateDirectory(WinPath.GetDirectoryName(source)!);
            ProtectionReport.WriteJson(files, source, content);
            return null;
        }

        var report = content.Compare(functions, before, Kept, Requested) with { Index = Index, Edition = Edition };
        files.CreateDirectory(Layout.LogDirectory);
        ProtectionReport.WriteJson(files, ProtectionReport.FileFor(Layout, Index), report);
        if (SourceFile is null && files.FileExists(source))
        {
            files.Delete(source, recurse: false);
        }

        return report;
    }

    /// <summary>Lignes du journal : ce qui a été conservé, puis l'état de chaque fonction.</summary>
    public static IEnumerable<(string Line, bool IsWarning)> Describe(ProtectionReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        foreach (var function in report.Functions.Where(f => f.Kept.Count > 0))
        {
            if (ProtectionCatalog.Default.Find(function.Id) is { } entry)
            {
                yield return (RemovalAdvice.KeptSentence(entry, function.Kept), false);
            }
        }

        foreach (var function in report.Functions)
        {
            yield return (function.Describe(), function.State == ProtectionState.Incomplete);
        }

        if (report.Unread.Count > 0)
        {
            yield return ($"Fonctions protégées, non contrôlé : {Unread(report)}.", true);
        }
    }

    private static string Unread(ProtectionReport report) => PlanningSupport.FormatList(report.Unread.Select(RemovalLists.Label), 9);

    /// <summary>Étape qui lit le contenu d'origine, dès que l'édition est montée.</summary>
    public static IEnumerable<PlanStep> ReadSource(PlanContext context) =>
        Step(context, "protections-source", "Lecture des fonctions protégées", null);

    /// <summary>Étape de contrôle, une fois l'image terminée.</summary>
    /// <param name="context">Contexte de l'édition.</param>
    /// <param name="kept">Retraits que les protections empêchent.</param>
    public static IEnumerable<PlanStep> Verify(PlanContext context, IReadOnlyList<KeptRemoval> kept) =>
        Step(context, "protections-verify", "Vérification des fonctions protégées", kept ?? throw new ArgumentNullException(nameof(kept)));

    private static IEnumerable<PlanStep> Step(PlanContext context, string id, string title, IReadOnlyList<KeptRemoval>? kept)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Target is not { Kind: ImageTargetKind.Install } target
            || ProtectionCatalog.Default.Resolve(context.Preset.Components?.Protect) is not { Count: > 0 } functions)
        {
            return [];
        }

        return
        [
            new PlanStep
            {
                Id = context.StepId(id),
                Title = title,
                Phase = kept is null ? PlanPhase.RemoveComponents : PlanPhase.Cleanup,
                TargetLabel = target.Label,
                Actions =
                [
                    new VerifyProtectionsAction(functions.Select(f => f.Id).ToList(), target.MountDirectory, context.Layout, target.Index)
                    {
                        ReadsSource = kept is null,
                        Edition = target.Name,
                        SourceFile = WinPath.Combine(BuildJournals.FolderOf(context.Layout.Root, context.Identity.Id), $"protections-{target.Index}.json"),
                        Kept = kept ?? [],
                        Requested = kept is null ? null : RequestedRemovals.Of(context.Preset),
                    },
                ],
            },
        ];
    }
}
