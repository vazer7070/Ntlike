using System.Collections.Concurrent;
using System.Globalization;
using Ntlike.Core.Components;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Downloads.Updates;

/// <summary>Ce que la préparation peut faire.</summary>
public enum OnlineUpdateMode
{
    /// <summary>Aucun accès au réseau : dernières réponses du catalogue et derniers fichiers, sans relire ceux déjà contrôlés (aperçu).</summary>
    Offline,

    /// <summary>Comme <see cref="Offline"/>, avant de s'en servir : le contenu des fichiers est relu, et aucun ne peut manquer (reprise).</summary>
    Resume,

    /// <summary>Cherche dans le catalogue, sans rien télécharger (simulation).</summary>
    Search,

    /// <summary>Cherche et télécharge ce qui manque (construction).</summary>
    Download,
}

/// <summary>Avancement de la préparation.</summary>
/// <param name="Text">Étape en cours, en une phrase.</param>
/// <param name="Percent">Avancement (0 à 100) ; null s'il n'est pas connu.</param>
public sealed record OnlineUpdateProgress(string Text, double? Percent = null);

/// <summary>Mise à jour retenue pour la construction.</summary>
/// <param name="Kind">Type.</param>
/// <param name="Kb">Numéro KB.</param>
/// <param name="Title">Titre d'origine.</param>
/// <param name="Size">Taille annoncée, si elle est connue.</param>
/// <param name="Paths">Fichiers, présents ou à venir.</param>
/// <param name="IsPresent">Tous les fichiers sont là.</param>
public sealed record OnlineUpdate(UpdateKind Kind, int? Kb, string Title, long? Size, IReadOnlyList<string> Paths, bool IsPresent)
{
    /// <summary>« KB5072033 (mise à jour cumulative) ».</summary>
    public string Display => (Kb is { } kb ? $"KB{kb}" : Title) + $" ({UpdateClassifier.KindLabel(Kind)})";
}

/// <summary>Preset complété pour une construction.</summary>
public sealed class OnlineUpdateResult
{
    /// <summary>Preset à planifier : l'original si rien n'est ajouté, sinon une copie complétée.</summary>
    public required Preset Preset { get; init; }

    /// <summary>Mises à jour ajoutées.</summary>
    public IReadOnlyList<OnlineUpdate> Updates { get; init; } = [];

    /// <summary>Problèmes à joindre à ceux du plan.</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; init; } = [];

    /// <summary>Entrées du plan, où les fichiers à venir sont vus comme présents.</summary>
    public IPlanInputs WrapInputs(IPlanInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return Updates.Count == 0 || !inputs.IsAvailable ? inputs : new OnlinePlanInputs(inputs, Updates.SelectMany(u => u.Paths));
    }
}

