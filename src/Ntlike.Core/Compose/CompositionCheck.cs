using System.Globalization;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Compose;

/// <summary>Raisons de refaire l'image gardée.</summary>
/// <param name="Reasons">Une phrase chacune ; aucune = elle est à jour.</param>
/// <param name="Issues">Ce qui n'a pas pu être lu.</param>
internal sealed record CompositionCheckResult(IReadOnlyList<string> Reasons, IReadOnlyList<ValidationIssue> Issues);

/// <summary>Build et révision de la mise à jour cumulative qu'une composition a choisie.</summary>
/// <param name="Build">Build des images qu'elle sert (<c><b>26200</b>.8037</c>).</param>
/// <param name="Revision">Révision (<c>26200.<b>8037</b></c>).</param>
internal sealed record ChosenLevel(int Build, int Revision)
{
    /// <summary>Niveau écrit dans la composition ; null pour un numéro KB, que seul le catalogue traduit, ou sans build choisi.</summary>
    public static ChosenLevel? Of(Composition composition) =>
        composition.Updates == CompositionUpdates.Build && UpdateChoice.Parse(composition.Build) is { Build: { } build, Revision: { } revision } ? new ChosenLevel(build, revision) : null;

    /// <summary>Un support de ce build (<c>26200.8000</c>) ne l'a pas dépassé.</summary>
    public bool Holds(string? build) => build is not null && Downloads.MediaCatalogParser.BuildKey(build).CompareTo((Build, Revision)) <= 0;

    /// <summary>L'image gardée (<c>26200.8246</c>) est au-delà. Un build tiré du fichier est celui de sa base : 26100 pour 26200.</summary>
    public bool IsPassedBy(string version) =>
        Downloads.MediaCatalogParser.BuildKey(version) is var kept && DismCompatibility.ServicingBaseBuild(kept.Build) == DismCompatibility.ServicingBaseBuild(Build) ? kept.Revision > Revision : kept.Build > Build;

    /// <summary>L'édition est de ce build, autant que son fichier le dit.</summary>
    public bool IsOf(WimImageInfo image) => image.InstalledBuild is { } known ? known == Build
        : image.Build is { } written && (written == Build || (written == DismCompatibility.ServicingBaseBuild(Build) && !image.IsServer));

    /// <summary>Toutes ces éditions l'ont atteint.</summary>
    public bool IsReachedBy(IReadOnlyList<WimImageInfo> images) => images.All(i => IsOf(i) && (i.ServicePackBuild ?? 0) >= Revision);
}

/// <summary>Ce que la comparaison doit savoir en plus de la composition et de son image.</summary>
internal sealed record CompositionCheckOptions
{
    /// <summary>Niveau choisi, s'il est connu.</summary>
    public ChosenLevel? Level { get; init; }

    /// <summary>Une autre composition gardée écrit au même emplacement.</summary>
    public bool IsShared { get; init; }

    /// <summary>
    /// Build que le preset fige, quand lui seul change l'empreinte : la composition et le preset sont ceux de l'image gardée, construite par une
    /// version qui écartait ce build.
    /// </summary>
    public string? FrozenBuild { get; init; }

    /// <summary>Relit le catalogue même s'il vient d'être lu.</summary>
    public bool Refresh { get; init; }

    /// <summary>Mises à jour que la prochaine construction ajouterait ; null si la recherche n'a pas pu toutes les donner.</summary>
    public IReadOnlyList<string>? Wanted { get; init; }
}

