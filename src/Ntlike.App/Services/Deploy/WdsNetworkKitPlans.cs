using System.Globalization;
using Ntlike.App.Services.Source;
using Ntlike.Core.Deployment;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Deploy;

/// <summary>Part du plan à établir seule.</summary>
public enum WdsKitPart
{
    /// <summary>Scripts et fichiers de réponses WDS.</summary>
    WdsScripts,

    /// <summary>Scripts WDS, puis leur exécution.</summary>
    WdsImport,

    /// <summary>Fichiers du partage du kit réseau, sans image Windows ni WinPE.</summary>
    KitFiles,

    /// <summary>Kit réseau complet : partage, image, WinPE, ISO et publication.</summary>
    Kit,
}

/// <summary>Demande de génération hors construction.</summary>
/// <param name="Part">Part du plan.</param>
public sealed record WdsKitRequest(WdsKitPart Part)
{
    /// <summary>Image <c>.wim</c> à utiliser à la place de celle de la dernière construction ; null = image produite.</summary>
    public string? ImageFile { get; init; }

    /// <summary>Index de l'édition dans <see cref="ImageFile"/>.</summary>
    public int ImageIndex { get; init; } = 1;

    /// <summary>Script à exécuter seul (nom de fichier), pour <see cref="WdsKitPart.WdsImport"/> ; null = tous.</summary>
    public string? OnlyScript { get; init; }

    /// <summary>Aperçu : aucun secret n'est demandé ni lu.</summary>
    public bool Preview { get; init; }
}

/// <summary>Part du plan prête à être exécutée ou exportée.</summary>
/// <param name="Plan">Étapes conservées, dans l'ordre du plan complet.</param>
/// <param name="Root">Dossier des fichiers (<c>{output}\WDS</c> ou <c>{output}\NetworkKit</c>).</param>
/// <param name="Issues">Avertissements et remarques de cette seule part.</param>
/// <param name="Notes">Ce qui manquera au résultat, une phrase par point.</param>
/// <param name="Secrets">Secrets résolus, à masquer.</param>
public sealed record WdsKitPlan(
    BuildPlan Plan,
    string Root,
    IReadOnlyList<ValidationIssue> Issues,
    IReadOnlyList<string> Notes,
    IReadOnlyList<string> Secrets)
{
    /// <summary>Textes écrits, dans l'ordre.</summary>
    public IEnumerable<WriteTextFileAction> Files => Plan.Steps.SelectMany(s => s.Actions).OfType<WriteTextFileAction>().Where(f => WinPath.IsUnder(f.Path, Root));
}

/// <summary>
/// Scripts WDS et kit réseau sans construction complète. Le plan entier est établi à partir d'une copie du preset (fichiers
/// identiques à ceux d'une construction), puis seules les étapes demandées sont gardées.
/// </summary>
/// <remarks>
/// Un premier passage donne une valeur fictive à chaque secret : seuls ceux qui figurent dans les étapes gardées sont ensuite lus,
/// déchiffrés ou demandés. À appeler depuis le fil de l'interface, où ont lieu les saisies.
/// </remarks>
public sealed class WdsNetworkKitPlans
{
    private const string KitScope = "kit#";

    private readonly ProjectSession _session;
    private readonly BuildService _build;
    private readonly IPlanInputs _inputs;
    private readonly ISecretResolver _secrets;
    private readonly IFileSystem _files;