/// <summary>Complète un preset avec les dernières mises à jour, avant la planification.</summary>
public interface IOnlineUpdateResolver
{
    /// <summary>Applique <c>updates.online</c> ; sans effet s'il n'est pas activé. Le preset reçu n'est pas modifié.</summary>
    /// <exception cref="OperationCanceledException">Annulation ; ce qui est reçu est gardé.</exception>
    Task<OnlineUpdateResult> ResolveAsync(
        Preset preset, BuildRequest request, OnlineUpdateMode mode, IProgress<OnlineUpdateProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IOnlineUpdateResolver"/>
public sealed class OnlineUpdateResolver(IUpdateCatalog catalog, FileDownloader downloader) : IOnlineUpdateResolver
{
    private const string EnabledPath = "updates.online.enabled";
    private const string KindsPath = "updates.online.kinds";

    /// <summary>Contrôles faits depuis le lancement : les aperçus se suivent, et une cumulative pèse plusieurs gigaoctets.</summary>
    private readonly ConcurrentDictionary<UpdateFileCheck, bool> _checks = new();

    private const string WithoutThem = "Pour construire sans elles, désactivez « À chaque construction » (updates.online.enabled).";

    /// <inheritdoc />
    public async Task<OnlineUpdateResult> ResolveAsync(
        Preset preset, BuildRequest request, OnlineUpdateMode mode, IProgress<OnlineUpdateProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(request);
        if (preset.Updates?.Online is not { Enabled: true } online)
        {
            return new OnlineUpdateResult { Preset = preset };
        }

        var issues = new List<ValidationIssue>();
        if (FindTarget(request, issues) is not { } target || Root(online, request) is not { } root)
        {
            return new OnlineUpdateResult { Preset = preset, Issues = issues };
        }

        if (mode == OnlineUpdateMode.Download)
        {
            WorkspaceFolders.Prepare(root, request.WorkspaceRoot);
        }

        var kinds = UsefulKinds(preset, request, online, target, issues);
        var store = UpdateStore.For(root, target);
        var run = new Run(preset, PresetUpdateFiles.Read(preset.Updates.Packages, p => Locate(preset, request, p), cancellationToken), target, online, store, mode, progress);
        if (kinds.Count > 0)
        {
            await ResolveAsync(run, kinds, cancellationToken).ConfigureAwait(false);
        }

        Report(run, issues);
        return new OnlineUpdateResult { Preset = run.Updates.Count == 0 ? run.Preset : Complete(run), Updates = run.Updates, Issues = issues };
    }

    /// <summary>Racine des mises à jour d'un preset : dossier choisi, sinon celui de l'espace de travail ; null si le chemin est incorrect.</summary>
    public static string? Root(OnlineUpdateOptions? online, BuildRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(online?.Folder))
        {
            return UpdateStore.DefaultRoot(request.WorkspaceRoot);
        }

        var layout = new WorkspaceLayout(request.WorkspaceRoot);
        var preset = string.IsNullOrWhiteSpace(request.PresetDirectory) ? request.WorkspaceRoot : request.PresetDirectory;
        var folder = online.Folder.Trim()
            .Replace("{workspace}", request.WorkspaceRoot, StringComparison.OrdinalIgnoreCase)
            .Replace("{temp}", layout.TempDirectory, StringComparison.OrdinalIgnoreCase)
            .Replace("{output}", layout.OutputDirectory, StringComparison.OrdinalIgnoreCase)
            .Replace("{preset}", preset, StringComparison.OrdinalIgnoreCase);
        if (folder.IndexOfAny(['"', '<', '>', '|', '?', '*', '{', '}']) >= 0 || folder.Any(char.IsControl))
        {
            // Déjà signalé par le contrôle du preset.
            return null;
        }

        return Path.IsPathRooted(folder) || WinPath.IsRooted(folder) ? folder : UpdateStore.Join(request.WorkspaceRoot, folder);
    }

    /// <summary>Chemin complet d'un paquet ; null s'il ne peut pas être lu avant la construction (image montée, support et fichiers temporaires).</summary>
    private static string? Locate(Preset preset, BuildRequest request, string path)
    {
        if (path.Contains("{mount}", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var layout = new WorkspaceLayout(request.WorkspaceRoot);
        var full = PlanningSupport.ExpandPath(new PlanContext(preset, request, layout, SecretResolver.Basic), path, out _);
        return full is null || new[] { layout.MediaDirectory, layout.MountDirectory, layout.TempDirectory }.Any(d => WinPath.IsUnder(full, d)) ? null : full;
    }

    private static UpdateTarget? FindTarget(BuildRequest request, List<ValidationIssue> issues)
    {
        var editions = request.KnownImages.Where(i => request.Indexes.Count == 0 || request.Indexes.Contains(i.Index)).ToList();
        var targets = editions.Select(UpdateTarget.From).OfType<UpdateTarget>().ToList();
        if (targets.Count == 0)
        {
            var build = editions.FirstOrDefault()?.Build;
            issues.Add(new ValidationIssue(
                IssueSeverity.Warning,
                UpdateIssueCodes.OnlineUnknownVersion,
                build is null ? "Version de Windows de la source inconnue : mises à jour en ligne non cherchées." : $"Windows build {build} inconnu : mises à jour en ligne non cherchées.")
            {
                Path = EnabledPath,
                Detail = build is null ? "Les éditions de la source n'ont pas été lues." : "Cherchez-les par texte ou par numéro KB, puis ajoutez-les aux paquets.",
            });
            return null;
        }

        // Des versions servies par les mêmes mises à jour (24H2 et 25H2) ne font qu'un groupe ; la plus récente le nomme.
        var target = targets.MaxBy(t => t.Release.Build)!;
        var unknown = editions.Where(i => UpdateTarget.From(i) is null).ToList();
        if (targets.DistinctBy(t => (UpdateAdvisor.ServicedAs(t.Release), t.Architecture)).Count() > 1
            || unknown.Any(i => i.Architecture != target.Architecture && (i.Architecture != ImageArchitecture.Unknown || WindowsReleases.Find(i.Build, i.IsServer) is not null)))
        {
            issues.Add(new ValidationIssue(
                IssueSeverity.Error, UpdateIssueCodes.OnlineSeveralVersions, "Éditions de versions ou d'architectures différentes : mises à jour en ligne non cherchées.")
            {
                Path = EnabledPath,
                Detail = "Construisez chaque groupe séparément. " + string.Join(", ", editions.Select(i =>
                    $"Index {i.Index} ({UpdateTarget.From(i)?.Name ?? "version ou architecture inconnue"})")),
            });
            return null;
        }

        if (unknown.Count > 0)
        {
            issues.Add(new ValidationIssue(
                IssueSeverity.Warning,
                UpdateIssueCodes.OnlineUnknownVersion,
                Shorten($"Version de Windows inconnue, mises à jour de {target.Name} utilisées : {Join(unknown.Select(i => $"index {i.Index}"))}."))
            {
                Path = EnabledPath,
                Detail = Join(unknown.Select(i => $"Index {i.Index} : build {i.Build?.ToString(CultureInfo.InvariantCulture) ?? "non lu"}")),
            });
        }

        // L'édition la moins à jour décide.
        return target with
        {
            Revision = targets.Any(t => t.Revision is null) ? null : targets.Min(t => t.Revision),
            Date = targets.Any(t => t.Date is null) ? null : targets.Min(t => t.Date),
        };
    }

    private static List<UpdateKind> UsefulKinds(Preset preset, BuildRequest request, OnlineUpdateOptions online, UpdateTarget target, List<ValidationIssue> issues)
    {
        var kept = new List<UpdateKind>();
        var skipped = new List<UpdateKind>();
        foreach (var kind in UpdateAdvisor.Kinds.Where(k => online.Kinds?.Contains(k) == true && UpdateAdvisor.Exists(k, target.Release)))
        {
            var noMedia = kind == UpdateKind.SetupDynamicUpdate && request.ResolveSourceKind() is SourceKind.Wim or SourceKind.Esd or SourceKind.Swm;
            (noMedia || UpdateAdvisor.Targets(kind, preset.BootImage) == ImageTargets.None ? skipped : kept).Add(kind);
        }

        if (skipped.Count > 0)
        {
            issues.Add(new ValidationIssue(IssueSeverity.Info, UpdateIssueCodes.OnlineKindSkipped, "Non cherché en ligne : " + Labels(skipped) + ".")
            {
                Path = KindsPath,
                Detail = "Safe OS demande le traitement de WinRE (bootImage.serviceWinRE) ; le programme d'installation, une ISO ou un dossier de support.",
            });
        }

        return kept;
    }

    private async Task ResolveAsync(Run run, List<UpdateKind> kinds, CancellationToken cancellationToken)
    {
        var advisor = new UpdateAdvisor(catalog);
        IReadOnlyList<UpdateAdvice> advices = [];
        if (!run.IsOffline)
        {
            advices = await advisor.AdviseAsync(
                run.Target,
                kinds,
                run.Online.IncludePreviews,
                CatalogRead.Normal,
                run.Progress is null ? null : new Forward(kind => run.Progress.Report(new OnlineUpdateProgress($"Recherche : {UpdateClassifier.KindLabel(kind)}…"))),
                cancellationToken).ConfigureAwait(false);
            if (run.Mode == OnlineUpdateMode.Download)
            {
                run.Store.Remember(run.Target, run.Online.IncludePreviews, advices);
            }
        }

        // Catalogue injoignable : ses dernières réponses disent encore ce qui manque à l'image et ce qu'elle a déjà.
        var isOffline = run.IsOffline;
        var last = isOffline || advices.Any(a => a.State == UpdateAdviceState.Failed)
            ? await advisor.RecallAsync(run.Target, kinds, run.Online.IncludePreviews, run.Store.ReadAnswers(), cancellationToken).ConfigureAwait(false)
            : [];
        if (isOffline)
        {
            advices = last;
        }

        foreach (var fresh in advices)
        {
            var recalled = isOffline ? fresh : fresh.State == UpdateAdviceState.Failed ? last.FirstOrDefault(a => a.Kind == fresh.Kind && a.State != UpdateAdviceState.Failed) : null;
            var advice = recalled ?? fresh;
            var read = recalled is null ? CatalogRead.Normal : CatalogRead.CacheOnly;
            var failures = run.LastUsed.Count + run.Missing.Count;
            GiveKind(run, advice);
            switch (advice.State)
            {
                case UpdateAdviceState.Included:
                    run.Included.Add(Name(advice));
                    break;
                case UpdateAdviceState.NotFound:
                    run.NotFound.Add(advice);
                    break;
                case UpdateAdviceState.Failed:
                    await UseLastFilesAsync(run, advice.Kind, advice.Error!, cancellationToken).ConfigureAwait(false);
                    break;
                default:
                    if (advice.NeedsVerification)
                    {
                        run.Unverified.Add(Name(advice));
                    }

                    await AddAsync(run, advice, read, fresh.Error, cancellationToken).ConfigureAwait(false);
                    break;
            }

            if (!isOffline && recalled is not null && failures == run.LastUsed.Count + run.Missing.Count)
            {
                run.Error ??= fresh.Error;
                run.AnsweredAt = run.AnsweredAt is { } known && known <= recalled.ReadAt ? known : recalled.ReadAt;
            }
        }
    }

    /// <param name="run">Préparation en cours.</param>
    /// <param name="advice">Mise à jour à ajouter.</param>
    /// <param name="read">Origine acceptée pour ses fichiers.</param>
    /// <param name="unreachable">Échec du catalogue, quand le conseil vient d'une réponse gardée.</param>
    /// <param name="cancellationToken">Annulation.</param>
    private async Task AddAsync(Run run, UpdateAdvice advice, CatalogRead read, UpdateCatalogException? unreachable, CancellationToken cancellationToken)
    {
        var update = advice.Update!;
        var title = advice.Title!;
        if (RemainingTargets(run, advice.Kind, title.Kb) == ImageTargets.None)
        {
            run.InPreset.Add(Name(advice));
            return;
        }

        try
        {
            if ((run.Mode != OnlineUpdateMode.Download || unreachable is not null)
                && run.Stored.FirstOrDefault(u => u.Id == update.Id) is { } stored
                && await IsIntactAsync(run, stored, cancellationToken).ConfigureAwait(false))
            {
                Add(run, stored);
                return;
            }

            if (run.Mode == OnlineUpdateMode.Resume)
            {
                // Rien ne sera téléchargé, et le plan doit rester celui de la construction interrompue : elle a pu, elle aussi, se passer de ce fichier.
                var error = new DownloadException(DownloadErrorKind.NotFound, "Fichier absent ou modifié depuis son téléchargement. Relancez la construction sans reprise.");
                if (!run.Store.WasDownloaded(update.Id))
                {
                    await UseLastFilesAsync(run, advice.Kind, error, cancellationToken).ConfigureAwait(false);
                    return;
                }

                run.Error ??= error;
                run.Missing.Add(Name(advice));
                return;
            }

            var files = UpdateStore.Select(await catalog.GetFilesAsync(update.Id, read, cancellationToken).ConfigureAwait(false), run.Target.Architecture);
            if (run.Mode == OnlineUpdateMode.Download)
            {
                var name = title.Kb is { } number ? $"KB{number}" : title.Short;
                run.Progress?.Report(new OnlineUpdateProgress($"Préparation de {name}…"));
                var progress = run.Progress is null ? null : new DownloadForward(p => run.Progress.Report(Describe(name, p)));
                Add(run, await run.Store.DownloadAsync(downloader, update, advice.Kind, files, progress, cancellationToken).ConfigureAwait(false));
                return;
            }

            if (files.Count == 0)
            {
                throw new DownloadException(DownloadErrorKind.NotFound, "Le catalogue ne propose aucun fichier .msu ou .cab.");
            }

            var planned = new OnlineUpdate(
                advice.Kind, title.Kb, update.Title, update.Size, files.Select(f => run.Store.PathOf(update, title, f.Name)).ToList(), IsPresent: false);
            run.Updates.Add(planned);
        }
        catch (UpdateCatalogException ex) when (ex.Kind == CatalogErrorKind.NotCached && unreachable is null)
        {
            // Aperçu : la mise à jour est connue, pas encore ses fichiers.
            run.ToSearch.Add(Name(advice));
        }
        catch (Exception ex) when (ex is UpdateCatalogException or DownloadException)
        {
            await UseLastFilesAsync(run, advice.Kind, unreachable ?? ex, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void Add(Run run, StoredUpdate stored) => run.Updates.Add(
        new OnlineUpdate(stored.Kind, stored.Kb, stored.Title, stored.Files.Sum(f => f.Size), run.Store.PathsOf(stored), IsPresent: true));

    /// <summary>Un aperçu se contente d'un contrôle précédent ; une construction ou une reprise relit les fichiers qu'elle va utiliser.</summary>
    private Task<bool> IsIntactAsync(Run run, StoredUpdate stored, CancellationToken cancellationToken) => run.Store.IsIntactAsync(
        stored,
        _checks,
        rereads: run.Mode is OnlineUpdateMode.Download or OnlineUpdateMode.Resume,
        run.Progress is null ? null : new DownloadForward(p => run.Progress.Report(Describe(stored.Kb is { } kb ? $"KB{kb}" : stored.Title, p))),
        cancellationToken);

    private async Task UseLastFilesAsync(Run run, UpdateKind kind, Exception error, CancellationToken cancellationToken)
    {
        StoredUpdate? last = null;
        foreach (var candidate in run.Stored.Where(u => u.Kind == kind && (run.Online.IncludePreviews || !UpdateTitle.Parse(u.Title).IsPreview)))
        {
            if (await IsIntactAsync(run, candidate, cancellationToken).ConfigureAwait(false))
            {
                last = candidate;
                Add(run, candidate);
                break;
            }
        }

        if (error is UpdateCatalogException { Kind: CatalogErrorKind.NotCached })
        {
            if (last is null)
            {
                run.ToSearch.Add(UpdateClassifier.KindLabel(kind));
            }

            return;
        }

        run.Error ??= error;
        (last is null ? run.Missing : run.LastUsed).Add(last is null ? UpdateClassifier.KindLabel(kind) : (last.Kb is { } kb ? $"KB{kb}" : UpdateClassifier.KindLabel(kind)) + (last.Date is { } date ? date.ToString(" 'du' dd/MM/yyyy", CultureInfo.InvariantCulture) : string.Empty));
    }

    private static void Report(Run run, List<ValidationIssue> issues)
    {
        void Add(IssueSeverity severity, string code, string message, string? detail, string path = EnabledPath) =>
            issues.Add(new ValidationIssue(severity, code, message) { Path = path, Detail = detail });

        var reason = run.Error is UpdateCatalogException { Address: { } address } failure ? $"{failure.Message} Page : {address}" : run.Error?.Message;
        if (run.Missing.Count > 0)
        {
            Add(IssueSeverity.Error, UpdateIssueCodes.OnlineUnavailable, Shorten($"Mises à jour en ligne non obtenues : {Join(run.Missing)}."), $"{reason} {WithoutThem}");
        }

        if (run.AnsweredAt is { } date)
        {
            Add(
                IssueSeverity.Warning,
                UpdateIssueCodes.OnlineLastFilesUsed,
                $"Catalogue Microsoft non relu : réponse {date.LocalDateTime.ToString("'du' dd/MM/yyyy", CultureInfo.InvariantCulture)} utilisée.",
                reason);
        }

        if (run.LastUsed.Count > 0)
        {
            Add(IssueSeverity.Warning, UpdateIssueCodes.OnlineLastFilesUsed, Shorten($"Recherche impossible, derniers fichiers utilisés : {Join(run.LastUsed)}."), reason);
        }

        foreach (var advice in run.NotFound)
        {
            Add(
                advice.Kind == UpdateKind.Cumulative ? IssueSeverity.Warning : IssueSeverity.Info,
                UpdateIssueCodes.OnlineNotFound,
                $"Rien dans le catalogue Microsoft pour {run.Target.Name} : {UpdateClassifier.KindLabel(advice.Kind)}.",
                "Recherche : " + advice.Address,
                KindsPath);
        }

        var planned = run.Updates.Where(u => !u.IsPresent).ToList();
        if (planned.Count > 0)
        {
            Add(
                IssueSeverity.Info,
                UpdateIssueCodes.OnlineToDownload,
                Shorten($"À télécharger au lancement : {Join(planned.Select(u => u.Display + (u.Size is { } size ? " " + DownloadText.Size(size) : string.Empty)))}."),
                string.Join("\n", planned.Select(u => u.Title)));
        }

        if (run.ToSearch.Count > 0)
        {
            Add(IssueSeverity.Info, UpdateIssueCodes.OnlineToDownload, Shorten($"À chercher au lancement : {Join(run.ToSearch)}."), null);
        }

        if (run.Unverified.Count > 0)
        {
            Add(IssueSeverity.Info, UpdateIssueCodes.OnlineUnverified, Shorten($"Présence à vérifier : {Join(run.Unverified)}."),
                "La date de création de l'image ne confirme pas l'installation. La mise à jour reste proposée.");
        }

        if (run.Included.Count > 0)
        {
            Add(IssueSeverity.Info, UpdateIssueCodes.OnlineAlreadyThere, Shorten($"Déjà dans l'image : {Join(run.Included)}."), null);
        }

        if (run.InPreset.Count > 0)
        {
            Add(IssueSeverity.Info, UpdateIssueCodes.OnlineAlreadyThere, Shorten($"Déjà dans les paquets du preset : {Join(run.InPreset)}."), null);
        }
    }

    /// <summary>
    /// Le catalogue connaît la KB d'un paquet automatique dont le nom ne dit pas le type : la copie du preset reçoit ce type, sans quoi
    /// un .cab du programme d'installation irait dans l'image et non dans le support.
    /// </summary>
    private static void GiveKind(Run run, UpdateAdvice advice)
    {
        if (advice.Title?.Kb is not { } kb)
        {
            return;
        }

        var targets = UpdateAdvisor.Targets(advice.Kind, run.Preset.BootImage);
        bool IsUntyped(UpdatePackage? package) => package is { Enabled: true } && !string.IsNullOrWhiteSpace(package.Path)
            && (package.Targets & targets) != ImageTargets.None && run.Files.IsUntyped(package, run.Target.Architecture, advice.Kind, kb);
        if (!run.Preset.Updates.Packages.Exists(IsUntyped))
        {
            return;
        }

        run.Preset = PresetSerializer.Load(PresetSerializer.Save(run.Preset)).Preset;
        foreach (var package in run.Preset.Updates.Packages.Where(IsUntyped))
        {
            package.Kind = advice.Kind;
        }
    }

    /// <summary>Retire seulement les destinations déjà couvertes par un paquet compatible du preset.</summary>
    private static ImageTargets RemainingTargets(Run run, UpdateKind kind, int? kb) =>
        RemainingTargets(run.Preset, run.Files, run.Target.Architecture, kind, kb, UpdateAdvisor.Targets(kind, run.Preset.BootImage));

    /// <summary>Destinations sans paquet compatible, pour les propositions et le plan de construction.</summary>
    public static ImageTargets RemainingTargets(
        Preset preset, PresetUpdateFiles files, ImageArchitecture architecture, UpdateKind kind, int? kb, ImageTargets missing)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(files);
        if (kb is not { } number)
        {
            return missing;
        }

        foreach (var package in preset.Updates.Packages)
        {
            if (package is { Enabled: true } && !string.IsNullOrWhiteSpace(package.Path) && files.Holds(package, architecture, kind, number))
            {
                missing &= ~package.Targets;
            }
        }

        return missing;
    }

    /// <summary>Copie du preset avec les paquets trouvés, après ceux du preset.</summary>
    private static Preset Complete(Run run)
    {
        var copy = PresetSerializer.Load(PresetSerializer.Save(run.Preset)).Preset;
        foreach (var update in run.Updates)
        {
            var targets = RemainingTargets(run, update.Kind, update.Kb);
            copy.Updates.Packages.AddRange(UpdateStore.CreatePackages(
                update.Kind, update.Kb, update.Paths, run.Target.Release.Build, targets).Where(p => p.Targets != ImageTargets.None));
        }

        return copy;
    }

    private static OnlineUpdateProgress Describe(string name, DownloadProgress progress) => new(
        (progress.Stage == DownloadStage.Verify ? $"Contrôle de {name}" : $"Téléchargement de {name} : {DownloadText.Amount(progress.Bytes, progress.Total)}")
            + (progress.BytesPerSecond is { } rate ? $", {DownloadText.Rate(rate)}" : string.Empty)
            + (progress.Notice is null ? string.Empty : $" – {progress.Notice}"),
        progress.Percent);

    private static string Name(UpdateAdvice advice) =>
        (advice.Title?.Kb is { } kb ? $"KB{kb}" : advice.Title?.Short) + $" ({UpdateClassifier.KindLabel(advice.Kind)})";

    private static string Labels(IEnumerable<UpdateKind> kinds) => Join(kinds.Select(UpdateClassifier.KindLabel));

    private static string Join(IEnumerable<string> items) => string.Join(", ", items);

    private static string Shorten(string message) => message.Length <= 120 ? message : message[..117] + "…";

    private sealed class Run(
        Preset preset, PresetUpdateFiles files, UpdateTarget target, OnlineUpdateOptions online, UpdateStore store, OnlineUpdateMode mode, IProgress<OnlineUpdateProgress>? progress)
    {
        /// <summary>Preset reçu, ou sa copie avec les types que le catalogue a donnés.</summary>
        public Preset Preset { get; set; } = preset;

        public PresetUpdateFiles Files { get; } = files;

        public UpdateTarget Target { get; } = target;

        public OnlineUpdateOptions Online { get; } = online;

        public UpdateStore Store { get; } = store;

        public OnlineUpdateMode Mode { get; } = mode;

        public bool IsOffline => Mode is OnlineUpdateMode.Offline or OnlineUpdateMode.Resume;

        public IProgress<OnlineUpdateProgress>? Progress { get; } = progress;

        public IReadOnlyList<StoredUpdate> Stored { get; } = store.Read();

        public List<OnlineUpdate> Updates { get; } = [];

        public List<string> Unverified { get; } = [];

        public List<string> Included { get; } = [];

        public List<string> InPreset { get; } = [];

        public List<string> ToSearch { get; } = [];

        public List<string> LastUsed { get; } = [];

        public List<string> Missing { get; } = [];

        public List<UpdateAdvice> NotFound { get; } = [];

        /// <summary>Date de la plus ancienne réponse gardée qui a servi, faute de catalogue.</summary>
        public DateTimeOffset? AnsweredAt { get; set; }

        public Exception? Error { get; set; }
    }

    private sealed class Forward(Action<UpdateKind> report) : IProgress<UpdateKind>
    {
        public void Report(UpdateKind value) => report(value);
    }

    private sealed class DownloadForward(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }
}

/// <summary>Entrées du plan complétées par les mises à jour en ligne, téléchargées ou non.</summary>
internal sealed class OnlinePlanInputs(IPlanInputs inner, IEnumerable<string> paths) : IPlanInputs
{
    private readonly HashSet<string> _files = new(paths.Select(WinPath.Normalize), StringComparer.OrdinalIgnoreCase);

    public bool IsAvailable => inner.IsAvailable;

    public bool FileExists(string path) => _files.Contains(WinPath.Normalize(path)) || inner.FileExists(path);

    public bool DirectoryExists(string path) => Owns(path) || inner.DirectoryExists(path);

    public string? TryReadText(string path) => inner.TryReadText(path);

    public byte[]? TryReadBytes(string path) => inner.TryReadBytes(path);

    public long? GetFileSize(string path) => _files.Contains(WinPath.Normalize(path)) && !File.Exists(path) ? null : inner.GetFileSize(path);

    public IReadOnlyList<string> EnumerateFiles(string directory, string searchPattern, bool recurse)
    {
        if (!Owns(directory))
        {
            return inner.EnumerateFiles(directory, searchPattern, recurse);
        }

        // Le dossier « KB… » peut ne pas exister encore ; s'il existe, son vrai contenu compte aussi.
        var prefix = WinPath.DirectoryPrefix(directory);
        var present = Directory.Exists(directory) ? inner.EnumerateFiles(directory, searchPattern, recurse) : [];
        return present
            .Select(WinPath.Normalize)
            .Concat(_files.Where(f => f.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && (recurse || f.IndexOf('\\', prefix.Length) < 0)
                && Wildcard.IsMatch(WinPath.GetFileName(f), searchPattern)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private bool Owns(string directory)
    {
        var path = WinPath.TrimTrailingSeparator(WinPath.Normalize(directory));
        return _files.Any(f => WinPath.EqualsPath(WinPath.GetDirectoryName(f), path));
    }
}
