using Ntlike.Cli.Commands.Image;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Linux.Packages;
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

    /// <summary>Plan d'un script Linux sans secrets : une marque à la place de chacun ; null pour les autres commandes.</summary>
    public BuildPlan? Script { get; init; }

    /// <summary>Résolveur qui a fait <see cref="Script"/>.</summary>
    public DeferredSecretResolver? Deferred { get; init; }

    /// <summary>Problèmes de chargement du preset, puis de validation et de planification (réunis dans <see cref="BuildPlan.Issues"/>).</summary>
    public IReadOnlyList<ValidationIssue> Issues => Plan.Issues;

    public bool HasErrors => Plan.HasErrors;

    /// <summary>Masqueur des secrets, qui écrit les chemins comme cet ordinateur.</summary>
    public SecretMasker Masker => field ??= Secrets.CreateMasker().WithLocalPaths(Plan, Request.SourcePath, Request.PresetDirectory);
}

/// <summary>
/// Contexte de planification sans plan complet : fichier de réponses seul, artefacts de déploiement seuls. Sans source, les
/// emplacements sont ceux d'une construction à partir d'une ISO dans l'espace de travail.
/// </summary>
internal sealed class PreparedContext
{
    public required PresetLoadResult Loaded { get; init; }

    /// <summary>Preset chargé ; la commande peut l'adapter en mémoire (le fichier n'est jamais modifié).</summary>
    public Preset Preset => Packs?.Preset ?? Loaded.Preset;

    /// <summary>Packs de pilotes ajoutés par <see cref="PlanPreparer.ResolveDriverPacksAsync"/>.</summary>
    public DriverPackResult? Packs { get; set; }

    public required BuildRequest Request { get; init; }

    public required HostPlanInputs Inputs { get; init; }

    /// <summary>Entrées du plan, avec les packs de pilotes à venir.</summary>
    public IPlanInputs PlanInputs => Packs?.WrapInputs(Inputs) ?? Inputs;

    public required IToolLocator Tools { get; init; }

    public required SecretSession Secrets { get; init; }

    /// <summary>Remarques sur la préparation.</summary>
    public required List<string> Notes { get; init; }

    /// <summary>Masqueur des secrets, qui écrit les chemins comme cet ordinateur.</summary>
    public SecretMasker CreateMasker() => Secrets.CreateMasker().WithLocalPaths(Request.WorkspaceRoot, Request.SourcePath, Request.PresetDirectory);

    /// <summary>Contexte des planificateurs du moteur.</summary>
    /// <param name="secrets">Résolveur ; celui de <see cref="Secrets"/> par défaut.</param>
    public PlanContext CreatePlanContext(ISecretResolver? secrets = null) =>
        new(Preset, Request, new WorkspaceLayout(Request.WorkspaceRoot), secrets ?? Secrets.Resolver, Tools, PlanInputs);
}

/// <summary>Options de préparation d'un plan.</summary>
/// <param name="Secrets">Traitement des secrets.</param>
/// <param name="InspectSource">Lit les éditions de la source avec DISM (Windows élevé).</param>
/// <param name="RequireInspection">Une lecture impossible est une erreur (construction) au lieu d'une remarque (aperçu).</param>
internal sealed record PlanPreparationOptions(SecretMode Secrets, bool InspectSource, bool RequireInspection)
{
    /// <summary>Le plan devient un script, peut-être pour un autre ordinateur.</summary>
    public bool ForScript { get; init; }

    /// <summary>Outils inscrits dans le plan ; null = ceux de cet ordinateur.</summary>
    public IToolLocator? Tools { get; init; }

    /// <summary>Dossiers de l'ordinateur de construction supposés présents quand ils ne sont pas accessibles ici.</summary>
    public IReadOnlyList<string> AssumedPaths { get; init; } = [];

    /// <summary>Mises à jour en ligne (<c>updates.online</c>) : sans réseau, cherchées, ou téléchargées ; null = ignorées.</summary>
    public OnlineUpdateMode? OnlineUpdates { get; init; } = OnlineUpdateMode.Offline;

    /// <summary>Packs de pilotes (<c>drivers.packs</c>, modèles de FOG) et langues (<c>languages.download</c>) : sans réseau, cherchés, ou téléchargés.</summary>
    public OnlineUpdateMode DriverPacks { get; init; } = OnlineUpdateMode.Offline;

    /// <summary>Windows installé à modifier à la place d'une image.</summary>
    public InstalledRequest? Installed { get; init; }

