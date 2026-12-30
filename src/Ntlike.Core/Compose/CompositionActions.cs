using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Security;
using Ntlike.Core.Trials;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Compose;

/// <summary>Ce que la nouvelle image Windows doit être, d'après la demande et l'image de départ.</summary>
/// <param name="Editions">Éditions demandées (<c>Professional</c>) ; vide = non comparées.</param>
/// <param name="Languages">Langues demandées ; vide = celles de l'image de départ.</param>
/// <param name="Architecture">Architecture de l'image de départ.</param>
/// <param name="Build">Build de l'image de départ.</param>
/// <param name="Revision">Sa révision.</param>
public sealed record CompositionExpectation(IReadOnlyList<string> Editions, IReadOnlyList<string> Languages, ImageArchitecture Architecture, int? Build, int? Revision)
{
    /// <summary>Image à relire : fichier ou dossier construit.</summary>
    public string Image { get; init; } = string.Empty;
}

/// <summary>
/// Arrête la construction, avant toute publication, si une étape que le plan ne tolère pas a échoué ou si une mise à jour manque : une image
/// incomplète ne remplace pas celle qui marche. L'échec d'une étape facultative reste un avertissement, comme dans toute construction.
/// </summary>
/// <param name="Workspace">Espace de travail.</param>
/// <param name="BuildId">Construction en cours.</param>
/// <param name="Files">Fichiers qui doivent exister.</param>
public sealed record CheckCompositionAction(string Workspace, string BuildId, IReadOnlyList<string> Files) : HostedAction
{
    /// <summary>Étapes dont le plan tolère l'échec (<see cref="FailurePolicy.Continue"/>).</summary>
    public IReadOnlyList<string> Tolerated { get; init; } = [];

    /// <summary>
    /// Mises à jour que la composition a choisies (<c>KB5072033</c>) : elles seules doivent être dans l'image. Un paquet du preset que l'image
    /// refuse, déjà remplacé par exemple, reste une ligne du rapport comme dans toute construction.
    /// </summary>
    public IReadOnlyList<string> Updates { get; init; } = [];

    /// <summary>Ce que la nouvelle image doit être ; null = elle n'est pas relue.</summary>
    public CompositionExpectation? Expected { get; init; }

    public override string Summary => "Étapes réussies, mises à jour présentes, fichiers écrits";

    public override IReadOnlyList<string> Details => [.. Files];

    public override string? Command => null;

    public override bool IsProgramOnly => true;

    public override bool HasChecks => false;

    public override bool CanRepeat => true;

    public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (new BuildJournals(context.Files).Read(Workspace, BuildId) is { } journal)
        {
            foreach (var accepted in AcceptedIn(journal, Tolerated))
            {
                context.Warn(accepted);
            }

            var problems = ProblemsOf(journal, Tolerated, Updates);
            if (problems.Count > 0)
            {
                foreach (var problem in problems.Skip(1))
                {
                    context.Warn(problem);
                }

                context.Fail($"{problems[0]} L'image précédente reste en place.");
            }
        }

        if (Files.FirstOrDefault(f => !context.Files.FileExists(f) && !context.Files.DirectoryExists(f)) is { } missing)
        {
            context.Fail($"{WinPath.GetFileName(missing)} n'a pas été écrit. L'image précédente reste en place.");
        }

