using System.Reflection;
using System.Runtime.CompilerServices;
using Ntlike.App.Services.Downloads;
using Ntlike.Core.Conversion;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Linux.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Media;
using Ntlike.Core.Media.Usb;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services;

/// <summary>
/// Pont entre la session de l'interface et le moteur : construit la demande (<see cref="BuildRequest"/>) et le plan
/// d'après le preset, la source et les éditions choisies, puis l'exécute, l'exporte en script ou en donne un aperçu.
/// </summary>
/// <remarks>
/// <para>Les secrets résolus pendant la planification sont retenus avec le plan (jamais au-delà) : ils sont masqués dans
/// l'aperçu (<see cref="Render"/>), le journal et les messages de l'exécution (<see cref="ExecuteAsync"/>) et le script
/// exporté (<see cref="ExportScript"/>).</para>
/// <para>Un plan d'aperçu (<see cref="CreatePreviewPlan"/>) ne demande aucun mot de passe : les secrets « à saisir » y sont
/// remplacés par un texte neutre. Il peut être affiché ou simulé, mais ni exécuté ni exporté avec ses contenus sensibles.</para>
/// </remarks>
public sealed class BuildService
{
    /// <summary>Texte neutre qui remplace un secret « à saisir » dans un plan d'aperçu.</summary>
    public const string PreviewSecret = SecretMasker.Mask;

    private const string DefaultWorkspaceRoot = @"C:\NTLike";

    /// <summary>Origine des plans construits ici ; clé faible : rien n'est conservé après la libération du plan.</summary>
    private static readonly ConditionalWeakTable<BuildPlan, PlanOrigin> Origins = new();

    private readonly ProjectSession _session;
    private readonly AppSettings _settings;
    private readonly IToolLocator _tools;
    private readonly IProcessRunner _runner;
    private readonly IFileSystem _fileSystem;
    private readonly IDismService _dism;
    private readonly IRegistryEditor? _registry;
    private readonly ISecretResolver _secrets;
    private readonly IPlanInputs _inputs;
    private readonly LinuxPackageIndexStore? _linuxPackages;
    private readonly IServiceProvider? _services;
    private readonly IOnlineUpdateResolver? _onlineUpdates;
    private readonly IDriverPackResolver? _driverPacks;
    private readonly ILanguageFileResolver? _languageFiles;

    public BuildService(
        ProjectSession session,
        AppSettings settings,
        IToolLocator tools,
        IProcessRunner runner,
        IFileSystem fileSystem,
        IDismService dism,
        ISecretResolver secrets,
        IRegistryEditor? registry = null,
        IPlanInputs? inputs = null,
        IServiceProvider? services = null,
        IOnlineUpdateResolver? onlineUpdates = null,
        IDriverPackResolver? driverPacks = null,
        LinuxPackageIndexStore? linuxPackages = null,
        ILanguageFileResolver? languageFiles = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _dism = dism ?? throw new ArgumentNullException(nameof(dism));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        Journals = new BuildJournals(fileSystem);
        _registry = registry;
        _inputs = inputs ?? PhysicalPlanInputs.Instance;
        _linuxPackages = linuxPackages ?? services?.GetService(typeof(LinuxPackageIndexStore)) as LinuxPackageIndexStore;
        _services = services;
        _onlineUpdates = onlineUpdates ?? services?.GetService(typeof(IOnlineUpdateResolver)) as IOnlineUpdateResolver;
        _driverPacks = driverPacks ?? services?.GetService(typeof(IDriverPackResolver)) as IDriverPackResolver;
        _languageFiles = languageFiles ?? services?.GetService(typeof(ILanguageFileResolver)) as ILanguageFileResolver;
    }

    /// <summary>Outils externes utilisés par la planification, l'exécution et le script exporté.</summary>
    public IToolLocator Tools => _tools;

    /// <summary>Espace de travail des réglages.</summary>
    public WorkspaceLayout Layout =>
        new(string.IsNullOrWhiteSpace(_settings.WorkspaceRoot) ? DefaultWorkspaceRoot : _settings.WorkspaceRoot);

    /// <summary>Des mots de passe saisis pendant cette session sont gardés en mémoire pour ne pas être redemandés.</summary>
    public bool HasPromptedSecrets => _secrets is IPromptedSecretCache { HasAnswers: true };

    /// <summary>Oublie les mots de passe saisis : ils seront redemandés à la prochaine construction.</summary>
    public void ForgetPromptedSecrets() => (_secrets as IPromptedSecretCache)?.Forget();

