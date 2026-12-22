using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using Spectre.Console;

namespace Ntlike.Cli.Planning;

/// <summary>Plan prêt à être affiché, exporté ou exécuté.</summary>
internal sealed class PreparedPlan
{
    public required string PresetPath { get; init; }

    public required PresetLoadResult Loaded { get; init; }

    public required BuildRequest Request { get; init; }

    public required BuildPlan Plan { get; init; }

    public required SecretSession Secrets { get; init; }

    /// <summary>Remarques sur la préparation (éditions non lues, fichiers non vérifiés…).</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>Problèmes de chargement du preset, puis de validation et de planification (réunis dans <see cref="BuildPlan.Issues"/>).</summary>
    public IReadOnlyList<ValidationIssue> Issues => Plan.Issues;

    public bool HasErrors => Plan.HasErrors;

    public SecretMasker Masker => Secrets.CreateMasker();
}

/// <summary>
/// Contexte de planification sans plan complet : fichier de réponses seul, artefacts de déploiement seuls. Sans source, les
/// emplacements sont ceux d'une construction à partir d'une ISO dans l'espace de travail.
/// </summary>
internal sealed class PreparedContext
{
    public required PresetLoadResult Loaded { get; init; }

    /// <summary>Preset chargé ; la commande peut l'adapter en mémoire (le fichier n'est jamais modifié).</summary>
    public Preset Preset => Loaded.Preset;

    public required BuildRequest Request { get; init; }

    public required IPlanInputs Inputs { get; init; }

    public required IToolLocator Tools { get; init; }

    public required SecretSession Secrets { get; init; }

    /// <summary>Remarques sur la préparation.</summary>
    public required List<string> Notes { get; init; }

    /// <summary>Contexte des planificateurs du moteur.</summary>
    /// <param name="secrets">Résolveur ; celui de <see cref="Secrets"/> par défaut.</param>
    public PlanContext CreatePlanContext(ISecretResolver? secrets = null) =>
        new(Preset, Request, new WorkspaceLayout(Request.WorkspaceRoot), secrets ?? Secrets.Resolver, Tools, Inputs);
}

/// <summary>Options de préparation d'un plan.</summary>
/// <param name="Secrets">Traitement des secrets.</param>
/// <param name="InspectSource">Lit les éditions de la source avec DISM (Windows élevé).</param>
/// <param name="RequireInspection">Une lecture impossible est une erreur (construction) au lieu d'une remarque (aperçu).</param>
internal sealed record PlanPreparationOptions(SecretMode Secrets, bool InspectSource, bool RequireInspection)
{
    /// <summary>Outils inscrits dans le plan ; null = ceux de cet ordinateur.</summary>
    public IToolLocator? Tools { get; init; }

    /// <summary>Dossiers de l'ordinateur de construction supposés présents quand ils ne sont pas accessibles ici.</summary>
    public IReadOnlyList<string> AssumedPaths { get; init; } = [];
}