        if (Expected is { } expected)
        {
            Compare(expected, context);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Relit l'image construite : le journal dit ce qui a été fait, pas ce qu'une commande du preset ou un autre programme a mis à sa place.
    /// Une autre édition, une autre architecture ou un build d'avant l'image de départ font une autre image que celle demandée.
    /// </summary>
    private static void Compare(CompositionExpectation expected, IHostedActionContext context)
    {
        IReadOnlyList<WimImageInfo> images;
        try
        {
            images = WindowsImageReader.ReadEditions(LocalPathFileSystem.PathForThisComputer(expected.Image));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            context.Warn($"Nouvelle image non relue : {ShortText.Cut(ex.Message, 100)}");
            return;
        }

        foreach (var language in expected.Languages.Where(l => images.Any(i => i.Languages.Count > 0 && !i.Languages.Contains(l, StringComparer.OrdinalIgnoreCase))))
        {
            context.Warn($"Langue demandée absente de la nouvelle image : {language}.");
        }

        var editions = images.Select(i => i.EditionId).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string? problem = null;
        if (expected.Editions.Count > 0 && editions.Count > 0 && !editions.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(expected.Editions))
        {
            problem = $"Éditions de la nouvelle image : {ShortText.Cut(string.Join(", ", editions), 30)}, au lieu de {ShortText.Cut(string.Join(", ", expected.Editions), 30)}.";
        }
        else if (images.FirstOrDefault(i => i.Architecture != ImageArchitecture.Unknown && expected.Architecture != ImageArchitecture.Unknown && i.Architecture != expected.Architecture) is { } other)
        {
            problem = $"Architecture de la nouvelle image : {ImageArchitectures.Tag(other.Architecture)}, au lieu de {ImageArchitectures.Tag(expected.Architecture)}.";
        }
        else if (expected.Build is { } build && images.Where(i => i.Build is not null).MinBy(i => (i.Build, i.ServicePackBuild ?? 0)) is { } lowest
            && (lowest.Build!.Value, lowest.ServicePackBuild ?? 0).CompareTo((build, expected.Revision ?? 0)) < 0)
        {
            problem = $"Build de la nouvelle image : {CompositionSources.VersionOf([lowest])}, en deçà de l'image de départ ({build}.{expected.Revision ?? 0}).";
        }

        if (problem is not null)
        {
            context.Fail($"{problem} L'image précédente reste en place.");
        }
    }

    /// <summary>Échecs que le plan tolère, avant la mise en place : l'image est publiée avec eux.</summary>
    internal static IReadOnlyList<string> AcceptedIn(BuildJournal journal, IReadOnlyList<string> tolerated) =>
        [.. journal.Steps.TakeWhile(s => s.Id != CompositionPlanner.PlaceId).Where(s => s.State == JournalStepState.Failed && tolerated.Contains(s.Id, StringComparer.Ordinal)).Select(Describe)];

    private static string Describe(JournalStep step) => $"Étape en échec : {ShortText.Cut(step.Title, 80)}.";

    /// <summary>« KB5072033 (mise à jour cumulative) » est la mise à jour « KB5072033 ».</summary>
    private static bool IsAmong(IReadOnlyList<string> updates, string name) =>
        updates.Any(u => name.Equals(u, StringComparison.OrdinalIgnoreCase) || name.StartsWith(u + " ", StringComparison.OrdinalIgnoreCase));

    /// <summary>Ce qui rend l'image incomplète, une phrase chacun.</summary>
    internal static IReadOnlyList<string> ProblemsOf(BuildJournal journal, IReadOnlyList<string> tolerated, IReadOnlyList<string> updates) =>
    [
        .. journal.Steps.Where(s => s.State == JournalStepState.Failed && !tolerated.Contains(s.Id, StringComparer.Ordinal)).Select(Describe),
        .. journal.Steps.SelectMany(s => s.Report)
            .Where(e => e.Section == ReportSections.Updates && e.Status is ReportStatus.NotFound or ReportStatus.Failed or ReportStatus.Refused && IsAmong(updates, e.Name))
            .Select(e => $"Mise à jour absente de l'image : {ShortText.Cut(e.Name, 80)}.")
            .Distinct(StringComparer.Ordinal),
    ];
}

/// <summary>Ce qu'il faut pour essayer une image avant de la publier.</summary>
/// <remarks>Classe et non enregistrement : <c>ToString</c> ne montre rien.</remarks>
/// <param name="runner">Fait l'essai.</param>
/// <param name="host">Machines virtuelles de cet ordinateur.</param>
/// <param name="request">Demande, sans l'image.</param>
/// <param name="secrets">Comptes du preset.</param>
/// <param name="inputs">Fichiers de l'ordinateur.</param>
/// <param name="isRequired">Sans machine virtuelle, l'image n'est pas publiée.</param>
public sealed class CompositionTrialGate(TrialRunner runner, ITrialHost host, TrialRequest request, ISecretResolver secrets, IPlanInputs inputs, bool isRequired)
{
    /// <summary>Verdict du dernier essai.</summary>
    internal TrialReport? Report { get; private set; }

    private const string ReportName = "Essai avant publication";

    /// <summary>Verdict d'un essai fait avant une reprise, qui ne le refait pas ; null sans essai.</summary>
    internal static TrialCheckState? VerdictOf(BuildJournal journal) => journal.Steps.Find(s => s.Id == CompositionPlanner.TrialId)?.Report.Find(e => e.Name == ReportName)?.Status switch
    {
        ReportStatus.Done => TrialCheckState.Right,
        ReportStatus.Info => TrialCheckState.Review,
        _ => null,
    };