    /// <summary>
    /// Demande de construction d'après la session : source, éditions sélectionnées (sinon l'édition courante), éditions
    /// connues, espace de travail des réglages et dossier du preset (jeton <c>{preset}</c>).
    /// </summary>
    /// <exception cref="InvalidOperationException">Aucune source n'est choisie.</exception>
    public BuildRequest CreateRequest(DateTimeOffset? timestamp = null)
    {
        var source = _session.SourcePath;
        if (string.IsNullOrWhiteSpace(source))
        {
            throw new InvalidOperationException("Choisissez d'abord une source (ISO, dossier de support ou fichier WIM/ESD).");
        }

        var indexes = _session.SelectedIndexes.Count > 0
            ? _session.SelectedIndexes.Distinct().Order().ToList()
            : _session.SelectedEdition is { } edition ? [edition.Index] : [];

        return new BuildRequest
        {
            SourcePath = source,
            WorkspaceRoot = Layout.Root,
            Indexes = indexes,
            KnownImages = _session.Editions.ToList(),
            LinuxImage = _session.LinuxImage,
            PresetDirectory = _session.PresetPath is { Length: > 0 } presetPath ? WinPath.GetDirectoryName(presetPath) : null,
            PresetFile = string.IsNullOrEmpty(_session.PresetPath) ? null : _session.PresetPath,
            Timestamp = timestamp,
        };
    }

    /// <summary>
    /// Construit le plan à exécuter (pur : aucune modification du système). Les secrets « à saisir » sont demandés
    /// maintenant, sur le thread appelant.
    /// </summary>
    /// <param name="request">Demande ; null = <see cref="CreateRequest"/>.</param>
    /// <param name="validationContext">Contexte de validation ; null = catalogues intégrés et édition cible de la demande.</param>
    public BuildPlan CreatePlan(BuildRequest? request = null, PresetValidationContext? validationContext = null) =>
        Build(_session.Preset, request ?? CreateRequest(), validationContext, _secrets, isPreview: false);

    /// <summary>
    /// Construit le plan d'aperçu : comme <see cref="CreatePlan"/>, sans rien demander (les secrets « à saisir » valent
    /// <see cref="PreviewSecret"/>). À utiliser pour la validation, l'aperçu et la simulation.
    /// </summary>
    public BuildPlan CreatePreviewPlan(BuildRequest? request = null, PresetValidationContext? validationContext = null) =>
        Build(_session.Preset, request ?? CreateRequest(), validationContext, new PreviewSecretResolver(_secrets), isPreview: true);

    /// <summary>
    /// Construit un plan hors du thread de l'interface (les fichiers du preset sont lus, parfois sur le réseau), à partir
    /// d'une copie du preset : l'utilisateur peut continuer à le modifier. Pour un plan à exécuter, les secrets « à saisir »
    /// sont demandés sur le contexte appelant (thread de l'interface) avant la construction, et les mises à jour en ligne
    /// (<c>updates.online</c>) et les packs de pilotes sont cherchés et téléchargés ; un aperçu les nomme seulement, sans réseau.
    /// </summary>
    /// <param name="request">Demande ; null = <see cref="CreateRequest"/>.</param>
    /// <param name="preview">Plan d'aperçu (rien n'est demandé).</param>
    /// <param name="cancellationToken">Abandonne l'attente du résultat.</param>
    /// <param name="isResuming">Plan d'une construction à reprendre, à la date de celle-ci.</param>
    /// <exception cref="InvalidOperationException">Aucune source n'est choisie.</exception>
    /// <exception cref="OperationCanceledException">Annulation, ou saisie d'un secret annulée par l'utilisateur.</exception>
    public Task<BuildPlan> CreatePlanAsync(BuildRequest? request = null, bool preview = false, CancellationToken cancellationToken = default, bool isResuming = false) =>
        CreatePlanAsync(_session.Preset, request ?? CreateRequest(), preview, answers: null, isResuming, cancellationToken);

    /// <summary>Plan à exécuter d'un autre preset que celui de la session.</summary>
    /// <param name="preset">Preset, copié.</param>
    /// <param name="request">Demande.</param>
    /// <param name="answers">Secrets « à saisir » déjà donnés (<see cref="FindPromptedSecretsAsync"/>).</param>
    /// <param name="cancellationToken">Annulation.</param>
    public Task<BuildPlan> CreatePlanAsync(Preset preset, BuildRequest request, IReadOnlyDictionary<(string Purpose, string? Label), string> answers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(answers);
        return CreatePlanAsync(preset, request, preview: false, answers, isResuming: false, cancellationToken);
    }