/// <summary>
/// Étapes communes à <c>plan</c>, <c>build</c>, <c>export-script</c> et <c>validate</c> : chargement du preset, lecture des
/// éditions de la source, contexte de validation et construction du plan.
/// </summary>
internal sealed class PlanPreparer(
    IHostEnvironment host,
    IToolLocator tools,
    SourceInspector inspector,
    IEnumerable<ISecretProtector> protectors)
{
    /// <param name="settings">Options de la commande.</param>
    /// <param name="options">Options de préparation.</param>
    /// <param name="prompts">Console des saisies de secrets.</param>
    /// <param name="progress">Reçoit les étapes de la préparation (français).</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<PreparedPlan> PrepareAsync(
        PresetSourceSettings settings,
        PlanPreparationOptions options,
        IAnsiConsole prompts,
        Action<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);
        var loaded = PresetFiles.Load(settings.PresetPath);
        var notes = new List<string>();
        var request = settings.ToRequest();
        request.Timestamp = host.Now;
        request.KnownImages = (await ReadImagesAsync(request, options, notes, progress, cancellationToken).ConfigureAwait(false)).ToList();

        var secrets = SecretSession.Create(options.Secrets, prompts, protectors, host);
        var context = PresetValidationContexts.FromCatalogs(request);
        var plan = Build(loaded.Preset, request, settings, options.Tools ?? tools, secrets.Resolver, context, notes);
        plan.Issues.InsertRange(0, loaded.Issues);
        secrets.ReportFailures(plan.Issues);
        cancellationToken.ThrowIfCancellationRequested();
        return new PreparedPlan
        {
            PresetPath = settings.PresetPath,
            Loaded = loaded,
            Request = request,
            Plan = plan,
            Secrets = secrets,
            Notes = notes,
        };
    }

    /// <summary>Prépare un contexte de planification sans construire de plan ; la source est facultative.</summary>
    /// <param name="settings">Options de la commande.</param>
    /// <param name="options">Options de préparation.</param>
    /// <param name="prompts">Console des saisies de secrets.</param>
    /// <param name="progress">Reçoit les étapes de la préparation (français).</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<PreparedContext> PrepareContextAsync(
        PresetSourceSettings settings,
        PlanPreparationOptions options,
        IAnsiConsole prompts,
        Action<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);
        var loaded = PresetFiles.Load(settings.PresetPath);
        var notes = new List<string>();
        var request = settings.ToRequest();
        request.Timestamp = host.Now;
        if (string.IsNullOrWhiteSpace(settings.Source))
        {
            request.SourceKind = SourceKind.Iso;
            request.SourcePath = WinPath.Combine(request.WorkspaceRoot, "source.iso");
        }
        else
        {
            request.KnownImages = (await ReadImagesAsync(request, options, notes, progress, cancellationToken).ConfigureAwait(false)).ToList();
        }

        return new PreparedContext
        {
            Loaded = loaded,
            Request = request,
            Inputs = CreateInputs(request, PresetFiles.DirectoryOf(settings.PresetPath), options.AssumedPaths),
            Tools = options.Tools ?? tools,
            Secrets = SecretSession.Create(options.Secrets, prompts, protectors, host),
            Notes = notes,
        };
    }

    /// <summary>Lecture des fichiers d'entrée du preset adaptée à cet hôte.</summary>
    /// <param name="request">Demande de construction.</param>
    /// <param name="localPresetDirectory">Dossier réel du fichier preset sur cet ordinateur.</param>
    /// <param name="assumedPaths">Dossiers supposés présents sur l'ordinateur de construction quand ils ne sont pas accessibles ici.</param>
    public IPlanInputs CreateInputs(BuildRequest request, string localPresetDirectory, IReadOnlyList<string>? assumedPaths = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var moved = request.PresetDirectory is not null
                    && !string.Equals(Path.TrimEndingDirectorySeparator(request.PresetDirectory), Path.TrimEndingDirectorySeparator(localPresetDirectory), StringComparison.OrdinalIgnoreCase);
        return host.IsWindows && OperatingSystem.IsWindows() && !moved
            ? PhysicalPlanInputs.Instance
            : new HostPlanInputs(moved ? request.PresetDirectory : null, localPresetDirectory, request.SourcePath, assumedPaths);
    }

    private async Task<IReadOnlyList<WimImageInfo>> ReadImagesAsync(BuildRequest request, PlanPreparationOptions options, List<string> notes, Action<string>? progress, CancellationToken cancellationToken)
    {
        if (!options.InspectSource)
        {
            notes.Add("Éditions de la source non lues (--no-source-info) : architecture amd64 supposée, version de Windows inconnue, contrôles liés à l'édition non effectués.");
            return [];
        }

        if (!host.IsWindows)
        {
            notes.Add("Éditions de la source non lues (DISM exige Windows) : architecture amd64 supposée, version de Windows inconnue, contrôles liés à l'édition non effectués.");
            return [];
        }

        if (!host.Elevation.IsElevated)
        {
            notes.Add("Éditions de la source non lues (DISM exige les droits d'administrateur) : architecture amd64 supposée, version de Windows inconnue, contrôles liés à l'édition non effectués.");
            return [];
        }

        try
        {
            var inspection = await inspector.InspectAsync(request.SourcePath, request.Indexes, progress, cancellationToken).ConfigureAwait(false);
            return inspection.Images;
        }
        catch (Exception ex) when (!options.RequireInspection && ex is CliException or DismException)
        {
            notes.Add($"Éditions de la source non lues : {ex.Message}");
            return [];
        }
    }

    private BuildPlan Build(Preset preset, BuildRequest request, PresetSourceSettings settings, IToolLocator planTools, ISecretResolver secrets, PresetValidationContext context, List<string> notes)
    {
        var inputs = CreateInputs(request, PresetFiles.DirectoryOf(settings.PresetPath));
        var plan = new PlanBuilder(planTools, inputs).Build(preset, request, secrets, context);
        if (inputs is not HostPlanInputs { UnverifiablePaths.Count: > 0 } hostInputs)
        {
            return plan;
        }

        // Des chemins Windows ne sont pas accessibles ici : un « fichier introuvable » serait trompeur. Le plan est
        // reconstruit sans lecture des fichiers d'entrée (contrôles et énumérations reportés à l'exécution).
        notes.Add(
            "Chemins Windows inaccessibles depuis ce système, non vérifiés : " + string.Join(", ", hostInputs.UnverifiablePaths)
            + ". Les fichiers d'entrée ne sont pas examinés ; utilisez des chemins relatifs au preset ({preset}) pour les contrôler ici.");
        return new PlanBuilder(planTools, NoPlanInputs.Instance).Build(preset, request, secrets, context);
    }
}
