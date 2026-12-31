using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;

namespace Ntlike.Core.Downloads.Updates;

/// <summary>Image pour laquelle chercher des mises à jour.</summary>
public sealed record UpdateTarget
{
    public required WindowsRelease Release { get; init; }

    public required ImageArchitecture Architecture { get; init; }

    /// <summary>Révision de l'image (<c>26200.<b>6584</b></c>), si elle est connue.</summary>
    public int? Revision { get; init; }

    /// <summary>Date de création de l'image, si elle est connue.</summary>
    public DateOnly? Date { get; init; }

    /// <summary>Support de cette édition par Microsoft, s'il est connu.</summary>
    public WindowsSupport? Support { get; init; }

    /// <summary>Mise à jour cumulative à atteindre ; null = la plus récente.</summary>
    public UpdateChoice? Chosen { get; init; }

    /// <summary>Mises à jour lues dans l'édition ; null si elle n'a pas été montée.</summary>
    public ImageUpdates? Installed { get; init; }

    /// <summary>Mises à jour lues dans WinRE ; null s'il n'a pas été monté.</summary>
    public ImageUpdates? Recovery { get; init; }

    /// <summary>
    /// Juge désormais la présence d'après le magasin de composants de l'édition : numéro KB des manifestes, révision de la mise à jour
    /// cumulative installée. Seuls les paquets installés de cette architecture comptent.
    /// </summary>
    /// <param name="packages">Paquets de l'édition.</param>
    /// <param name="recovery">Paquets de WinRE, s'il a été lu.</param>
    public UpdateTarget WithInstalledPackages(IEnumerable<ImageCbsPackageInfo> packages, IEnumerable<ImageCbsPackageInfo>? recovery = null)
    {
        var installed = Read(packages);
        return this with { Installed = installed, Recovery = recovery is null ? Recovery : Read(recovery), Revision = installed.Revision ?? Revision };

        ImageUpdates Read(IEnumerable<ImageCbsPackageInfo> from) => new(Name)
        {
            Updates = [.. InstalledUpdate.From(from).Where(u => u.IsInstalled && CbsIdentity.TryParse(u.Identity)?.IsFor(Architecture) == true)],
        };
    }

    /// <summary>Version lue dans le registre de l'image, quand son fichier en laissait plusieurs possibles.</summary>
    public UpdateTarget WithInstalledBuild(int? build) => Release.Candidates.FirstOrDefault(r => r.Build == build) is { } release
        ? this with { Release = release, Support = WindowsSupport.For(release, EditionId) }
        : this;

    /// <summary>Même chose, d'après une lecture déjà faite ; un magasin illisible ne prouve rien.</summary>
    public UpdateTarget With(SourceUpdates source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return WithInstalledBuild(source.InstalledBuild) with
        {
            Installed = source.Edition.Error is null ? source.Edition : null,
            Recovery = source.Recovery is { Error: null } recovery ? recovery : null,
            Revision = source.Edition.Revision ?? Revision,
        };
    }

    /// <summary>Dernier jour de publication accepté, d'après <see cref="Chosen"/>.</summary>
    internal DateOnly? Until { get; init; }

    /// <summary>Image dont les paquets disent si une mise à jour de ce type est présente ; null si elle n'a pas été lue.</summary>
    internal ImageUpdates? PackagesFor(UpdateKind kind) => kind switch
    {
        UpdateKind.SafeOS => Recovery,
        UpdateKind.SetupDynamicUpdate => null,
        _ => Installed,
    };

    /// <summary>Nom affiché (<c>Windows 11 25H2 x64</c>).</summary>
    public string Name => Release.Name + " " + ArchitectureText(Architecture);

    /// <summary>
    /// Nom de dossier (<c>Windows11-25H2-x64</c>, <c>Server2022-x64</c>) ; le build de la base quand la version n'est pas certaine
    /// (<c>Windows10-19041-x64</c>).
    /// </summary>
    public string FolderName => (Release.Family switch
    {
        WindowsFamily.Windows10 => "Windows10-",
        WindowsFamily.Windows11 => "Windows11-",
        _ => "Server",
    } + (Release.Candidates.Count > 0 ? Release.Build.ToString(CultureInfo.InvariantCulture) : Release.Label) + "-" + ArchitectureText(Architecture)).Replace(' ', '-');

