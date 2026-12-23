using Ntlike.Cli.Commands.Image;
using Ntlike.Core.Downloads.Updates;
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

    public required HostPlanInputs Inputs { get; init; }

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

    /// <summary>Mises à jour en ligne (<c>updates.online</c>) : sans réseau, cherchées, ou téléchargées ; null = ignorées.</summary>
    public OnlineUpdateMode? OnlineUpdates { get; init; } = OnlineUpdateMode.Offline;
}

/// <summary>
/// Étapes communes à <c>plan</c>, <c>build</c>, <c>export-script</c> et <c>validate</c> : chargement du preset, lecture des
/// éditions de la source, contexte de validation et construction du plan.
/// </summary>
internal sealed class PlanPreparer(
    IHostEnvironment host,
    IToolLocator tools,
    SourceInspector inspector,
    IEnumerable<ISecretProtector> protectors,
    IOnlineUpdateResolver onlineUpdates)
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
        if (loaded.Preset.System == PresetSystem.Linux)
        {
            ReadLinuxImage(loaded.Preset, request, settings, cancellationToken);
        }
        else
        {
            ImageArguments.ToIndexes(settings.Editions);
            request.KnownImages = (await ReadImagesAsync(request, options, notes, progress, cancellationToken).ConfigureAwait(false)).ToList();
        }

        var secrets = SecretSession.Create(options.Secrets, prompts, protectors, host, cancellationToken);
        var context = PresetValidationContexts.FromCatalogs(request);
        var online = await ResolveOnlineUpdatesAsync(loaded.Preset, request, options.OnlineUpdates, progress, cancellationToken).ConfigureAwait(false);
        var plan = Build(online, request, settings, options.Tools ?? tools, secrets.Resolver, context, notes);
        plan.Issues.InsertRange(0, [.. loaded.Issues, .. online.Issues]);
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
        else if (loaded.Preset.System == PresetSystem.Linux)
        {
            ReadLinuxImage(loaded.Preset, request, settings, cancellationToken);
        }
        else
        {
            ImageArguments.ToIndexes(settings.Editions);
            request.KnownImages = (await ReadImagesAsync(request, options, notes, progress, cancellationToken).ConfigureAwait(false)).ToList();
        }

        return new PreparedContext
        {
            Loaded = loaded,
            Request = request,
            Inputs = CreateInputs(request, PresetFiles.DirectoryOf(settings.PresetPath), options.AssumedPaths),
            Tools = options.Tools ?? tools,
            Secrets = SecretSession.Create(options.Secrets, prompts, protectors, host, cancellationToken),
            Notes = notes,
        };
    }

    /// <summary>Lecture des fichiers d'entrée du preset adaptée à cet hôte.</summary>
    /// <param name="request">Demande de construction.</param>
    /// <param name="localPresetDirectory">Dossier réel du fichier preset sur cet ordinateur.</param>
    /// <param name="assumedPaths">Dossiers supposés présents sur l'ordinateur de construction quand ils ne sont pas accessibles ici.</param>
    public HostPlanInputs CreateInputs(BuildRequest request, string localPresetDirectory, IReadOnlyList<string>? assumedPaths = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var moved = request.PresetDirectory is not null
                    && !string.Equals(Path.TrimEndingDirectorySeparator(request.PresetDirectory), Path.TrimEndingDirectorySeparator(localPresetDirectory), StringComparison.OrdinalIgnoreCase);
        return new HostPlanInputs(host, moved ? request.PresetDirectory : null, localPresetDirectory, request.SourcePath, assumedPaths);
    }

    /// <summary>
    /// Image Linux de la source, lue sans montage ni droits ; si elle n'est pas reconnue, le plan le dit. <c>--index</c> remplace en
    /// mémoire les variantes du preset.
    /// </summary>
    private void ReadLinuxImage(Preset preset, BuildRequest request, PresetSourceSettings settings, CancellationToken cancellationToken)
    {
        request.Indexes = [];
        request.LinuxImage = LinuxImages.Read(host, request.SourcePath, cancellationToken);
        if (settings.Editions.Length > 0)
        {
            preset.Linux.Image.Variants.Clear();
            preset.Linux.Image.Variants.AddRange(request.LinuxImage is { } image
                ? LinuxImages.Select(image, settings.Editions, request.SourcePath).Select(v => v.Id)
                : settings.Editions);
        }
    }

    private async Task<IReadOnlyList<WimImageInfo>> ReadImagesAsync(BuildRequest request, PlanPreparationOptions options, List<string> notes, Action<string>? progress, CancellationToken cancellationToken)
    {
        if (!options.InspectSource)
        {
            notes.Add("Éditions de la source non lues : amd64 supposé.");
            return [];
        }

        if (!host.IsWindows)
        {
            notes.Add("Éditions de la source non lues (Windows nécessaire) : amd64 supposé.");
            return [];
        }

        if (!host.Elevation.IsElevated)
        {
            notes.Add("Éditions de la source non lues (administrateur nécessaire) : amd64 supposé.");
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

    private async Task<OnlineUpdateResult> ResolveOnlineUpdatesAsync(
        Preset preset, BuildRequest request, OnlineUpdateMode? mode, Action<string>? progress, CancellationToken cancellationToken)
    {
        if (mode is not { } chosen)
        {
            return new OnlineUpdateResult { Preset = preset };
        }

        // Une ligne par étape : ni les octets reçus, ni le débit.
        string? last = null;
        var steps = progress is null ? null : new Progress(p =>
        {
            var step = p.Text.Split(" : ", 2) is [var name, _] && p.Percent is not null ? name + "…" : p.Text;
            if (step != last)
            {
                last = step;
                progress(step);
            }
        });
        return await onlineUpdates.ResolveAsync(preset, request, chosen, steps, cancellationToken).ConfigureAwait(false);
    }

    private BuildPlan Build(OnlineUpdateResult online, BuildRequest request, PresetSourceSettings settings, IToolLocator planTools, ISecretResolver secrets, PresetValidationContext context, List<string> notes)
    {
        var inputs = CreateInputs(request, PresetFiles.DirectoryOf(settings.PresetPath));
        var plan = new PlanBuilder(planTools, online.WrapInputs(inputs)).Build(online.Preset, request, secrets, context);
        if (inputs.UnverifiablePaths.Count == 0)
        {
            return plan;
        }

        // Des chemins Windows ne sont pas accessibles ici : un « fichier introuvable » serait trompeur. Le plan est
        // reconstruit sans lecture des fichiers d'entrée (contrôles et énumérations reportés à l'exécution).
        notes.Add(
            "Chemins inaccessibles ici, non vérifiés : " + string.Join(", ", inputs.UnverifiablePaths) + ".");
        return new PlanBuilder(planTools, NoPlanInputs.Instance).Build(online.Preset, request, secrets, context);
    }

    private sealed class Progress(Action<OnlineUpdateProgress> report) : IProgress<OnlineUpdateProgress>
    {
        public void Report(OnlineUpdateProgress value) => report(value);
    }
}