    /// <summary>Secrets « à saisir » que demandera la construction, sans rien demander ni télécharger.</summary>
    public async Task<IReadOnlyList<(string Purpose, string? Label)>> FindPromptedSecretsAsync(Preset preset, BuildRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(request);
        var completed = await CompleteAsync(Snapshot(preset), request, OnlineUpdateMode.Offline, cancellationToken);
        var probe = new PreviewSecretResolver(_secrets);
        await Task.Run(() => Build(completed, request, probe, isPreview: true), cancellationToken);
        return probe.Prompted.Select(p => (p.Purpose, p.Secret.Data)).ToList();
    }

    private async Task<BuildPlan> CreatePlanAsync(
        Preset source, BuildRequest effective, bool preview, IReadOnlyDictionary<(string Purpose, string? Label), string>? answers, bool isResuming, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var preset = Snapshot(source);

        // Premier passage sans saisie : c'est l'aperçu, et il révèle les secrets à demander.
        // Une reprise garde les fichiers de la construction arrêtée : le plan doit rester le même.
        var online = await CompleteAsync(preset, effective, preview ? OnlineUpdateMode.Offline : isResuming ? OnlineUpdateMode.Resume : OnlineUpdateMode.Download, cancellationToken);
        var probe = new PreviewSecretResolver(_secrets);
        var plan = await Task.Run(() => Build(online, effective, probe, isPreview: true), cancellationToken);
        if (preview)
        {
            // Les questions du script sont affichées avec le plan : préparées ici, hors du fil de l'interface.
            await Task.Run(() => OriginOf(plan)?.Script?.Value, cancellationToken);
            return plan;
        }

        var prompted = probe.Prompted;
        if (prompted.Count == 0)
        {
            // Rien à saisir : les valeurs du premier passage sont les bonnes.
            Origins.AddOrUpdate(plan, OriginOf(plan)! with { IsPreview = false });
            return plan;
        }

        var given = new Dictionary<(string Purpose, string? Label), string>();
        foreach (var (secret, purpose) in prompted)
        {
            if (answers?.TryGetValue((purpose, secret.Data), out var known) == true)
            {
                given[(purpose, secret.Data)] = known;
                continue;
            }

            var answer = _secrets.Resolve(secret, purpose);
            if (string.IsNullOrEmpty(answer))
            {
                throw new OperationCanceledException($"Saisie annulée : {secret.Data ?? purpose}.");
            }

            given[(purpose, secret.Data)] = answer;
        }

        var resolver = new AnsweredSecretResolver(_secrets, given);
        return await Task.Run(() => Build(online, effective, resolver, isPreview: false), cancellationToken);
    }

    /// <summary>
    /// Télécharge les mises à jour en ligne (<c>updates.online</c>) et les packs de pilotes du preset : les plans suivants, aperçus
    /// compris, les contiennent. Sans effet si le preset n'en demande pas.
    /// </summary>
    /// <exception cref="InvalidOperationException">Aucune source n'est choisie.</exception>
    public Task DownloadOnlineUpdatesAsync(CancellationToken cancellationToken = default) =>
        CompleteAsync(Snapshot(_session.Preset), CreateRequest(), OnlineUpdateMode.Download, cancellationToken);

    /// <summary>Packs de pilotes d'un preset, pour une opération qui ne construit pas l'image ; sans service, le preset tel quel.</summary>
    public Task<DriverPackResult> ResolveDriverPacksAsync(Preset preset, BuildRequest request, OnlineUpdateMode mode, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return _driverPacks is null || !DriverPackResolver.IsRequested(preset)
            ? Task.FromResult(new DriverPackResult { Preset = preset })
            : DownloadAsync(mode, p => _driverPacks.ResolveAsync(preset, request, mode, p, cancellationToken), cancellationToken);
    }

    private async Task<Completed> CompleteAsync(Preset preset, BuildRequest request, OnlineUpdateMode mode, CancellationToken cancellationToken)
    {
        var updates = await ResolveOnlineUpdatesAsync(preset, request, mode, cancellationToken);
        var packs = await ResolveDriverPacksAsync(updates.Preset, request, mode, cancellationToken);
        return new Completed(updates, packs, await ResolveLanguageFilesAsync(packs.Preset, request, mode, cancellationToken));
    }