    /// <summary>
    /// Autres dossiers qui peuvent avoir déjà ces mises à jour : celui du build de la base, puis ceux des versions qui la partagent. Lire le registre de
    /// l'image change le nom de sa version, pas les fichiers qu'il lui faut. Une édition LTSC a les siens.
    /// </summary>
    internal IReadOnlyList<string> OtherFolderNames => WindowsReleases.RangeOf(Release) is { } range && !WindowsSupport.IsLongTerm(EditionId)
        ? [.. new[] { range }.Concat(range.Candidates).Select(r => (this with { Release = r }).FolderName).Where(n => n != FolderName)]
        : [];

    /// <summary>Identifiant d'édition, dont dépend la fin du support.</summary>
    internal string? EditionId { get; init; }

    /// <summary>Cible d'une édition ; null si sa version ou son architecture n'est pas connue.</summary>
    public static UpdateTarget? From(WimImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return WindowsReleases.Of(image) is { } release
            && image.Architecture is ImageArchitecture.Amd64 or ImageArchitecture.Arm64 or ImageArchitecture.X86
            ? new UpdateTarget
            {
                Release = release,
                Architecture = image.Architecture,
                Revision = image.ServicePackBuild,
                Date = image.Created is { } created ? DateOnly.FromDateTime(created) : null,
                Support = WindowsSupport.For(release, image.EditionId),
                EditionId = image.EditionId,
            }
            : null;
    }

    internal static string ArchitectureText(ImageArchitecture architecture) => architecture switch
    {
        ImageArchitecture.Amd64 => "x64",
        ImageArchitecture.Arm64 => "arm64",
        ImageArchitecture.X86 => "x86",
        _ => "?",
    };
}

/// <summary>Mise à jour cumulative choisie : une révision de Windows, ou un numéro KB.</summary>
/// <param name="Build">Build, s'il est donné (<c><b>26100</b>.4349</c>).</param>
/// <param name="Revision">Révision (<c>26100.<b>4349</b></c>) ; null si un article est donné.</param>
/// <param name="Kb">Article ; null si une révision est donnée.</param>
public sealed partial record UpdateChoice(int? Build, int? Revision, int? Kb)
{
    [GeneratedRegex(@"^(?:10\.0\.)?(\d{4,5})\.(\d{1,6})$", RegexOptions.CultureInvariant)]
    private static partial Regex BuildText();