/// <summary>
/// Compare ce que contient vraiment l'image gardée à ce que son éditeur publie. Une date ne décide jamais : une image modifiée ou une mise à jour
/// retirée du catalogue sont vues comme telles.
/// </summary>
internal sealed class CompositionCheck(ComposeServices services)
{
    /// <param name="composition">Composition.</param>
    /// <param name="state">Image gardée.</param>
    /// <param name="fingerprint">Définition d'aujourd'hui.</param>
    /// <param name="source">Image de départ publiée.</param>
    /// <param name="preset">Preset adapté.</param>
    /// <param name="workspace">Espace de travail.</param>
    /// <param name="options">Niveau choisi, emplacement partagé, build du preset.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="CompositionException">Ce qui est publié n'a pas pu être lu.</exception>
    public async Task<CompositionCheckResult> RunAsync(
        Composition composition, CompositionState state, string fingerprint, CompositionSource source, Preset preset, string workspace, CompositionCheckOptions options, CancellationToken cancellationToken)
    {
        if (state is not { Path: { } path, Built: not null })
        {
            return new CompositionCheckResult(["Image pas encore construite."], []);
        }

        if (services.Files.GetStamp(path) is not { } stamp)
        {
            return new CompositionCheckResult([$"Image absente : {ShortPath(path)}"], []);
        }

        var reasons = new List<string>();
        var issues = new List<ValidationIssue>();
        var isOurs = stamp == state.Stamp;
        if (state.Fingerprint != fingerprint)
        {
            reasons.Add(state.Fingerprint is null ? "Composition jamais construite ainsi."
                : options.FrozenBuild is { } frozen ? $"Build figé par le preset : {frozen}."
                : "La composition ou son preset a changé.");
        }

        if (!CompositionPlanner.IsAt(composition, workspace, path))
        {
            // L'emplacement n'est pas dans l'empreinte : sans cette raison, le nouveau dossier resterait vide jusqu'à la prochaine publication.
            reasons.Add($"Nouvel emplacement : {ShortPath(CompositionPlanner.OutputOf(composition, workspace, string.Empty))}.");
        }

        if (composition.System == PresetSystem.Linux)
        {
            if (!isOurs)
            {
                reasons.Add("L'image gardée a été modifiée.");
            }
            else if (source.Base.Id != state.Base?.Id)
            {
                reasons.Add($"Nouvelle image de départ : {source.Base.Name}.");
            }
            else if (composition.Updates == CompositionUpdates.Latest && reasons.Count == 0)
            {
                reasons.AddRange(await ComparePackagesAsync(preset, state, path, workspace, issues, cancellationToken).ConfigureAwait(false));
            }

            return new CompositionCheckResult(reasons, issues);
        }

        var images = await ReadEditionsAsync(path, isOurs, state, source, issues, cancellationToken).ConfigureAwait(false);
        if (images is null)
        {
            return new CompositionCheckResult(["L'image gardée a été modifiée ou est illisible."], issues);
        }

        if (source.Base.Id != state.Base?.Id && IsNewer(source, images, composition, options.Level, isOurs && state.Fingerprint == fingerprint))
        {
            reasons.Add($"Nouvelle image de départ : {source.Base.Name}.");
        }

        if (composition.Updates != CompositionUpdates.AsPublished)
        {
            reasons.AddRange(await CompareUpdatesAsync(preset, state, path, images, isOurs, workspace, options, issues, cancellationToken).ConfigureAwait(false));
        }

        // Le fichier d'une autre composition au même emplacement peut avoir les mêmes éditions et les mêmes langues : ce n'est pas cette image.
        if (!isOurs && (composition.Updates == CompositionUpdates.AsPublished || options.IsShared || IsAnother(composition, preset, source, images)))
        {
            reasons.Add("L'image gardée a été modifiée.");
        }

        return new CompositionCheckResult([.. reasons.Distinct(StringComparer.Ordinal)], issues);
    }

    /// <summary>
    /// Le fichier qui a pris la place de l'image gardée n'a pas les éditions ou les langues demandées : c'est une autre image, celle d'une
    /// composition qui écrit au même endroit par exemple. Une édition que le preset change (<c>settings.edition</c>) n'est pas comparée.
    /// </summary>
    private static bool IsAnother(Composition composition, Preset preset, CompositionSource source, IReadOnlyList<WimImageInfo> kept)
    {
        var chosen = composition.Editions.Count == 0 || !string.IsNullOrWhiteSpace(preset.Settings?.Edition) ? [] : CompositionSources.Select(composition, source);
        var asked = source.Images.Where(i => chosen.Contains(i.Index)).Select(i => i.EditionId).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var editions = kept.Select(i => i.EditionId).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (asked.Count > 0 && editions.Count > 0 && !editions.SetEquals(asked))
            || (composition.Language is { } language && composition.AddedLanguages.Prepend(language).Any(l => CheckCompositionAction.LacksLanguage(kept, l)));
    }