    private Task<IReadOnlyList<ValidationIssue>> ResolveLanguageFilesAsync(Preset preset, BuildRequest request, OnlineUpdateMode mode, CancellationToken cancellationToken) =>
        _languageFiles is null || mode != OnlineUpdateMode.Download || !LanguageFileResolver.IsRequested(preset)
            ? Task.FromResult<IReadOnlyList<ValidationIssue>>([])
            : DownloadAsync(mode, p => _languageFiles.ResolveAsync(preset, request, _inputs, mode, p, cancellationToken), cancellationToken);

    /// <summary>Exécute une préparation hors du thread de l'interface ; un téléchargement montre son avancement et garde le poste éveillé.</summary>
    private async Task<T> DownloadAsync<T>(OnlineUpdateMode mode, Func<IProgress<OnlineUpdateProgress>?, Task<T>> work, CancellationToken cancellationToken)
    {
        var busy = mode == OnlineUpdateMode.Download ? _services?.GetService(typeof(BusyService)) as BusyService : null;
        var progress = busy is null ? null : new BusyProgress(busy);
        using var awake = busy is null ? null : (_services?.GetService(typeof(ISleepBlocker)) as ISleepBlocker)?.Begin();
        return await Task.Run(() => work(progress), cancellationToken);
    }

    private async Task<OnlineUpdateResult> ResolveOnlineUpdatesAsync(Preset preset, BuildRequest request, OnlineUpdateMode mode, CancellationToken cancellationToken)
    {
        if (_onlineUpdates is null || preset.Updates?.Online is not { Enabled: true })
        {
            return new OnlineUpdateResult { Preset = preset };
        }

        var result = await DownloadAsync(mode, p => _onlineUpdates.ResolveAsync(preset, request, mode, p, cancellationToken), cancellationToken);
        if (mode == OnlineUpdateMode.Download && result.Updates.Count > 0 && _services?.GetService(typeof(ActivityLog)) is ActivityLog log)
        {
            log.Success($"Mises à jour en ligne : {string.Join(", ", result.Updates.Select(u => u.Display))}.");
        }

        return result;
    }

    private BuildPlan Build(Completed completed, BuildRequest request, ISecretResolver secrets, bool isPreview)
    {
        var (updates, packs, languages) = completed;
        var plan = Build(packs.Preset, request, null, secrets, isPreview, packs.WrapInputs(updates.WrapInputs(_inputs)));
        plan.Issues.InsertRange(0, [.. updates.Issues, .. packs.Issues, .. languages]);
        return plan;
    }

    /// <summary>Preset complété : mises à jour en ligne, puis packs de pilotes ; remarques sur les langues téléchargées.</summary>
    private sealed record Completed(OnlineUpdateResult Updates, DriverPackResult Packs, IReadOnlyList<ValidationIssue> Languages);

    private sealed class BusyProgress(BusyService busy) : IProgress<OnlineUpdateProgress>
    {
        public void Report(OnlineUpdateProgress value) => busy.Report(value.Percent, value.Text);
    }