    [GeneratedRegex(@"^KB\s?(\d{6,8})$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ArticleText();

    /// <summary>Lit <c>26100.4349</c>, <c>10.0.26100.4349</c> ou <c>KB5060842</c> ; null si le texte est vide ou n'en est pas un.</summary>
    public static UpdateChoice? Parse(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        return BuildText().Match(value) is { Success: true } build
                ? new UpdateChoice(int.Parse(build.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(build.Groups[2].Value, CultureInfo.InvariantCulture), null)
            : ArticleText().Match(value) is { Success: true } article ? new UpdateChoice(null, null, int.Parse(article.Groups[1].Value, CultureInfo.InvariantCulture))
            : null;
    }

    /// <summary>Le titre est celui de cette mise à jour.</summary>
    public bool Is(UpdateTitle title)
    {
        ArgumentNullException.ThrowIfNull(title);
        return Kb is { } kb ? title.Kb == kb : title.Revision == Revision;
    }

    public override string ToString() => Kb is { } kb ? $"KB{kb}" : string.Create(CultureInfo.InvariantCulture, $"{Build}.{Revision}");
}

/// <summary>Place d'une mise à jour par rapport à l'image.</summary>
public enum UpdateAdviceState
{
    /// <summary>À ajouter.</summary>
    Missing,

    /// <summary>Déjà contenue dans l'image.</summary>
    Included,

    /// <summary>Rien dans le catalogue pour cette version.</summary>
    NotFound,

    /// <summary>Recherche impossible.</summary>
    Failed,
}

/// <summary>Conseil pour un type de mise à jour.</summary>
public sealed record UpdateAdvice
{
    public required UpdateKind Kind { get; init; }

    public required UpdateAdviceState State { get; init; }

    /// <summary>La date suggère que le paquet pourrait être présent, sans preuve suffisante.</summary>
    public bool NeedsVerification { get; init; }

    /// <summary>Mise à jour trouvée (à ajouter, ou déjà contenue).</summary>
    public CatalogUpdate? Update { get; init; }

    /// <summary>Titre analysé de <see cref="Update"/>.</summary>
    public UpdateTitle? Title { get; init; }

    /// <summary>Date de la réponse du catalogue ; null en cas d'échec.</summary>
    public DateTimeOffset? ReadAt { get; init; }

    /// <summary>Pile de maintenance : plus petite révision d'une cumulative au moins aussi récente ; une image de ce niveau l'a déjà.</summary>
    internal int? CoveredFrom { get; init; }

    /// <summary>Raison d'un échec.</summary>
    public UpdateCatalogException? Error { get; init; }

    /// <summary>Recherche à ouvrir dans le navigateur.</summary>
    public required string Address { get; init; }
}

/// <summary>
/// Mises à jour à avoir pour une image, d'après les titres du catalogue Microsoft Update : cumulative, .NET Framework, pile de
/// maintenance, Safe OS (WinRE), programme d'installation (support).
/// </summary>
public sealed class UpdateAdvisor(IUpdateCatalog catalog)
{
    /// <summary>Pages lues au plus pour une recherche.</summary>
    private const int MaxPages = 4;

    /// <summary>Même chose pour un build choisi, qui peut dater de plusieurs années.</summary>
    private const int MaxChosenPages = 20;

    /// <summary>Types proposés, dans l'ordre d'affichage.</summary>
    public static IReadOnlyList<UpdateKind> Kinds { get; } =
        [UpdateKind.Cumulative, UpdateKind.DotNet, UpdateKind.ServicingStack, UpdateKind.SafeOS, UpdateKind.SetupDynamicUpdate];

    /// <summary>Types que l'on peut aussi demander, jamais proposés d'office.</summary>
    public static IReadOnlyList<UpdateKind> OptionalKinds { get; } = [UpdateKind.Oobe];

    /// <summary>Tous les types que le catalogue permet de chercher.</summary>
    public static IReadOnlyList<UpdateKind> SearchableKinds { get; } = [.. Kinds, .. OptionalKinds];

    /// <summary>
    /// Images d'un paquet de ce type parmi celles que le preset traite. Vide : le paquet ne servirait à rien avec ces réglages.
    /// </summary>
    public static ImageTargets Targets(UpdateKind kind, BootImageOptions? boot)
    {
        var processed = ImageTargets.Install;
        if (boot is { Enabled: true })
        {
            processed |= (boot.ProcessWinPE ? ImageTargets.BootWinPE : ImageTargets.None) | (boot.ProcessSetup ? ImageTargets.BootSetup : ImageTargets.None);
        }

        if (boot is { ServiceWinRE: true })
        {
            processed |= ImageTargets.WinRE;
        }

        return kind == UpdateKind.SetupDynamicUpdate ? ImageTargets.Install : UpdateClassifier.ApplicableTargets(kind) & processed;
    }

    /// <summary>
    /// Types utiles à une version : la pile de maintenance n'est plus un paquet séparé depuis Windows 11 et Windows Server 2022 ;
    /// les mises à jour dynamiques n'existent pas avant Windows 10.
    /// </summary>
    public static bool Exists(UpdateKind kind, WindowsRelease release)
    {
        ArgumentNullException.ThrowIfNull(release);
        return kind switch
        {
            UpdateKind.ServicingStack => release.Build < 20348,
            UpdateKind.SafeOS or UpdateKind.SetupDynamicUpdate => release.Build >= 10240,
            UpdateKind.Oobe => release is { Family: WindowsFamily.Windows11, Build: >= 22000 },
            _ => Kinds.Contains(kind),
        };
    }

    /// <summary>Texte cherché dans le catalogue.</summary>
    public static string Query(UpdateKind kind, WindowsRelease release, ImageArchitecture architecture) => Query(kind, Family(release).First(), architecture, withVersion: true);

    /// <summary>Cherche les mises à jour, une recherche après l'autre. Un échec est porté par son conseil.</summary>
    /// <param name="target">Image.</param>
    /// <param name="kinds">Types cherchés ; ceux qui n'existent pas pour cette version sont omis.</param>
    /// <param name="includePreviews">Accepte les préversions.</param>
    /// <param name="read">Origine acceptée.</param>
    /// <param name="progress">Type en cours de recherche.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task<IReadOnlyList<UpdateAdvice>> AdviseAsync(
        UpdateTarget target,
        IEnumerable<UpdateKind>? kinds = null,
        bool includePreviews = false,
        CatalogRead read = CatalogRead.Normal,
        IProgress<UpdateKind>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var wanted = (kinds ?? Kinds).ToHashSet();
        var advices = new List<UpdateAdvice>();
        IReadOnlyList<Candidate> cumulatives = [];
        UpdateCatalogException? unreachable = null;
        var chosenReading = new Reading();
        if (target.Chosen is { } chosen)
        {
            // Les autres types s'arrêtent à la date de la mise à jour cumulative choisie : sans elle, rien ne peut être proposé.
            progress?.Report(UpdateKind.Cumulative);
            try
            {
                cumulatives = await FindAsync(UpdateKind.Cumulative, target, includePreviews: true, read, chosenReading, cancellationToken).ConfigureAwait(false);
                unreachable = cumulatives.Count > 0 ? null
                    : new UpdateCatalogException(CatalogErrorKind.NotPublished, $"Le catalogue n'a pas {chosen} pour {target.Name}.", catalog.SearchAddress(Query(UpdateKind.Cumulative, target.Release, target.Architecture)));
            }
            catch (UpdateCatalogException ex)
            {
                unreachable = ex;
            }

            target = target with { Until = cumulatives.FirstOrDefault()?.Update.Date };
        }

        foreach (var kind in SearchableKinds.Where(k => wanted.Contains(k) && Exists(k, target.Release)))
        {
            var address = catalog.SearchAddress(Query(kind, target.Release, target.Architecture));
            if (unreachable is not null)
            {
                advices.Add(new UpdateAdvice { Kind = kind, State = UpdateAdviceState.Failed, Error = unreachable, Address = address });
                continue;
            }

            progress?.Report(kind);
            var reading = new Reading();
            try
            {
                var isChosen = target.Chosen is not null && kind == UpdateKind.Cumulative;
                reading = isChosen ? chosenReading : reading;
                var found = isChosen ? cumulatives : await FindAsync(kind, target, includePreviews, read, reading, cancellationToken).ConfigureAwait(false);
                if (kind == UpdateKind.Cumulative)
                {
                    cumulatives = found;
                }

                advices.Add(found.Count == 0
                    ? new UpdateAdvice { Kind = kind, State = UpdateAdviceState.NotFound, ReadAt = reading.Oldest, Address = address }
                    : Judge(kind, found[0], target, CoveredFrom(kind, found[0], cumulatives), reading.Oldest, address));
            }
            catch (UpdateCatalogException ex)
            {
                // Catalogue injoignable : inutile d'attendre un nouvel échec pour chaque type.
                unreachable = ex.Kind == CatalogErrorKind.Network ? ex : null;
                advices.Add(new UpdateAdvice { Kind = kind, State = UpdateAdviceState.Failed, Error = ex, Address = address });
            }
        }

        return advices;
    }

    /// <summary>
    /// Conseils tirés du cache, quel que soit son âge, et des réponses gardées avec les fichiers : la plus récente des deux l'emporte. Un
    /// type jamais cherché reste en échec (<see cref="CatalogErrorKind.NotCached"/>).
    /// </summary>
    internal async Task<IReadOnlyList<UpdateAdvice>> RecallAsync(
        UpdateTarget target, IReadOnlyList<UpdateKind> kinds, bool includePreviews, IReadOnlyList<StoredAnswer> answers, CancellationToken cancellationToken)
    {
        var cached = await AdviseAsync(target, kinds, includePreviews, CatalogRead.CacheOnly, null, cancellationToken).ConfigureAwait(false);
        return cached.Select(advice =>
        {
            var answer = answers
                .Where(a => a.Kind == advice.Kind && a.Chosen == target.Chosen?.ToString() && (a.Previews == includePreviews || includePreviews || a.Update is null || !UpdateTitle.Parse(a.Update.Title, a.Update.Products).IsPreview))
                .OrderByDescending(a => a.Previews == includePreviews)
                .FirstOrDefault();
            return answer is null || answer.ReadAt <= advice.ReadAt ? advice : Judge(answer, target, advice.Address);
        }).ToList();
    }

    private static UpdateAdvice Judge(StoredAnswer answer, UpdateTarget target, string address)
    {
        if (answer.Update is not { } update)
        {
            return new UpdateAdvice { Kind = answer.Kind, State = UpdateAdviceState.NotFound, ReadAt = answer.ReadAt, Address = address };
        }

        // Une réponse peut provenir d'une autre image. Seul le résultat de la recherche est réutilisable.
        var candidate = new Candidate(update, UpdateTitle.Parse(update.Title, update.Products));

        // Les anciens dossiers ne gardent que le verdict : il vaut pour une image au moins aussi à jour que la leur.
        var coveredFrom = answer.Kind == UpdateKind.ServicingStack ? answer.CoveredFrom ?? (answer.WasIncluded ? answer.ImageRevision : null) : null;
        return Judge(answer.Kind, candidate, target, coveredFrom, answer.ReadAt, address);
    }

    private static UpdateAdvice Judge(
        UpdateKind kind, Candidate best, UpdateTarget target, int? coveredFrom, DateTimeOffset? readAt, string address)
    {
        var packages = target.PackagesFor(kind);
        var included = packages is { Error: null }
            ? IsInstalled(kind, best, packages, target, coveredFrom)
            : IsIncluded(kind, best, target, coveredFrom);
        return new UpdateAdvice
        {
            Kind = kind,
            Update = best.Update,
            Title = best.Title,
            State = included ? UpdateAdviceState.Included : UpdateAdviceState.Missing,
            // Un magasin où ce type de paquet n'a pas de numéro connu ne prouve pas l'absence.
            NeedsVerification = !included && packages?.Updates.Any(u => u.Kind == kind && u.Kb is not null) != true && target.Date >= best.Update.Date
                && !(kind == UpdateKind.Cumulative && best.Title.Revision.HasValue && target.Revision is > 0),
            CoveredFrom = coveredFrom,
            ReadAt = readAt,
            Address = address,
        };
    }

    private static int? CoveredFrom(UpdateKind kind, Candidate best, IReadOnlyList<Candidate> cumulatives) =>
        kind == UpdateKind.ServicingStack && best.Update.Date is { } date ? cumulatives.Where(c => c.Update.Date >= date).Min(c => c.Title.Revision) : null;

    /// <summary>Mises à jour possibles, la meilleure d'abord.</summary>
    private async Task<IReadOnlyList<Candidate>> FindAsync(
        UpdateKind kind, UpdateTarget target, bool includePreviews, CatalogRead read, Reading reading, CancellationToken cancellationToken)
    {
        foreach (var release in Family(target.Release).OrderByDescending(r => r.Build == target.Chosen?.Build && target.Release.Candidates.Contains(r)))
        {
            foreach (var withVersion in release.Build is 10240 or 22000 ? new[] { true, false } : [true])
            {
                var found = await SearchAsync(Query(kind, release, target.Architecture, withVersion), kind, release, target, includePreviews, read, reading, cancellationToken)
                    .ConfigureAwait(false);
                if (found.Count > 0)
                {
                    return found;
                }
            }
        }

        return [];
    }

    private async Task<IReadOnlyList<Candidate>> SearchAsync(
        string query,
        UpdateKind kind,
        WindowsRelease release,
        UpdateTarget target,
        bool includePreviews,
        CatalogRead read,
        Reading reading,
        CancellationToken cancellationToken)
    {
        var limits = new[] { target.Support?.IntegrableUntil, target.Until }.OfType<DateOnly>().ToList();
        DateOnly? until = limits.Count > 0 ? limits.Min() : null;
        var chosen = kind == UpdateKind.Cumulative ? target.Chosen : null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<Candidate>();
        var last = DateOnly.MaxValue;
        var sorted = true;
        for (var page = 1; page <= (target.Chosen is null ? MaxPages : MaxChosenPages); page++)
        {
            CatalogSearchPage results;
            try
            {
                results = await catalog.SearchAsync(query, page, read, cancellationToken).ConfigureAwait(false);
            }
            catch (UpdateCatalogException) when (page > 1 && found.Count > 0)
            {
                break;
            }

            reading.Add(results.ReadAt);
            var added = 0;
            foreach (var update in results.Updates.Where(u => seen.Add(u.Id)))
            {
                added++;
                var date = update.Date ?? last;
                sorted &= date <= last;
                last = date;
                var title = UpdateTitle.Parse(update.Title, update.Products);
                if (title.Kind == kind && title.IsFor(release, target.Architecture) && chosen?.Is(title) != false && (includePreviews || !title.IsPreview) && !(update.Date > until))
                {
                    found.Add(new Candidate(update, title));
                }
            }

            // Résultats du plus récent au plus ancien : la première page qui convient suffit.
            if (!results.HasMore || added == 0 || (found.Count > 0 && sorted))
            {
                break;
            }
        }

        return found
            .OrderByDescending(c => c.Update.Date)
            .ThenByDescending(c => c.Title.Month, StringComparer.Ordinal)
            .ThenByDescending(c => c.Title.Revision)
            .ThenByDescending(c => c.Title.Kb)
            .ToList();
    }

    /// <summary>Présence d'après les paquets lus dans l'image : ce qui n'y est pas manque, sans doute possible.</summary>
    private static bool IsInstalled(UpdateKind kind, Candidate best, ImageUpdates packages, UpdateTarget target, int? coveredFrom) =>
        packages.Find(kind, best.Title.Kb, [], best.Title.Revision) is not null || (kind == UpdateKind.ServicingStack && IsIncluded(kind, best, target, coveredFrom));

    private static bool IsIncluded(UpdateKind kind, Candidate best, UpdateTarget target, int? coveredFrom)
    {
        if (kind == UpdateKind.Cumulative && best.Title.Revision is { } revision && target.Revision is { } current && current > 0)
        {
            return current >= revision;
        }

        // Une cumulative au moins aussi récente que la pile de maintenance est déjà dans l'image : la pile aussi.
        return target.Revision is { } level && level > 0 && coveredFrom <= level;
    }

    /// <summary>
    /// Versions servies par les mêmes mises à jour, la version demandée d'abord : le catalogue ne nomme pas toujours les versions
    /// activées par un petit paquet au-dessus d'une autre. Quand le fichier de l'image en laisse plusieurs possibles, la plus récente d'abord : c'est
    /// elle qui reçoit encore des mises à jour, et elles servent toutes les autres.
    /// </summary>
    private static IEnumerable<WindowsRelease> Family(WindowsRelease release)
    {
        if (release.Candidates.Count > 0)
        {
            return release.Candidates.Reverse();
        }

        int[] shared = release switch
        {
            { Family: WindowsFamily.Windows11, Build: 26300 or 26200 } => [26200, 26100],
            { Family: WindowsFamily.Windows11, Build: 22631 } => [22621],
            { Family: WindowsFamily.Windows10, Build: >= 19041 and <= 19045 } => [19045, 19044, 19043, 19042, 19041],
            { Family: WindowsFamily.Windows10, Build: 18363 } => [18362],
            _ => [],
        };
        return new[] { release }.Concat(shared.Where(b => b != release.Build).Select(b => WindowsReleases.Find(b, isServer: false)).OfType<WindowsRelease>());
    }

    /// <summary>Version de base des mises à jour d'une version : la même pour toutes celles que les mêmes fichiers servent.</summary>
    internal static WindowsRelease ServicedAs(WindowsRelease release) => Family(release).MinBy(r => r.Build)!;

    private static string Query(UpdateKind kind, WindowsRelease release, ImageArchitecture architecture, bool withVersion)
    {
        var system = release switch
        {
            { Family: WindowsFamily.Server, Build: 26100 or 25398 or 20348 } => "Microsoft server operating system version " + UpdateTitle.VersionToken(release),
            { Family: WindowsFamily.Server } => "Windows Server " + UpdateTitle.VersionToken(release),
            _ => release.FamilyName + (withVersion ? " version " + release.Label : string.Empty),
        };
        var legacy = release.Build < 10240;
        var name = kind switch
        {
            UpdateKind.Cumulative => legacy ? "Security Monthly Quality Rollup" : "-Dynamic Cumulative Update",
            UpdateKind.DotNet => legacy ? "Security and Quality Rollup for .NET Framework" : "Cumulative Update for .NET Framework",
            UpdateKind.ServicingStack => "Servicing Stack Update",
            UpdateKind.Oobe => "Out of Box Experience",
            UpdateKind.SafeOS => release.Family == WindowsFamily.Windows10 ? "Dynamic Update" : "Safe OS Dynamic Update",
            _ => release.Family == WindowsFamily.Windows10 ? "Dynamic Update" : "Setup Dynamic Update",
        };
        return $"{name} for {system} for {(architecture == ImageArchitecture.Arm64 ? "Arm64" : UpdateTarget.ArchitectureText(architecture))}";
    }

    /// <summary>Date de la plus ancienne page lue.</summary>
    private sealed class Reading
    {
        public DateTimeOffset? Oldest { get; private set; }

        public void Add(DateTimeOffset date) => Oldest = Oldest is { } known && known <= date ? known : date;
    }

    private sealed record Candidate(CatalogUpdate Update, UpdateTitle Title);
}