    private async Task<IReadOnlyList<WimImageInfo>?> ReadEditionsAsync(
        string path, bool isOurs, CompositionState state, CompositionSource source, List<ValidationIssue> issues, CancellationToken cancellationToken)
    {
        try
        {
            // Le fichier ne dit que la base (26100) : l'image de NTLike est de la version qu'il a notée (26200).
            var known = isOurs ? KnownBuild(state, source) : null;
            var editions = await Task.Run(() => WindowsImageReader.ReadEditions(LocalPathFileSystem.PathForThisComputer(path)), cancellationToken).ConfigureAwait(false);
            return [.. editions.Select(i => i.WithInstalledBuild(known))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            if (!isOurs || state.Version is null)
            {
                return null;
            }

            issues.Add(Unread(ex.Message));
            var parts = state.Version.Split('.');
            return [new WimImageInfo
            {
                Index = 1,
                Build = int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var build) ? build : null,
                InstalledBuild = KnownBuild(state, source),
                ServicePackBuild = parts.Length > 1 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var revision) ? revision : null,
                Architecture = source.Images.Select(i => i.Architecture).FirstOrDefault(),
                InstallationType = source.Images.Select(i => i.InstallationType).FirstOrDefault(),
            }];
        }
    }

    /// <summary>
    /// Build de Windows de l'image gardée ; null si la version notée n'est que celle d'une base partagée (26100 pour un support 25H2 donné par la
    /// personne) et que l'image de départ n'en dit pas plus.
    /// </summary>
    private static int? KnownBuild(CompositionState state, CompositionSource source) =>
        Downloads.MediaCatalogParser.BuildKey(state.Version).Build is > 0 and var build
        && (!WindowsReleases.IsShared(build) || (source.Base.Id == state.Base?.Id && source.Images.Any(i => i.InstalledBuild == build)))
            ? build
            : null;

    /// <summary>
    /// Une autre version de Windows, ou un support qui contient plus que l'image gardée. Microsoft refait aussi ses supports avec des mises à jour
    /// que l'image a déjà : ce n'est pas une nouveauté pour elle.
    /// </summary>
    /// <param name="source">Image de départ publiée.</param>
    /// <param name="kept">Éditions de l'image gardée.</param>
    /// <param name="composition">Composition.</param>
    /// <param name="level">Niveau choisi : écrit dans la composition, ou celui que le catalogue donne à son numéro KB ; null s'il n'est pas connu.</param>
    /// <param name="isAsBuilt">L'image gardée est celle que cette définition a construite.</param>
    private static bool IsNewer(CompositionSource source, IReadOnlyList<WimImageInfo> kept, Composition composition, ChosenLevel? level, bool isAsBuilt)
    {
        if (composition.Updates == CompositionUpdates.AsPublished || composition.Source is { Length: > 0 })
        {
            return true;
        }

        // Un parc tenu à un build y reste : un support refait au-delà n'apporte rien de ce qui est demandé. Sans niveau connu (numéro KB
        // dont le titre ne dit pas la révision), l'image que cette définition a construite l'a atteint : le contrôle d'avant remplacement l'a vu.
        if (composition.Updates == CompositionUpdates.Build && (level is null ? isAsBuilt : level.IsReachedBy(kept)))
        {
            return false;
        }

        var published = source.Images.Where(i => i.Build is not null).MaxBy(i => (i.InstalledBuild ?? i.Build, i.ServicePackBuild));
        return published is null || kept.Any(k => (k.InstalledBuild ?? k.Build) != (published.InstalledBuild ?? published.Build) || (k.ServicePackBuild ?? 0) < (published.ServicePackBuild ?? 0));
    }

    private async Task<IReadOnlyList<string>> CompareUpdatesAsync(
        Preset preset, CompositionState state, string path, IReadOnlyList<WimImageInfo> images, bool isOurs, string workspace, CompositionCheckOptions options, List<ValidationIssue> issues, CancellationToken cancellationToken)
    {
        var online = preset.Updates.Online;
        var advisor = new UpdateAdvisor(services.Updates);
        var known = isOurs ? state.Updates.Select(u => u.Id).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        var reasons = new List<string>();
        var asked = new Dictionary<string, IReadOnlyList<UpdateAdvice>>(StringComparer.Ordinal);
        foreach (var image in images)
        {
            if (UpdateTarget.From(image) is not { } target)
            {
                continue;
            }

            var read = await ReadUpdatesAsync(path, image.Index, workspace, issues, cancellationToken).ConfigureAwait(false);
            target = (read is null ? target : target.With(read)) with { Chosen = UpdateChoice.Parse(online.Build) };
            var kinds = KindsOf(preset, target);
            var key = $"{target.Name}|{target.Revision}|{read is null}";
            if (read is not null || !asked.TryGetValue(key, out var advices))
            {
                asked[key] = advices = await advisor.AdviseAsync(target, kinds, online.IncludePreviews, options.Refresh ? CatalogRead.Refresh : CatalogRead.Normal, null, cancellationToken).ConfigureAwait(false);
            }

            Check(advices);

            // La révision lue dans l'image prouve la cumulative : une image au-delà de celle choisie la contient, même si son magasin ne la nomme
            // plus. Les autres types n'y laissent pas toujours de trace : l'état les garde, et celle qu'aucune construction n'ajouterait n'est pas une
            // nouveauté (un fichier .wim n'a pas de programme d'installation, le preset peut donner la sienne).
            reasons.AddRange(advices.Where(a => a is { State: UpdateAdviceState.Missing, Update: { } update } && !known.Contains(update.Id)
                    && (a.Kind == UpdateKind.Cumulative ? !(a.Title?.Revision is { } level && image.ServicePackBuild >= level) : options.Wanted?.Contains(update.Id) != false))
                .Select(a => $"Mise à jour publiée : {(a.Title?.Kb is { } kb ? $"KB{kb}" : a.Title?.Short ?? a.Update!.Title)} ({UpdateClassifier.KindLabel(a.Kind)})."));
        }

        return reasons;
    }

    private static List<UpdateKind> KindsOf(Preset preset, UpdateTarget target) =>
    [
        .. UpdateAdvisor.SearchableKinds.Where(k => preset.Updates.Online.Kinds?.Contains(k) == true && UpdateAdvisor.Exists(k, target.Release)
            && UpdateAdvisor.Targets(k, preset.BootImage) != ImageTargets.None),
    ];

    private static void Check(IReadOnlyList<UpdateAdvice> advices)
    {
        if (advices.FirstOrDefault(a => a.State == UpdateAdviceState.Failed) is { } failed)
        {
            // Le catalogue a répondu qu'il n'a pas le build demandé : réessayer plus tard n'y changera rien, la composition est à corriger.
            throw failed.Error is { Kind: CatalogErrorKind.NotPublished } absent
                ? new CompositionException(CompositionOutcomeState.Refused, ComposeIssueCodes.NotPublished, absent.Message, $"Recherche : {absent.Address}", "updates")
                : new CompositionException(CompositionOutcomeState.Unreachable, ComposeIssueCodes.Unreachable, "Catalogue Microsoft Update non lu.", failed.Error?.Message);
        }
    }

    /// <summary>Relit le catalogue Microsoft Update : les recherches suivantes répondent avec ce qui est publié maintenant.</summary>
    /// <param name="preset">Preset adapté.</param>
    /// <param name="images">Éditions de l'image de départ.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="CompositionException">Catalogue non lu : ce qui en a été gardé n'est plus sûr.</exception>
    public async Task RefreshAsync(Preset preset, IReadOnlyList<WimImageInfo> images, CancellationToken cancellationToken)
    {
        var advisor = new UpdateAdvisor(services.Updates);
        foreach (var target in images.Select(UpdateTarget.From).OfType<UpdateTarget>().DistinctBy(t => t.Name))
        {
            Check(await advisor.AdviseAsync(
                target with { Chosen = UpdateChoice.Parse(preset.Updates.Online.Build) }, KindsOf(preset, target), preset.Updates.Online.IncludePreviews, CatalogRead.Refresh, null, cancellationToken).ConfigureAwait(false));
        }
    }

    private async Task<SourceUpdates?> ReadUpdatesAsync(string path, int index, string workspace, List<ValidationIssue> issues, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(LocalPathFileSystem.PathForThisComputer(new WorkspaceLayout(workspace).TempDirectory), $"lecture-{Guid.NewGuid():N}");
        try
        {
            return await WindowsImageReader.ReadUpdatesAsync(LocalPathFileSystem.PathForThisComputer(path), index, folder, services.Inventory, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            if (!issues.Exists(i => i.Code == ComposeIssueCodes.KeptImageUnread))
            {
                issues.Add(Unread(ex.Message));
            }

            return null;
        }
    }

    /// <summary>Paquets de l'image gardée dont le dépôt propose une autre version.</summary>
    private async Task<IReadOnlyList<string>> ComparePackagesAsync(
        Preset preset, CompositionState state, string path, string workspace, List<ValidationIssue> issues, CancellationToken cancellationToken)
    {
        var outdated = await ReadOutdatedAsync(preset, path, workspace, issues, cancellationToken).ConfigureAwait(false);
        var news = outdated.Except(state.HeldPackages, StringComparer.Ordinal).ToList();
        return news.Count == 0 ? []
            : [$"{news.Count.ToString(CultureInfo.InvariantCulture)} paquet(s) mis à jour par les dépôts : {string.Join(", ", news.Take(3).Select(n => n.Replace('=', ' ')))}{(news.Count > 3 ? "…" : ".")}"];
    }

    /// <summary>« nom=version proposée » de chaque paquet installé dont les dépôts de l'image proposent une autre version ; vide pour un installeur sans système.</summary>
    /// <exception cref="CompositionException">Dépôts non lus.</exception>
    public async Task<IReadOnlyList<string>> ReadOutdatedAsync(Preset preset, string path, string workspace, List<ValidationIssue> issues, CancellationToken cancellationToken)
    {
        var local = LocalPathFileSystem.PathForThisComputer(path);
        try
        {
            if (LinuxImageProbe.Read(local, null, cancellationToken) is not { } image || LinuxTargets.Of(image, preset.Linux.Image).FirstOrDefault(t => t.Kind == LinuxTargetKind.Installed) is not { } target)
            {
                return [];
            }

            using var root = await services.LinuxRoots.OpenAsync(local, image, target, cancellationToken).ConfigureAwait(false);
            if (root is null)
            {
                return [];
            }

            if (services.PackageReader is not { } reader)
            {
                throw new CompositionException(CompositionOutcomeState.Refused, ComposeIssueCodes.CannotBuildHere, "Dépôts de l'image illisibles sans système Linux.");
            }

            var installed = await Task.Run(() => LinuxPackageInventory.Read(root, "en", cancellationToken), cancellationToken).ConfigureAwait(false);
            var request = new BuildRequest { SourcePath = path, WorkspaceRoot = workspace, LinuxImage = image, BuildsOnWindows = services.BuildsOnWindows, Timestamp = services.Time.GetLocalNow() };

            // Les dépôts de l'image sont ceux que la construction a laissés : seul son système est ouvert, rien n'y est changé.
            var plain = new Preset { Name = preset.Name, System = PresetSystem.Linux };
            plain.Linux.Image.Variants.AddRange(preset.Linux.Image.Variants);
            if (services.PrepareLinux is { } prepare)
            {
                await prepare(cancellationToken).ConfigureAwait(false);
            }

            var index = await reader.ReadAsync(new LinuxPackageIndexRequest(plain, path, image, request), SecretResolver.Basic, null, null, cancellationToken).ConfigureAwait(false);
            if (index.IsPartial)
            {
                issues.Add(new ValidationIssue(IssueSeverity.Warning, ComposeIssueCodes.KeptImageUnread, "Un dépôt de l'image n'a pas été lu."));
            }

            return [.. installed.Packages.Where(p => !p.IsHeld).Select(p => (p.Name, p.Version, Found: index.Find(p.Name)))
                .Where(p => p.Found is { Version.Length: > 0 } found && found.Version != p.Version)
                .Select(p => $"{p.Name}={p.Found!.Version}").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        }
        catch (Exception ex) when (ex is LinuxHostException or IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            throw new CompositionException(CompositionOutcomeState.Unreachable, ComposeIssueCodes.Unreachable, "Dépôts de l'image non lus.", ex.Message);
        }
    }

    private static ValidationIssue Unread(string reason) =>
        new(IssueSeverity.Warning, ComposeIssueCodes.KeptImageUnread, "Mises à jour de l'image gardée non relues : celles de sa construction comptent.") { Detail = reason };

    private static string ShortPath(string path) => Files.ShortText.Path(path);
}