    /// <summary>
    /// Plan autonome « Créer une ISO à partir d'un dossier de support » (options ISO du preset courant, aucun secret).
    /// </summary>
    /// <param name="mediaFolder">Dossier de support (racine d'une ISO extraite), modifié sur place si les fichiers de
    /// démarrage 2023 doivent être mis en place.</param>
    /// <param name="isoOutputPath">ISO à créer ; null = chemin du preset, sinon <c>{output}\&lt;preset&gt;.iso</c>.</param>
    public Task<BuildPlan> CreateIsoPlanAsync(string mediaFolder, string? isoOutputPath = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaFolder);
        var preset = Snapshot(_session.Preset);
        var images = _session.Editions.ToList();
        var root = Layout.Root;
        return Task.Run(() => MediaPlanner.BuildIsoPlan(preset, mediaFolder, isoOutputPath, root, _tools, _inputs, images), cancellationToken);
    }

    /// <summary>Plan « clé USB amorçable » ; la source est lue hors du thread de l'interface.</summary>
    public Task<BuildPlan> CreateUsbPlanAsync(UsbKeyRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => UsbKeyPlanner.BuildPlan(request, _tools, _inputs), cancellationToken);
    }

    /// <summary>Plan d'une conversion (fichiers d'image, sans preset) ; ses contrôles lisent le disque hors du thread de l'interface.</summary>
    public Task<BuildPlan> CreateConversionPlanAsync(ConversionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => ConversionPlanner.BuildPlan(request, _tools, _inputs), cancellationToken);
    }

    /// <summary>Fichiers d'une autre image que cette conversion peut remplacer.</summary>
    public IReadOnlyList<string> FindForeignParts(ConversionRequest request) => ConversionPlanner.FindForeignParts(request, _inputs);

    /// <summary>
    /// Image d'installation que produira le plan (chemin, format, renumérotation des éditions), calculée sans effet de
    /// bord ; null sans source.
    /// </summary>
    public FinalInstallImage? DescribeFinalInstallImage() =>
        CreateContext() is { } context ? ImagePlanner.DescribeFinalInstallImage(context) : null;

    /// <summary>Chemin de l'ISO que produira le plan (jetons développés) ou raison pour laquelle il n'est pas utilisable.</summary>
    public IsoOutputResolution ResolveIsoOutput() =>
        IsoOutputPath.Resolve(CreateContext() ?? CreateContext(new BuildRequest { SourcePath = Layout.MediaDirectory, WorkspaceRoot = Layout.Root }));

    /// <summary>
    /// Exécute un plan (ou le simule si <see cref="ExecutionOptions.WhatIf"/>). Les secrets résolus pour ce plan sont
    /// masqués dans le journal, les messages et les notifications, en plus de ceux des options.
    /// </summary>
    /// <exception cref="InvalidOperationException">Plan d'aperçu exécuté sans <see cref="ExecutionOptions.WhatIf"/>.</exception>
    public Task<ExecutionResult> ExecuteAsync(
        BuildPlan plan,
        ExecutionOptions? options = null,
        IExecutionObserver? observer = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        options ??= new ExecutionOptions();
        if (IsPreview(plan) && !options.WhatIf)
        {
            throw new InvalidOperationException("Ce plan est un aperçu (secrets non saisis) : reconstruisez-le avant de l'exécuter.");
        }

        var effective = With(
            options,
            (nameof(ExecutionOptions.SensitiveValues), MergeSecrets(plan, options.SensitiveValues)),
            (nameof(ExecutionOptions.LockFile), options.LockFile ?? ExecutionOptions.MachineLockFile),
            (nameof(ExecutionOptions.Processors), options.Processors ?? _settings.Processors),
            (nameof(ExecutionOptions.Journal), options.Journal ?? (options.WhatIf || options.Resume is not null || plan.Contents is null ? null : CreateJournal(plan, options.StartAtStepId))));
        return CreateExecutor().ExecuteAsync(plan, effective, observer, cancellationToken);
    }

    /// <summary>À une étape choisie, la construction de ce plan continue dans son journal.</summary>
    private BuildJournal CreateJournal(BuildPlan plan, string? startAt) => string.IsNullOrWhiteSpace(startAt)
        ? BuildJournal.For(plan, GetMasker(plan))
        : BuildJournal.StartingAt(plan, startAt, JournalOf(plan), GetMasker(plan));

    private BuildJournal? JournalOf(BuildPlan plan) => plan.Identity is { } identity ? Journals.Read(plan.Layout.Root, identity.Id) : null;

    /// <summary>Fichiers remplacés depuis que les étapes d'avant <paramref name="startAt"/> les ont lus.</summary>
    public IReadOnlyList<ReplacedFile> ReplacedBefore(BuildPlan plan, string startAt) => BuildJournal.ReplacedBefore(plan, startAt, JournalOf(plan), _fileSystem);

    /// <summary>Constructions de l'espace de travail.</summary>
    public BuildJournals Journals { get; }

    /// <summary>Compare une construction arrêtée à un plan refait et à l'état de l'ordinateur ; ne modifie rien.</summary>
    public Task<BuildResume> AnalyzeResumeAsync(BuildJournal journal, BuildPlan plan, CancellationToken cancellationToken = default) =>
        BuildResume.AnalyzeAsync(journal, plan, _fileSystem, _dism, _tools, GetMasker(plan), cancellationToken);

    /// <summary>Abandonne une construction interrompue : images démontées sans enregistrer, fichiers temporaires effacés.</summary>
    public Task<ExecutionResult> AbandonAsync(BuildJournal journal, CancellationToken cancellationToken = default) =>
        Journals.AbandonAsync(journal, CreateExecutor(), _tools, new ExecutionOptions { LockFile = ExecutionOptions.MachineLockFile }, observer: null, cancellationToken);

    private PlanExecutor CreateExecutor() => new(_runner, _fileSystem, _dism, _tools, _registry, _services);

    /// <summary>
    /// Script Windows PowerShell 5.1 autonome équivalent au plan : mêmes outils que l'exécution (dism.exe du système ou de
    /// l'ADK) sauf <see cref="ScriptExportOptions.Tools"/> explicite, secrets résolus masqués dans les textes du script.
    /// </summary>
    /// <exception cref="InvalidOperationException">Contenus sensibles demandés pour un plan d'aperçu.</exception>
    public string ExportScript(BuildPlan plan, ScriptExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.System == PresetSystem.Linux
            ? new BashScriptExporter().Export(ForScript(plan, out var secrets), secrets: secrets)
            : new PowerShellScriptExporter().Export(plan, CompleteOptions(plan, options));
    }

    /// <summary>Écrit le script dans un fichier (UTF-8 avec BOM, requis par Windows PowerShell 5.1), dossier créé au besoin.</summary>
    /// <inheritdoc cref="ExportScript"/>
    public void ExportScriptToFile(BuildPlan plan, string path, ScriptExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (IsWslScript(plan, path))
        {
            File.WriteAllText(path, WslScriptExporter.Export(ForScript(plan, out var secrets), Path.GetFileName(path), secrets), WslScriptExporter.FileEncoding);
            return;
        }

        if (plan.System == PresetSystem.Linux)
        {
            File.WriteAllText(path, new BashScriptExporter().Export(ForScript(plan, out var secrets), Path.GetFileName(path), secrets), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return;
        }

        new PowerShellScriptExporter().ExportToFile(plan, path, CompleteOptions(plan, options));
    }

    /// <summary>Ligne de commande qui lance le script exporté de ce plan.</summary>
    /// <param name="plan">Plan exporté.</param>
    /// <param name="path">Fichier du script.</param>
    /// <param name="secrets">Dossier des contenus sensibles écrits à côté, ou null.</param>
    public string ScriptCommand(BuildPlan plan, string path, string? secrets)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return IsWslScript(plan, path) ? WslScriptExporter.Command(path, secrets)
            : plan.System == PresetSystem.Linux
            ? (_services?.GetService(typeof(LinuxSessions)) as LinuxSessions)?.Host.ScriptCommand(path, secrets) ?? "bash " + LinuxShell.Quote(path)
            : "powershell.exe -NoProfile -ExecutionPolicy Bypass -File " + CommandLine.QuoteAlways(path)
                + (secrets is null ? string.Empty : " -SensitiveContentDirectory " + CommandLine.QuoteAlways(secrets))
                + (plan.HasErrors ? " -AllowPlanErrors" : string.Empty);
    }

    /// <summary>Script PowerShell d'un plan Linux, qui le construit dans WSL.</summary>
    private static bool IsWslScript(BuildPlan plan, string path) =>
        plan.System == PresetSystem.Linux && path.EndsWith(WslScriptExporter.FileExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Plan à exporter en script Linux : d'un aperçu, celui où chaque secret est une question du script ; un plan aux secrets saisis reste
    /// tel quel, et sert avec leurs fichiers.
    /// </summary>
    private static BuildPlan ForScript(BuildPlan plan, out DeferredSecretResolver? secrets)
    {
        secrets = null;
        if (OriginOf(plan) is not { IsPreview: true, Script: { } script })
        {
            return plan;
        }

        BashScriptExporter.Compare(plan, script.Value.Plan);
        secrets = script.Value.Secrets;
        return script.Value.Plan;
    }

    /// <summary>Fichiers sensibles que le script exporté (sans leur contenu) demandera à son lancement.</summary>
    public static IReadOnlyList<SensitiveContentParameter> GetSensitiveParameters(BuildPlan plan)
    {
        if (plan is not { System: PresetSystem.Linux })
        {
            return PowerShellScriptExporter.GetSensitiveParameters(plan);
        }

        if (OriginOf(plan) is { IsPreview: true, Script: { } script })
        {
            try
            {
                return [.. BashScriptExporter.Questions(script.Value.Plan, script.Value.Secrets).Select(q => new SensitiveContentParameter(q.Name, string.Empty, 0, q.Label, q.Name, false))];
            }
            catch (NotSupportedException)
            {
                // L'export le dira ; les secrets restent à choisir dans un dossier.
            }
        }

        return [.. BashScriptExporter.Secrets(plan).Keys.Select(name => new SensitiveContentParameter(name, string.Empty, 0, name, name, false))];
    }

    /// <summary>
    /// Écrit les contenus sensibles attendus par le paramètre <c>-SensitiveContentDirectory</c> du script. <b>Les mots de
    /// passe y sont en clair</b> : à ne faire que sur un choix explicite de l'utilisateur, averti.
    /// </summary>
    /// <returns>Chemins des fichiers écrits.</returns>
    /// <exception cref="InvalidOperationException">Plan d'aperçu : ses secrets ne sont pas les vrais.</exception>
    public static IReadOnlyList<string> WriteSensitiveContentFiles(BuildPlan plan, string directory)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ThrowIfPreview(plan);
        return plan.System == PresetSystem.Linux
            ? BashScriptExporter.WriteSecrets(plan, directory)
            : PowerShellScriptExporter.WriteSensitiveContentFiles(plan, directory);
    }

    /// <summary>Aperçu texte du plan ; les secrets résolus pour ce plan sont masqués.</summary>
    public static string Render(BuildPlan plan, bool includeCommands = true)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return PlanTextRenderer.Render(plan, includeCommands, GetMasker(plan));
    }

    /// <summary>Masqueur à utiliser pour tout texte tiré du plan (titres, actions, commandes).</summary>
    public static SecretMasker GetMasker(BuildPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return OriginOf(plan) is { Secrets.Values: { Count: > 0 } values } ? new SecretMasker(values) : SecretMasker.Default;
    }

    /// <summary>Vrai si le plan est un aperçu dont les secrets « à saisir » n'ont pas été demandés.</summary>
    public static bool IsPreview(BuildPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return OriginOf(plan) is { IsPreview: true };
    }

    private static PlanOrigin? OriginOf(BuildPlan plan) => Origins.TryGetValue(plan, out var origin) ? origin : null;

    private static void ThrowIfPreview(BuildPlan plan)
    {
        if (IsPreview(plan))
        {
            throw new InvalidOperationException("Ce plan est un aperçu (secrets non saisis) : ses contenus sensibles ne peuvent pas être exportés.");
        }
    }

    private static IReadOnlyList<string> MergeSecrets(BuildPlan plan, IReadOnlyList<string>? values) =>
        (values ?? []).Concat(OriginOf(plan)?.Secrets.Values ?? []).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Copie indépendante du preset (aller-retour par le format de fichier).</summary>
    private static Preset Snapshot(Preset preset) => PresetSerializer.Load(PresetSerializer.Save(preset)).Preset;

    /// <summary>
    /// Copie des options avec des valeurs remplacées. Par réflexion, pour ne perdre aucune option que le moteur
    /// ajouterait : ces classes n'ont que des propriétés <c>init</c> et pas de copie intégrée.
    /// </summary>
    private static T With<T>(T source, params (string Name, object? Value)[] changes)
        where T : class, new()
    {
        var copy = new T();
        foreach (var property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property is { CanRead: true, CanWrite: true })
            {
                var change = Array.FindIndex(changes, c => c.Name == property.Name);
                property.SetValue(copy, change >= 0 ? changes[change].Value : property.GetValue(source));
            }
        }

        return copy;
    }

    private BuildPlan Build(Preset preset, BuildRequest request, PresetValidationContext? validationContext, ISecretResolver secrets, bool isPreview, IPlanInputs? inputs = null)
    {
        var recorder = new RecordingSecretResolver(secrets);
        request.LinuxPackages ??= request.LinuxImage is { } image ? _linuxPackages?.Find(image, preset) : null;
        var context = validationContext ?? PresetValidationContexts.FromCatalogs(request);
        var plan = new PlanBuilder(_tools, inputs ?? _inputs).Build(preset, request, recorder, context);
        var script = !isPreview || plan.System != PresetSystem.Linux ? null : new Lazy<(BuildPlan, DeferredSecretResolver)>(() =>
        {
            var deferred = new DeferredSecretResolver();
            return (new PlanBuilder(_tools, inputs ?? _inputs).Build(preset, request, deferred, context), deferred);
        });
        Origins.AddOrUpdate(plan, new PlanOrigin(recorder, isPreview, script));
        return plan;
    }

    /// <summary>Contexte neuf pour la source de la session, ou null sans source.</summary>
    internal PlanContext? CreateContext() =>
        string.IsNullOrWhiteSpace(_session.SourcePath) ? null : CreateContext(CreateRequest());

    /// <summary>
    /// Contexte neuf pour interroger les planificateurs sans construire de plan : aucun secret n'y est résolu et aucun
    /// fichier n'y est lu.
    /// </summary>
    internal PlanContext CreateContext(BuildRequest request) =>
        new(_session.Preset, request, new WorkspaceLayout(request.WorkspaceRoot), SecretResolver.Basic, _tools);

    private ScriptExportOptions CompleteOptions(BuildPlan plan, ScriptExportOptions? options)
    {
        options ??= new ScriptExportOptions();
        if (options.IncludeSensitiveContent)
        {
            ThrowIfPreview(plan);
        }

        return With(
            options,
            (nameof(ScriptExportOptions.Tools), options.Tools ?? _tools),
            (nameof(ScriptExportOptions.SensitiveValues), MergeSecrets(plan, options.SensitiveValues)));
    }

    /// <param name="Secrets">Valeurs résolues pendant la planification.</param>
    /// <param name="IsPreview">Les secrets « à saisir » ont été remplacés par <see cref="PreviewSecret"/>.</param>
    /// <param name="Script">Même plan pour un script Linux, où chaque secret est une question ; null pour un autre plan.</param>
    private sealed record PlanOrigin(RecordingSecretResolver Secrets, bool IsPreview, Lazy<(BuildPlan Plan, DeferredSecretResolver Secrets)>? Script = null);

    /// <summary>Résolveur d'aperçu : ne demande rien et note les secrets « à saisir » rencontrés.</summary>
    private sealed class PreviewSecretResolver(ISecretResolver inner) : ISecretResolver
    {
        private readonly List<(SecretValue Secret, string Purpose)> _prompted = new();

        public IReadOnlyList<(SecretValue Secret, string Purpose)> Prompted => _prompted;

        public string? Resolve(SecretValue? secret, string purpose)
        {
            if (secret is not { Storage: SecretStorage.Prompt })
            {
                return inner.Resolve(secret, purpose);
            }

            if (!_prompted.Any(p => p.Purpose == purpose && p.Secret.Data == secret.Data))
            {
                _prompted.Add((secret, purpose));
            }

            return PreviewSecret;
        }

        public bool IsPlaceholder(string value) => value == PreviewSecret || inner.IsPlaceholder(value);
    }

    /// <summary>Résolveur d'un plan à exécuter : réponses déjà saisies, sans nouvelle question depuis un autre thread.</summary>
    private sealed class AnsweredSecretResolver(ISecretResolver inner, IReadOnlyDictionary<(string Purpose, string? Label), string> answers)
        : ISecretResolver
    {
        public string? Resolve(SecretValue? secret, string purpose)
        {
            if (secret is not { Storage: SecretStorage.Prompt })
            {
                return inner.Resolve(secret, purpose);
            }

            return answers.TryGetValue((purpose, secret.Data), out var answer)
                ? answer
                : throw new SecretResolutionException($"{purpose} : saisie non effectuée, relancez la construction.");
        }
    }
}