    /// <summary>Construction que le plan continue ; null = une nouvelle.</summary>
    public BuildJournal? Continued { get; init; }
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
    IOnlineUpdateResolver onlineUpdates,
    IDriverPackResolver driverPacks,
    ILanguageFileResolver languageFiles,
    LinuxPackageIndexStore packages)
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
        if (!options.ForScript)
        {
            PresetSecrets.UseEnvironment(loaded.Preset, host.GetEnvironmentVariable);
        }

        var notes = new List<string>();
        var request = settings.ToRequest();
        request.WorkspaceRoot = HostPaths.Workspace(settings.Workspace, loaded.Preset, host.IsWindows);
        request.Timestamp = host.Now;
        options.Continued?.Continue(request);
        request.BuildsOnWindows = options.ForScript ? null : HostPaths.ReadsWindowsPaths(host.IsWindows);
        if (options.Installed is { } installed)
        {
            (request.Installed, request.Indexes, request.KnownImages) = (installed, [1], [installed.Windows.ToImageInfo()]);
        }
        else if (loaded.Preset.System == PresetSystem.Linux)
        {
            ReadLinuxImage(loaded.Preset, request, settings, cancellationToken);
        }
        else
        {
            ImageArguments.ToIndexes(settings.Editions);
            RefuseLinuxImage(settings, request, cancellationToken);
            request.KnownImages = (await ReadImagesAsync(request, options, notes, progress, cancellationToken).ConfigureAwait(false)).ToList();
        }

        var secrets = SecretSession.Create(options.Secrets, prompts, protectors, host, cancellationToken);
        var context = PresetValidationContexts.FromCatalogs(request);
        var online = await ResolveOnlineUpdatesAsync(loaded.Preset, request, options.OnlineUpdates, progress, cancellationToken).ConfigureAwait(false);
        var packs = await driverPacks.ResolveAsync(online.Preset, request, options.DriverPacks, Steps(progress), cancellationToken).ConfigureAwait(false);
        var languages = await languageFiles.ResolveAsync(
            packs.Preset, request, CreateInputs(request, PresetFiles.DirectoryOf(settings.PresetPath)), options.DriverPacks, Steps(progress), cancellationToken).ConfigureAwait(false);
        var plan = Build(packs.Preset, i => packs.WrapInputs(online.WrapInputs(i)), request, settings, options.Tools ?? tools, secrets.Resolver, context, notes);
        plan.Issues.InsertRange(0, [.. loaded.Issues, .. online.Issues, .. packs.Issues, .. languages]);
        secrets.ReportFailures(plan.Issues);
        cancellationToken.ThrowIfCancellationRequested();
        BuildPlan? script = null;
        DeferredSecretResolver? deferred = null;
        if (options is { ForScript: true, Secrets: SecretMode.Placeholder } && plan.System == PresetSystem.Linux)
        {
            // Les problèmes viennent du plan ordinaire ; celui du script a une marque à la place de chaque secret.
            deferred = new DeferredSecretResolver();
            script = Build(packs.Preset, i => packs.WrapInputs(online.WrapInputs(i)), request, settings, options.Tools ?? tools, deferred, context, []);
        }

        return new PreparedPlan
        {
            PresetPath = settings.PresetPath,
            Loaded = loaded,
            Request = request,
            Plan = plan,
            Secrets = secrets,
            Notes = notes,
            Script = script,
            Deferred = deferred,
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
        PresetSecrets.UseEnvironment(loaded.Preset, host.GetEnvironmentVariable);
        var notes = new List<string>();
        var request = settings.ToRequest();
        request.WorkspaceRoot = HostPaths.Workspace(settings.Workspace, loaded.Preset, host.IsWindows);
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
            RefuseLinuxImage(settings, request, cancellationToken);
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

    /// <summary>Cherche ou télécharge les packs de pilotes d'un preset déjà adapté par sa commande.</summary>
    public async Task ResolveDriverPacksAsync(PreparedContext prepared, OnlineUpdateMode mode, Action<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        prepared.Packs = await driverPacks.ResolveAsync(prepared.Preset, prepared.Request, mode, Steps(progress), cancellationToken).ConfigureAwait(false);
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

        request.LinuxPackages = request.LinuxImage is { } known ? packages.Find(known, preset) : null;
    }

    /// <summary>Reconnue sans Windows ni droits, avant une lecture par DISM qui, ici, peut être impossible.</summary>
    private void RefuseLinuxImage(PresetSourceSettings settings, BuildRequest request, CancellationToken cancellationToken)
    {
        if (settings.Source is { Length: > 0 } source)
        {
            LinuxImages.Refuse(
                host, request.SourcePath, $"Preset adapté : ntlike preset new --source {CommandLine.Quote(source)} -o <FICHIER>", cancellationToken, "Image Linux avec un preset Windows.");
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

        return await onlineUpdates.ResolveAsync(preset, request, chosen, Steps(progress), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Une ligne par étape : ni les octets reçus, ni le débit.</summary>
    private static Progress? Steps(Action<string>? progress)
    {
        string? last = null;
        return progress is null ? null : new Progress(p =>
        {
            var step = p.Text.Split(" : ", 2) is [var name, _] && p.Percent is not null ? name + "…" : p.Text;
            if (step != last)
            {
                last = step;
                progress(step);
            }
        });
    }

    private BuildPlan Build(Preset preset, Func<IPlanInputs, IPlanInputs> wrap, BuildRequest request, PresetSourceSettings settings, IToolLocator planTools, ISecretResolver secrets, PresetValidationContext context, List<string> notes)
    {
        var inputs = CreateInputs(request, PresetFiles.DirectoryOf(settings.PresetPath));
        var plan = new PlanBuilder(planTools, wrap(inputs)).Build(preset, request, secrets, context);
        if (inputs.UnverifiablePaths.Count == 0)
        {
            return plan;
        }

        // Des chemins Windows ne sont pas accessibles ici : un « fichier introuvable » serait trompeur. Le plan est
        // reconstruit sans lecture des fichiers d'entrée (contrôles et énumérations reportés à l'exécution).
        notes.Add(
            "Chemins inaccessibles ici, non vérifiés : " + string.Join(", ", inputs.UnverifiablePaths) + ".");
        return new PlanBuilder(planTools, NoPlanInputs.Instance).Build(preset, request, secrets, context);
    }

    private sealed class Progress(Action<OnlineUpdateProgress> report) : IProgress<OnlineUpdateProgress>
    {
        public void Report(OnlineUpdateProgress value) => report(value);
    }
}