    public WdsNetworkKitPlans(ProjectSession session, BuildService build, IPlanInputs inputs, ISecretResolver secrets, IFileSystem files)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _build = build ?? throw new ArgumentNullException(nameof(build));
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _files = files ?? throw new ArgumentNullException(nameof(files));
    }

    /// <summary><c>{output}\WDS</c>.</summary>
    public string WdsDirectory => DeploymentLayout.WdsDirectory(_build.Layout);

    /// <summary><c>{output}\NetworkKit</c>.</summary>
    public string KitDirectory => DeploymentLayout.NetworkKitDirectory(_build.Layout);

    /// <summary><c>{output}\NetworkKit\Share</c>.</summary>
    public string KitShareDirectory => DeploymentLayout.NetworkKitShareDirectory(_build.Layout);

    /// <summary>Image d'installation que produit une construction du projet.</summary>
    public FinalInstallImage DescribeImage() => ImagePlanner.DescribeFinalInstallImage(Context(_session.Preset, CreateRequest(), PlaceholderSecrets.Discard));

    /// <summary>Établit la part demandée.</summary>
    /// <exception cref="SourceOperationException">Réglage invalide : rien ne peut être généré.</exception>
    /// <exception cref="OperationCanceledException">Annulation.</exception>
    /// <returns>Part prête, ou null si la saisie d'un mot de passe a été refusée.</returns>
    public async Task<WdsKitPlan?> PrepareAsync(WdsKitRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var preset = Snapshot(_session.Preset, request);
        var build = CreateRequest();
        var media = _session.MediaRoot;
        var placeholders = new PlaceholderSecrets();
        var plan = await Task.Run(() => Select(preset, build, media, placeholders, request), cancellationToken);
        if (request.Preview)
        {
            foreach (var actions in plan.Plan.Steps.Select(s => s.Actions))
            {
                for (var i = 0; i < actions.Count; i++)
                {
                    if (actions[i] is WriteTextFileAction text)
                    {
                        actions[i] = text with { Content = placeholders.Mask(text.Content) };
                    }
                }
            }

            return plan;
        }

        var used = placeholders.FindUsed(plan.Plan.Steps);
        if (used.Count > 0)
        {
            var answers = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, secret, purpose) in used)
            {
                if (Resolve(secret, purpose) is not { } answer)
                {
                    return null;
                }

                answers[key] = answer;
            }

            placeholders.Answer(answers);
            plan = await Task.Run(() => Select(preset, build, media, placeholders, request), cancellationToken);
            plan = plan with { Secrets = [.. answers.Values.Distinct()] };
            if (placeholders.FindUsed(plan.Plan.Steps).Count > 0)
            {
                throw new SourceOperationException("Un mot de passe n'a pas pu être lu.");
            }
        }

        return plan;
    }

    /// <summary>Exécute la part préparée ; l'avancement et la sortie sont rapportés étape par étape.</summary>
    /// <exception cref="SourceOperationException">Une étape a échoué.</exception>
    public async Task ExecuteAsync(WdsKitPlan plan, IProgress<SourceProgress> progress, Action<string>? output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(progress);
        var observer = new Observer(progress, output);
        var result = await _build
            .ExecuteAsync(plan.Plan, new ExecutionOptions { SensitiveValues = plan.Secrets }, observer, cancellationToken)
            .ConfigureAwait(false);
        if (result.Cancelled)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        if (!result.Success)
        {
            var failed = result.Steps.FirstOrDefault(s => s.Outcome == StepOutcome.Failed);
            throw new SourceOperationException(failed is null ? result.Error ?? "Exécution interrompue." : $"Échec : {failed.Title}.", failed?.Error);
        }
    }

    /// <summary>
    /// Écrit les fichiers de la part préparée dans un dossier choisi, sans outil ni droit particulier. Les chemins de l'espace de
    /// travail écrits dans les scripts sont remplacés par ceux du dossier.
    /// </summary>
    /// <returns>Nombre de fichiers écrits.</returns>
    public int Export(WdsKitPlan plan, string folder)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        var target = WinPath.TrimTrailingSeparator(folder.Trim());
        var count = 0;
        _files.CreateDirectory(target);
        foreach (var action in plan.Plan.Steps.SelectMany(s => s.Actions))
        {
            switch (action)
            {
                case CreateDirectoryAction create when WinPath.IsUnder(create.Path, plan.Root):
                    _files.CreateDirectory(Local(create.Path));
                    break;
                case WriteTextFileAction text when WinPath.IsUnder(text.Path, plan.Root):
                    var path = Local(text.Path);
                    _files.CreateDirectory(WinPath.GetDirectoryName(path) ?? target);
                    _files.WriteAllText(path, Relocate(text, plan.Root, target), text.Encoding);
                    count++;
                    break;
                case CopyAction copy when WinPath.IsUnder(copy.Destination, plan.Root) && !copy.Recurse && _files.FileExists(copy.Source):
                    _files.Copy(copy.Source, Local(copy.Destination), recurse: false, overwrite: true);
                    count++;
                    break;
            }
        }

        return count;

        string Local(string path)
        {
            var relative = WinPath.TrimTrailingSeparator(WinPath.Normalize(path))[plan.Root.Length..].TrimStart(WinPath.Separator);
            return relative.Length == 0 ? target : WinPath.Combine(target, relative);
        }
    }

    /// <summary>Texte d'un fichier avec les chemins du dossier d'export ; dans un script PowerShell, ils sont entre apostrophes.</summary>
    internal static string Relocate(WriteTextFileAction text, string root, string target) => text.Content.Replace(
        root,
        text.Path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ? IsoScripts.Literal(target)[1..^1] : target,
        StringComparison.OrdinalIgnoreCase);

    private static Preset Snapshot(Preset preset, WdsKitRequest request)
    {
        var copy = PresetSerializer.Load(PresetSerializer.Save(preset)).Preset;
        if (request.Part is WdsKitPart.WdsScripts or WdsKitPart.WdsImport)
        {
            copy.Deployment.Wds.Enabled = true;
            copy.Deployment.Wds.RunImport = request.Part == WdsKitPart.WdsImport;
        }
        else
        {
            var kit = copy.Deployment.Network;
            kit.Enabled = true;
            if (request.Part == WdsKitPart.KitFiles)
            {
                kit.PublishToShare = false;
            }
        }

        return copy;
    }

    private WdsKitPlan Select(Preset preset, BuildRequest build, string? media, PlaceholderSecrets secrets, WdsKitRequest request)
    {
        var isWds = request.Part is WdsKitPart.WdsScripts or WdsKitPart.WdsImport;
        var root = isWds ? WdsDirectory : KitDirectory;
        var context = Context(preset, build, secrets);
        _ = DeploymentPlanner.CreateArtifacts(context).Count();
        var prefix = isWds ? "NTL-WDS-" : "NTL-NET-";
        var issues = context.Issues.Where(i => i.Code.StartsWith(prefix, StringComparison.Ordinal)).Distinct().ToList();
        if (issues.Find(i => i.Severity == IssueSeverity.Error) is { } error)
        {
            throw new SourceOperationException(error.Message, error.Detail);
        }

        var full = Build(preset, build, secrets);
        var steps = full.Steps.Where(s => IsWanted(s, request)).ToList();
        if (request.Part == WdsKitPart.Kit && steps.Exists(NeedsMissingMedia))
        {
            steps.RemoveAll(IsKitStep);
            if (media is not null && _files.FileExists(WinPath.Combine(media, "sources", "boot.wim")))
            {
                steps = WithMedia(steps, preset, build, media, secrets, request);
            }
        }

        var notes = new List<string>();
        steps = steps.Select(s => Adapt(s, context, request, notes)).OfType<PlanStep>().ToList();
        if (steps.Count == 0)
        {
            throw new SourceOperationException(isWds ? "Aucun script WDS à générer." : "Aucun fichier de kit à générer.");
        }

        if (request.Part == WdsKitPart.Kit && !steps.Exists(IsKitStep))
        {
            notes.Add(preset.Deployment.Network.KitImageSource == NetworkKitImageSource.None
                ? "WinPE non construit : sa source est « Aucune »."
                : "WinPE non construit : ni ADK, ni boot.wim.");
        }

        return new WdsKitPlan(
            new BuildPlan
            {
                Title = isWds ? "WDS" : "Kit réseau",
                PresetName = full.PresetName,
                PresetFile = full.PresetFile,
                CreatedAt = full.CreatedAt,
                Layout = full.Layout,
                Steps = steps,
            },
            root,
            issues,
            notes,
            []);
    }

    /// <summary>
    /// WinPE tiré du support ouvert dans l'application, quand le plan compte sur celui qu'une construction aurait copié dans
    /// l'espace de travail.
    /// </summary>
    private List<PlanStep> WithMedia(List<PlanStep> steps, Preset preset, BuildRequest build, string media, PlaceholderSecrets secrets, WdsKitRequest request)
    {
        var direct = new BuildRequest
        {
            SourcePath = media,
            SourceKind = SourceKind.MediaFolder,
            CopySourceToWorkspace = false,
            WorkspaceRoot = build.WorkspaceRoot,
            Indexes = build.Indexes,
            KnownImages = build.KnownImages,
            PresetDirectory = build.PresetDirectory,
            PresetFile = build.PresetFile,
            Timestamp = build.Timestamp,
        };
        var kit = Build(preset, direct, secrets).Steps.Where(s => IsWanted(s, request) && IsKitStep(s)).ToList();
        var readme = steps.FindIndex(s => HasName(s, "net-readme"));
        steps.InsertRange(readme < 0 ? steps.Count : readme, kit);
        return steps;
    }

    /// <summary>Remplace l'image produite par celle qui a été choisie, et retire ce qui dépend d'une image absente.</summary>
    private PlanStep? Adapt(PlanStep step, PlanContext context, WdsKitRequest request, List<string> notes)
    {
        if (HasName(step, "net-stage-image"))
        {
            var produced = ImagePlanner.DescribeFinalInstallImage(context).Path;
            if (request.ImageFile is null && !_files.FileExists(produced))
            {
                notes.Add("Image Windows non copiée : aucune n'est construite.");
                return null;
            }

            if (request.ImageFile is { } chosen)
            {
                var destination = WinPath.Combine(KitShareDirectory, DeploymentLayout.ShareImageRelativePath(context.Preset.Deployment.Network));
                return With(step, [new CopyAction(chosen, destination) { Description = "Copie de l'image Windows dans le partage" }]);
            }

            return step;
        }

        if (HasName(step, "wds-scripts"))
        {
            return AdaptScripts(step, context, request, notes);
        }

        if (HasName(step, "wds-run") && request.ImageFile is { } image && step.Actions.OfType<PowerShellAction>().FirstOrDefault() is { } run
            && run.Script.Contains(DeploymentLayout.WdsInstallImageScriptFileName, StringComparison.OrdinalIgnoreCase))
        {
            var arguments = string.Create(CultureInfo.InvariantCulture, $" -ImagePath {IsoScripts.Literal(image)} -SourceIndex {request.ImageIndex}");
            return With(step, [run with { Script = run.Script.TrimEnd() + arguments + "\r\n" }]);
        }

        return step;
    }

    /// <summary>
    /// Écriture des scripts WDS. L'export en <c>.wim</c> d'une image .esd ou .swm n'est gardé que s'il sert et que l'image existe.
    /// </summary>
    private PlanStep AdaptScripts(PlanStep step, PlanContext context, WdsKitRequest request, List<string> notes)
    {
        if (request is { Preview: false, ImageFile: null } && context.Preset.Deployment.Wds.ImportInstallImage
            && request.OnlyScript is null or DeploymentLayout.WdsInstallImageScriptFileName)
        {
            var produced = ImagePlanner.DescribeFinalInstallImage(context).Path;
            if (_files.FileExists(produced))
            {
                return step;
            }

            if (request.Part == WdsKitPart.WdsImport)
            {
                throw new SourceOperationException("Image Windows à importer introuvable.", produced);
            }

            notes.Add("Aucune image Windows construite.");
        }

        return With(step, step.Actions.Where(a => a is not (DeletePathAction or RunProcessAction)));
    }

    private static PlanStep With(PlanStep step, IEnumerable<PlanAction> actions) => new()
    {
        Id = step.Id,
        Title = step.Title,
        Phase = step.Phase,
        TargetLabel = step.TargetLabel,
        Actions = actions.ToList(),
        Finally = step.Finally,
        OpensScope = step.OpensScope,
        ClosesScope = step.ClosesScope,
        Commits = step.Commits,
        OnFailure = step.OnFailure,
        IsLongRunning = step.IsLongRunning,
    };

    private static bool IsWanted(PlanStep step, WdsKitRequest request) => request.Part switch
    {
        WdsKitPart.WdsScripts => HasName(step, "wds-scripts"),
        WdsKitPart.WdsImport => HasName(step, "wds-scripts")
            || (HasName(step, "wds-run") && (request.OnlyScript is null || step.Title.EndsWith(request.OnlyScript, StringComparison.OrdinalIgnoreCase))),
        WdsKitPart.KitFiles => HasName(step, "net-share") || HasName(step, "net-winpe-files") || HasName(step, "net-readme"),
        _ => IsKitStep(step) || step.Id.StartsWith("global:net-", StringComparison.Ordinal),
    };

    /// <summary>Le WinPE viendrait du support qu'une construction copie dans l'espace de travail, et il n'y est pas.</summary>
    private bool NeedsMissingMedia(PlanStep step) => IsKitStep(step) && step.Actions
        .OfType<CopyAction>()
        .Any(c => WinPath.IsUnder(c.Source, _build.Layout.MediaDirectory) && !_files.FileExists(c.Source) && !_files.DirectoryExists(c.Source));

    private static bool IsKitStep(PlanStep step) => step.Id.StartsWith(KitScope, StringComparison.Ordinal);

    private static bool HasName(PlanStep step, string name) => step.Id.StartsWith($"global:{name}:", StringComparison.Ordinal);

    private BuildPlan Build(Preset preset, BuildRequest request, ISecretResolver secrets) =>
        new PlanBuilder(_build.Tools, _inputs).Build(preset, request, secrets, PresetValidationContexts.FromCatalogs(request));

    private PlanContext Context(Preset preset, BuildRequest request, ISecretResolver secrets) =>
        new(preset, request, _build.Layout, secrets, _build.Tools, _inputs);

    /// <summary>Demande d'après la session ; sans source, l'image est celle qu'une construction laisse dans l'espace de travail.</summary>
    private BuildRequest CreateRequest()
    {
        if (!string.IsNullOrWhiteSpace(_session.SourcePath))
        {
            return _build.CreateRequest();
        }

        var path = _session.PresetPath;
        return new BuildRequest
        {
            SourcePath = _build.Layout.MediaDirectory,
            SourceKind = SourceKind.MediaFolder,
            WorkspaceRoot = _build.Layout.Root,
            PresetDirectory = string.IsNullOrEmpty(path) ? null : WinPath.GetDirectoryName(path),
            PresetFile = string.IsNullOrEmpty(path) ? null : path,
        };
    }

    /// <summary>Valeur d'un secret, ou null si la saisie a été annulée.</summary>
    private string? Resolve(SecretValue secret, string purpose)
    {
        try
        {
            return _secrets.Resolve(secret, purpose) is { Length: > 0 } value ? value : null;
        }
        catch (SecretResolutionException ex)
        {
            throw new SourceOperationException("Mot de passe illisible.", ex.Message, ex);
        }
    }

    /// <summary>Avancement d'une exécution : l'étape en cours, puis ce que le programme affiche.</summary>
    private sealed class Observer(IProgress<SourceProgress> progress, Action<string>? output) : IExecutionObserver
    {
        private string _title = string.Empty;

        public void StepStarted(PlanStep step, int stepNumber, int stepCount)
        {
            _title = step.Title;
            progress.Report(new SourceProgress(_title));
        }

        public void ActionStarted(PlanStep step, PlanAction action)
        {
        }

        public void Output(string line) => output?.Invoke(line);

        public void Progress(double percent) => progress.Report(new SourceProgress(_title, percent));

        public void Warning(string message) => output?.Invoke(message);

        public void StepCompleted(PlanStep step, StepResult result)
        {
        }
    }

    /// <summary>
    /// Donne à chaque secret une valeur fictive distincte, puis sa vraie valeur une fois répondue. Celles qui ne servent pas aux
    /// étapes gardées restent fictives.
    /// </summary>
    private sealed class PlaceholderSecrets : ISecretResolver
    {
        private readonly Dictionary<string, (string Text, SecretValue Secret, string Purpose)> _known = new(StringComparer.Ordinal);
        private IReadOnlyDictionary<string, string> _answers = new Dictionary<string, string>();

        /// <summary>Pour un contexte dont les textes ne servent pas.</summary>
        public static PlaceholderSecrets Discard => new();

        public string? Resolve(SecretValue? secret, string purpose)
        {
            if (secret is null || secret.IsEmpty)
            {
                return null;
            }

            var key = string.Join('\u001f', secret.Storage, secret.Protector, secret.Data, purpose);
            if (_answers.TryGetValue(key, out var answer))
            {
                return answer;
            }

            if (!_known.TryGetValue(key, out var known))
            {
                // Largeur fixe : aucune valeur fictive n'en contient une autre.
                known = ("Secret-non-resolu-" + (_known.Count + 1).ToString("D4", CultureInfo.InvariantCulture), secret, purpose);
                _known.Add(key, known);
            }

            return known.Text;
        }

        /// <summary>Texte à montrer : ni valeur fictive, ni son codage.</summary>
        public string Mask(string text) => _known.Values
            .SelectMany(k => Forms(k.Text))
            .Aggregate(text, (current, form) => current.Replace(form, SecretMasker.Mask, StringComparison.Ordinal));

        public void Answer(IReadOnlyDictionary<string, string> answers) => _answers = answers;

        /// <summary>Secrets dont la valeur fictive figure dans les étapes, en clair ou codée pour un fichier de réponses.</summary>
        public IReadOnlyList<(string Key, SecretValue Secret, string Purpose)> FindUsed(IEnumerable<PlanStep> steps)
        {
            var texts = steps.SelectMany(s => s.Actions).SelectMany(Texts).ToList();
            return _known
                .Where(k => !_answers.ContainsKey(k.Key))
                .Where(k => Forms(k.Value.Text).Any(form => texts.Exists(t => t.Contains(form, StringComparison.Ordinal))))
                .Select(k => (k.Key, k.Value.Secret, k.Value.Purpose))
                .ToList();
        }

        private static IEnumerable<string> Forms(string value) =>
            [value, UnattendPassword.Encode(value), UnattendPassword.Encode(value, UnattendPasswordKind.AdministratorPassword)];

        private static IEnumerable<string> Texts(PlanAction action) => action switch
        {
            WriteTextFileAction file => [file.Content],
            PowerShellAction script => [script.Script],
            RunProcessAction process => [process.Arguments],
            _ => [],
        };
    }
}
