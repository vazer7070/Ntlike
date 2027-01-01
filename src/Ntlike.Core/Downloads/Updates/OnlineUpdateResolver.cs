using System.Collections.Concurrent;
using System.Globalization;
using Ntlike.Core.Components;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Sources;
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
    /// <summary>Identifiant du catalogue.</summary>
    public string? Id { get; init; }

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
public sealed class OnlineUpdateResolver(IUpdateCatalog catalog, FileDownloader downloader, TimeProvider? time = null) : IOnlineUpdateResolver
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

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
        var groups = FindGroups(request, issues);
        if (groups.Count == 0 || Root(online, request) is not { } root)
        {
            return new OnlineUpdateResult { Preset = preset, Issues = issues };
        }

        if (mode == OnlineUpdateMode.Download)
        {
            WorkspaceFolders.Prepare(root, request.WorkspaceRoot);
        }

        var files = PresetUpdateFiles.Read(preset.Updates.Packages, p => Locate(preset, request, p), cancellationToken);
        var updates = new List<OnlineUpdate>();
        var current = preset;
        var chosen = UpdateChoice.Parse(online.Build);
        foreach (var found in groups)
        {
            var group = found with { Target = found.Target with { Chosen = chosen } };
            var run = new Run(current, files, group, groups.Count > 1, Images(request, group), online, UpdateStore.For(root, group.Target), mode, _time.GetUtcNow(), progress);
            var kinds = UsefulKinds(run, request, issues);
            if (kinds.Count > 0)
            {
                await ResolveAsync(run, kinds, cancellationToken).ConfigureAwait(false);
            }

            Report(run, issues);
            current = run.Updates.Count == 0 ? run.Preset : Complete(run);
            updates.AddRange(run.Updates);
        }

        return new OnlineUpdateResult { Preset = current, Updates = updates, Issues = issues };
    }

    private static List<(int Index, WimImageInfo? Info)> Images(BuildRequest request, UpdateGroup group) =>
        [.. group.Indexes.Select(i => (i, request.KnownImages.Find(k => k.Index == i)))];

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

    /// <summary>
    /// Une recherche par version et par architecture. Une édition de version inconnue reçoit les mises à jour des autres quand il n'y a
    /// qu'une version ; sinon rien n'est cherché pour elle.
    /// </summary>
    private static IReadOnlyList<UpdateGroup> FindGroups(BuildRequest request, List<ValidationIssue> issues)
    {
        var (groups, unknown) = UpdateGroup.Of(request);
        if (groups.Count == 0)
        {
            var build = unknown.Count > 0 ? unknown[0].Build : null;
            issues.Add(new ValidationIssue(
                IssueSeverity.Warning,
                UpdateIssueCodes.OnlineUnknownVersion,
                build is null ? "Version de Windows de la source inconnue : mises à jour en ligne non cherchées." : $"Windows build {build} inconnu : mises à jour en ligne non cherchées.")
            {
                Path = EnabledPath,
                Detail = build is null ? "Les éditions de la source n'ont pas été lues." : "Cherchez-les par texte ou par numéro KB, puis ajoutez-les aux paquets.",
            });
            return [];
        }

        var adopted = groups.Count == 1
            ? unknown.Where(i => i.Architecture is ImageArchitecture.Unknown || i.Architecture == groups[0].Target.Architecture).ToList()
            : [];
        if (adopted.Count > 0)
        {
            issues.Add(new ValidationIssue(
                IssueSeverity.Warning,
                UpdateIssueCodes.OnlineUnknownVersion,
                Shorten($"Version de Windows inconnue, mises à jour de {groups[0].Target.Name} utilisées : {Join(adopted.Select(i => $"index {i.Index}"))}."))
            {
                Path = EnabledPath,
                Detail = Builds(adopted),
            });
            groups = [groups[0] with { Indexes = [.. groups[0].Indexes.Concat(adopted.Select(i => i.Index)).Order()] }];
        }

        if (unknown.Except(adopted).ToList() is { Count: > 0 } left)
        {
            issues.Add(new ValidationIssue(
                IssueSeverity.Warning,
                UpdateIssueCodes.OnlineUnknownVersion,
                Shorten($"Version de Windows inconnue, rien n'est cherché pour l'index {UpdateGroup.Ranges(left.Select(i => i.Index))}."))
            {
                Path = EnabledPath,
                Detail = Builds(left),
            });

            // Les paquets trouvés ne doivent pas aller aussi dans ces éditions.
            groups = [.. groups.Select(g => g with { IsWholeSource = false })];
        }

        if (groups.Count > 1)
        {
            issues.Add(new ValidationIssue(IssueSeverity.Info, UpdateIssueCodes.OnlineSeveralVersions, "Les mises à jour sont cherchées pour chaque version de Windows de la source.")
            {
                Path = EnabledPath,
                Detail = string.Join('\n', groups.Select(g => g.Name).Append($"boot.wim et programme d'installation : {groups.First(g => g.ServesMedia).Target.Name}")),
            });
        }

        return groups;

        static string Builds(IEnumerable<WimImageInfo> images) =>
            Join(images.Select(i => $"Index {i.Index} : build {i.Build?.ToString(CultureInfo.InvariantCulture) ?? "non lu"}"));
    }

    private static List<UpdateKind> UsefulKinds(Run run, BuildRequest request, List<ValidationIssue> issues)
    {
        var kept = new List<UpdateKind>();
        var skipped = new List<UpdateKind>();
        foreach (var kind in UpdateAdvisor.SearchableKinds.Where(k => run.Online.Kinds?.Contains(k) == true && UpdateAdvisor.Exists(k, run.Target.Release)))
        {
            // Le support n'a qu'un programme d'installation : celui de la version la plus récente.
            if (kind == UpdateKind.SetupDynamicUpdate && !run.Group.ServesMedia)
            {
                continue;
            }

            var noMedia = kind == UpdateKind.SetupDynamicUpdate && request.ResolveSourceKind() is SourceKind.Wim or SourceKind.Esd or SourceKind.Swm;
            (noMedia || run.Targets(kind) == ImageTargets.None ? skipped : kept).Add(kind);
        }

        if (skipped.Count > 0 && !issues.Exists(i => i.Code == UpdateIssueCodes.OnlineKindSkipped))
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
                // Une langue ou .NET 3.5 ajoutés à une image à jour ont besoin de la mise à jour cumulative qu'elle a déjà.
                case UpdateAdviceState.Included when advice.Kind != UpdateKind.Cumulative || UpdateScheduler.WhatNeedsCumulative(run.Preset).Count == 0:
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
                advice.Kind, title.Kb, update.Title, update.Size, files.Select(f => run.Store.PathOf(update, title, f.Name)).ToList(), IsPresent: false) { Id = update.Id };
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
        new OnlineUpdate(stored.Kind, stored.Kb, stored.Title, stored.Files.Sum(f => f.Size), run.Store.PathsOf(stored), IsPresent: true) { Id = stored.Id });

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
        foreach (var candidate in run.Stored.Where(u => u.Kind == kind && Suits(u) && (run.Online.IncludePreviews || (kind == UpdateKind.Cumulative && run.Target.Chosen is not null) || !UpdateTitle.Parse(u.Title).IsPreview)))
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

        // Un autre build que celui choisi ne le remplace pas ; ce qui l'accompagne n'est pas plus récent que lui.
        bool Suits(StoredUpdate update) => run.Target.Chosen is not { } chosen
            || (kind == UpdateKind.Cumulative ? chosen.Is(UpdateTitle.Parse(update.Title))
                : run.Stored.FirstOrDefault(u => u.Kind == UpdateKind.Cumulative && chosen.Is(UpdateTitle.Parse(u.Title)))?.Date is { } date && update.Date <= date);
    }

    private static void Report(Run run, List<ValidationIssue> issues)
    {
        // Plusieurs versions : chaque phrase dit de quelles éditions elle parle.
        void Add(IssueSeverity severity, string code, string message, string? detail, string path = EnabledPath) =>
            issues.Add(run.SplitsEditions
                ? new ValidationIssue(severity, code, Shorten($"Index {UpdateGroup.Ranges(run.Group.Indexes)} : {char.ToLowerInvariant(message[0])}{message[1..]}")) { Path = path, Detail = $"{run.Target.Name}. {detail}".TrimEnd() }
                : new ValidationIssue(severity, code, message) { Path = path, Detail = detail });

        var today = DateOnly.FromDateTime(run.Now.LocalDateTime);
        foreach (var edition in run.Images.Select(i => i.Info is null ? null : UpdateTarget.From(i.Info)).OfType<UpdateTarget>().DistinctBy(t => (t.Name, t.Support)))
        {
            if (edition.Support?.Describe(edition.Release.Name, today) is { } ended)
            {
                Add(IssueSeverity.Warning, UpdateIssueCodes.SupportEnded, ended, edition.Support.Advice);
            }
        }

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

        if (run.Target is { Chosen: { Revision: { } revision } passed, Revision: { } current } && current > revision)
        {
            Add(IssueSeverity.Warning, UpdateIssueCodes.OnlineBuildPassed, $"L'image est déjà au-delà du build choisi : {run.Target.Release.Build}.{current}, pour {passed}.",
                "Une mise à jour cumulative ne s'enlève pas d'une image : partez d'une image plus ancienne.", "updates.online.build");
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

        var targets = run.Targets(advice.Kind);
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

    /// <summary>Destinations sans paquet compatible du preset, toutes éditions du groupe réunies.</summary>
    private static ImageTargets RemainingTargets(Run run, UpdateKind kind, int? kb) =>
        run.Images.Aggregate(ImageTargets.None, (all, image) => all | RemainingTargets(run, kind, kb, image));

    private static ImageTargets RemainingTargets(Run run, UpdateKind kind, int? kb, (int Index, WimImageInfo? Info) image) =>
        RemainingTargets(run.Preset, run.Files, run.Target.Architecture, kind, kb, run.Targets(kind), image);

    /// <summary>Destinations sans paquet compatible, pour les propositions et le plan de construction.</summary>
    /// <param name="preset">Preset.</param>
    /// <param name="files">Contenu de ses paquets.</param>
    /// <param name="architecture">Architecture de l'image.</param>
    /// <param name="kind">Type cherché.</param>
    /// <param name="kb">Son article ; null = rien ne peut être reconnu.</param>
    /// <param name="missing">Destinations voulues.</param>
    /// <param name="edition">Édition concernée : un paquet réservé à une autre ne la couvre pas ; null = seuls les paquets de toutes les éditions comptent.</param>
    public static ImageTargets RemainingTargets(
        Preset preset, PresetUpdateFiles files, ImageArchitecture architecture, UpdateKind kind, int? kb, ImageTargets missing, (int Index, WimImageInfo? Info)? edition = null)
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
                // boot.wim et le support n'ont qu'une version : le choix des éditions ne les concerne pas.
                var concerned = edition is { } image ? EditionSelector.Matches(package.Editions, image.Index, image.Info) : package.Editions is not { Count: > 0 };
                missing &= ~(concerned ? package.Targets : package.Targets & ImageTargets.Boot);
            }
        }

        return missing;
    }

    /// <summary>Copie du preset avec les paquets trouvés, après ceux du preset. Des éditions qui n'ont pas besoin des mêmes images ont chacune le leur.</summary>
    private static Preset Complete(Run run)
    {
        var copy = PresetSerializer.Load(PresetSerializer.Save(run.Preset)).Preset;
        foreach (var update in run.Updates)
        {
            var uses = run.Images.Select(i => (i.Index, Targets: RemainingTargets(run, update.Kind, update.Kb, i))).GroupBy(i => i.Targets, i => i.Index).ToList();
            foreach (var use in uses)
            {
                var editions = run.IsWholeSource && uses.Count == 1 ? null : use.Select(i => i.ToString(CultureInfo.InvariantCulture)).ToList();
                copy.Updates.Packages.AddRange(UpdateStore.CreatePackages(
                    update.Kind, update.Kb, update.Paths, run.Target.Release.Build, use.Key, editions).Where(p => p.Targets != ImageTargets.None));
            }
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
        Preset preset,
        PresetUpdateFiles files,
        UpdateGroup group,
        bool splitsEditions,
        IReadOnlyList<(int Index, WimImageInfo? Info)> images,
        OnlineUpdateOptions online,
        UpdateStore store,
        OnlineUpdateMode mode,
        DateTimeOffset now,
        IProgress<OnlineUpdateProgress>? progress)
    {
        /// <summary>Preset reçu, ou sa copie avec les types que le catalogue a donnés.</summary>
        public Preset Preset { get; set; } = preset;

        public PresetUpdateFiles Files { get; } = files;

        public UpdateGroup Group { get; } = group;

        public UpdateTarget Target => Group.Target;

        /// <summary>La source a plusieurs versions de Windows : ce groupe n'est qu'une partie de ses éditions.</summary>
        public bool SplitsEditions { get; } = splitsEditions;

        /// <summary>Le groupe est toute la source : ses paquets n'ont pas à nommer d'édition.</summary>
        public bool IsWholeSource => Group.IsWholeSource && !SplitsEditions;

        /// <summary>Éditions du groupe.</summary>
        public IReadOnlyList<(int Index, WimImageInfo? Info)> Images { get; } = images;

        public DateTimeOffset Now { get; } = now;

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

        /// <summary>Images que ce groupe met à jour ; boot.wim et le support ne le sont que par la version la plus récente.</summary>
        public ImageTargets Targets(UpdateKind kind)
        {
            var targets = UpdateAdvisor.Targets(kind, Preset.BootImage);
            return Group.ServesMedia ? targets : targets & ~ImageTargets.Boot;
        }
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

    public IReadOnlyList<DiscFile>? ListImage(string path) => inner.ListImage(path);

    public bool? WaitsForKey(string path) => inner.WaitsForKey(path);

    public IReadOnlyList<Imaging.WimImageInfo>? ReadEditions(string path) => inner.ReadEditions(path);

    public Guid? ReadImageId(string path) => inner.ReadImageId(path);

    public PostSetup.MsiPackage? ReadMsi(string path) => inner.ReadMsi(path);

    public string? ReadAppName(string path) => inner.ReadAppName(path);

    public Execution.VolumeSpace? GetVolumeSpace(string path) => inner.GetVolumeSpace(path);

    public long? GetFileSize(string path) => _files.Contains(WinPath.Normalize(path)) && !File.Exists(path) ? null : inner.GetFileSize(path);

    public Execution.FileStamp? GetStamp(string path) => inner.GetStamp(path);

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