    /// <summary>Programme qui fait tourner la machine.</summary>
    internal TrialEngine Engine => host.Engine;

    /// <summary>Scénarios demandés.</summary>
    internal IReadOnlyList<TrialScenario> Scenarios => [.. (request.Preset.Trial.Scenarios ?? []).DefaultIfEmpty(TrialScenario.Normal).Distinct()];

    /// <summary>Raison qui empêche tout essai sur cet ordinateur ; null s'il est possible.</summary>
    internal async Task<string?> ProblemAsync(CancellationToken cancellationToken)
    {
        try
        {
            var status = await host.ReadStatusAsync(request.Layout, cancellationToken).ConfigureAwait(false);
            return status.Problem;
        }
        catch (TrialHostException ex)
        {
            return ex.Message;
        }
    }

    internal async Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        if (await ProblemAsync(cancellationToken).ConfigureAwait(false) is not { } problem)
        {
            return;
        }

        if (isRequired)
        {
            context.Fail($"Essai impossible, donc rien ne sera publié : {problem}");
            return;
        }

        context.Warn($"L'image sera publiée sans essai : {problem}");
    }

    internal async Task RunAsync(string image, IHostedActionContext context, CancellationToken cancellationToken)
    {
        if (await ProblemAsync(cancellationToken).ConfigureAwait(false) is { } problem)
        {
            if (isRequired)
            {
                context.Fail($"Essai impossible : {problem} L'image précédente reste en place.");
            }

            context.Warn($"Image publiée sans essai : {problem}");
            context.Contribute(new ReportEntry(ReportSections.Deployment, ReportStatus.NotRun, ReportName) { Detail = problem });
            return;
        }

        var plan = TrialPlanner.Create(request with { Image = image, Date = DateTimeOffset.Now }, inputs);
        if (plan.HasErrors)
        {
            context.Fail($"Essai impossible : {plan.Issues.First(i => i.Severity == Validation.IssueSeverity.Error).Message} L'image précédente reste en place.");
        }

        Report = await runner.RunAsync(plan, secrets, inputs, progress => Show(progress, plan, context), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var first = Report.Checks.FirstOrDefault(c => c.State == Report.State && c.State != TrialCheckState.Right);
        // « À regarder » n'est pas un échec (une erreur d'un service au journal, un périphérique sans pilote) : l'image est publiée, avec ce verdict.
        var isRefused = Report.State == TrialCheckState.Failed || (isRequired && Report.State == TrialCheckState.Skipped);
        context.Contribute(new ReportEntry(ReportSections.Deployment, isRefused ? ReportStatus.Failed : Report.State == TrialCheckState.Right ? ReportStatus.Done : ReportStatus.Info, ReportName)
        {
            Detail = $"{Report.Verdict}\n{plan.Folder}",
        });
        var reason = first is null ? Report.Verdict : $"{first.Name}, {first.Actual}".TrimEnd(' ', ',');
        if (isRefused)
        {
            context.Fail($"L'essai n'est pas bon : {ShortText.Cut(reason, 120)}. L'image précédente reste en place.");
        }

        if (Report.State != TrialCheckState.Right)
        {
            context.Warn($"Essai à regarder : {ShortText.Cut(reason, 120)}.");
        }
    }

    private static void Show(TrialProgress progress, TrialPlan plan, IHostedActionContext context)
    {
        if (progress.IsMoment)
        {
            context.Report(progress.Text);
        }

        var share = plan.Timeout > TimeSpan.Zero ? Math.Min(0.95, progress.Seconds / plan.Timeout.TotalSeconds) : 0;
        context.ReportProgress(100 * (progress.Number - 1 + share) / Math.Max(1, progress.Count));
    }
}

/// <summary>Installe l'image dans une machine virtuelle ; un mauvais verdict arrête la construction avant toute publication.</summary>
public sealed record TryCompositionAction : HostedAction
{
    private readonly CompositionTrialGate _gate;

    internal TryCompositionAction(string image, CompositionTrialGate gate) => (Image, _gate) = (image, gate);

    /// <summary>Image essayée.</summary>
    public string Image { get; }

    /// <summary>Hyper-V garde la machine dans sa propre liste ; celle de QEMU ne sort pas de l'espace de travail.</summary>
    public override OutsideEffect? Effect => _gate.Engine == TrialEngine.HyperV ? new DestinationEffect("Hyper-V de cet ordinateur") : null;