/// <summary>Mots de passe saisis pendant la session, gardés en mémoire pour ne pas être redemandés à chaque construction.</summary>
public interface IPromptedSecretCache
{
    bool HasAnswers { get; }

    /// <summary>Oublie les réponses : chaque secret sera redemandé.</summary>
    void Forget();
}

/// <summary>Résolution des secrets pour l'interface : protecteurs disponibles et saisie masquée via <see cref="IDialogService"/>.</summary>
public static class UiSecretResolver
{
    public static ISecretResolver Create(IEnumerable<ISecretProtector> protectors, IDialogService dialogs)
    {
        ArgumentNullException.ThrowIfNull(protectors);
        ArgumentNullException.ThrowIfNull(dialogs);
        return new InteractiveSecretResolver(new SecretResolver(protectors.Where(p => p.IsAvailable)), dialogs);
    }

    /// <summary>
    /// Saisie des secrets « à demander ». Contrairement au cache de <see cref="SecretResolver"/>, une saisie annulée ou vide
    /// n'est pas retenue (le secret est redemandé) et les réponses peuvent être oubliées après une faute de frappe.
    /// </summary>
    private sealed class InteractiveSecretResolver(ISecretResolver stored, IDialogService dialogs) : ISecretResolver, IPromptedSecretCache
    {
        private readonly Dictionary<(string Purpose, string? Label), string> _answers = new();
        private readonly object _sync = new();

        public bool HasAnswers
        {
            get
            {
                lock (_sync)
                {
                    return _answers.Count > 0;
                }
            }
        }

        public void Forget()
        {
            lock (_sync)
            {
                _answers.Clear();
            }
        }

        public string? Resolve(SecretValue? secret, string purpose)
        {
            if (secret is not { Storage: SecretStorage.Prompt })
            {
                return stored.Resolve(secret, purpose);
            }

            var key = (purpose, secret.Data);
            lock (_sync)
            {
                if (_answers.TryGetValue(key, out var known))
                {
                    return known;
                }
            }

            var answer = dialogs.PromptSecret("Secret requis", string.IsNullOrWhiteSpace(secret.Data) ? purpose : secret.Data);
            if (!string.IsNullOrEmpty(answer))
            {
                lock (_sync)
                {
                    _answers[key] = answer;
                }
            }

            return answer;
        }
    }
}