    public override string Summary => $"Essai de {WinPath.GetFileName(Image)}";

    public override IReadOnlyList<string> Details => [Image, "Scénarios : " + string.Join(", ", _gate.Scenarios.Select(TrialText.Name))];

    public override string? Command => null;

    public override bool IsProgramOnly => true;

    public override bool CanRepeat => true;

    public override Task CheckAsync(IHostedActionContext context, CancellationToken cancellationToken) => _gate.CheckAsync(context, cancellationToken);

    public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken) => _gate.RunAsync(Image, context, cancellationToken);
}

/// <summary>Étapes qui envoient l'image ailleurs : serveur, partage. Chacune est tentée, même si une autre a échoué.</summary>
/// <param name="Workspace">Espace de travail.</param>
/// <param name="BuildId">Construction en cours.</param>
/// <param name="Steps">Identifiants des étapes.</param>
public sealed record CompositionPublication(string Workspace, string BuildId, IReadOnlyList<string> Steps)
{
    /// <summary>Celles qui ont échoué.</summary>
    internal IReadOnlyList<JournalStep> FailedIn(BuildJournal journal) => [.. journal.Steps.Where(s => s.State == JournalStepState.Failed && Steps.Contains(s.Id, StringComparer.Ordinal))];
}

/// <summary>Donne aux fichiers construits la place de ceux de l'image précédente, par un renommage.</summary>
/// <param name="Outputs">Fichiers et dossiers.</param>
/// <param name="Staging">Dossier où ils ont été construits ; il disparaît.</param>
public sealed record PlaceCompositionAction(IReadOnlyList<StagedOutput> Outputs, string Staging) : HostedAction
{
    /// <summary>Publication : tant qu'elle a échoué quelque part, l'image précédente reste en place et la reprise la refait.</summary>
    public CompositionPublication? Publication { get; init; }

    public override string Summary => "Remplacement en une fois";

    public override IReadOnlyList<string> Details => [.. Outputs.Select(o => o.Final)];

    public override string? Command => null;

    public override bool IsProgramOnly => true;

    public override bool HasChecks => false;

    public override bool CanRepeat => true;

    /// <inheritdoc />
    /// <remarks>Refaite après une coupure, l'étape finit ce qu'elle avait commencé : un fichier déjà en place n'est plus à côté.</remarks>
    public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Publication is { } publication && new BuildJournals(context.Files).Read(publication.Workspace, publication.BuildId) is { } journal && publication.FailedIn(journal) is { Count: > 0 } failed)
        {
            foreach (var other in failed.Skip(1))
            {
                context.Warn(Describe(other));
            }

            context.Fail($"Publication en échec : {Describe(failed[0])} L'image précédente reste en place.");
        }

        foreach (var output in Outputs)
        {
            Place(LocalPathFileSystem.PathForThisComputer(output.Staged), LocalPathFileSystem.PathForThisComputer(output.Final));
        }

        FileTree.Delete(LocalPathFileSystem.PathForThisComputer(Staging));
        return Task.CompletedTask;
    }

    private static string Describe(JournalStep step) => $"{ShortText.Cut(step.Title, 80)}{(string.IsNullOrWhiteSpace(step.Error) ? string.Empty : $" ({ShortText.Cut(step.Error.TrimEnd('.', ' '), 120)})")}.";

    private static void Place(string staged, string final)
    {
        if (File.Exists(staged))
        {
            if (Directory.Exists(final))
            {
                throw new IOException($"Un dossier porte déjà ce nom : {final}");
            }

            // L'ISO ou le disque virtuel d'un preset peut avoir un dossier à lui, pas encore créé.
            if (Path.GetDirectoryName(final) is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
            }

            FileTree.Replace(staged, final);
            return;
        }

        var previous = final + ".ancien";
        if (Directory.Exists(staged))
        {
            if (Directory.Exists(final))
            {
                FileTree.Delete(previous);
                FileTree.Move(final, previous);
            }

            try
            {
                FileTree.Move(staged, final);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && Directory.Exists(previous) && !Directory.Exists(final))
            {
                FileTree.Move(previous, final);
                throw;
            }
        }
        else if (!File.Exists(final) && !Directory.Exists(final))
        {
            throw new FileNotFoundException($"Image construite introuvable : {staged}", staged);
        }

        FileTree.Delete(previous);
    }
}
