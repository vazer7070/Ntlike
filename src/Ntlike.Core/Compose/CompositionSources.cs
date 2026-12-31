using System.Globalization;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Compose;

/// <summary>Image de départ d'une composition, sur le disque ou à télécharger.</summary>
internal sealed record CompositionSource
{
    public required CompositionBase Base { get; init; }

    /// <summary>Fichier ou dossier à ouvrir, présent ou à venir.</summary>
    public required string Path { get; init; }

    public bool IsPresent { get; init; }

    public long? Size { get; init; }

    public DownloadableImage? Windows { get; init; }

    public LinuxDownload? Linux { get; init; }

    public LinuxImageInfo? LinuxImage { get; init; }

    /// <summary>Éditions lues, ou annoncées par le catalogue tant que l'image n'est pas là.</summary>
    public IReadOnlyList<WimImageInfo> Images { get; init; } = [];

    /// <summary>Version annoncée (<c>26200.6584</c>, <c>24.04</c>).</summary>
    public string? Version { get; init; }

    /// <summary>Build et révision de la mise à jour cumulative choisie, quand la composition en choisit une et que son niveau est connu.</summary>
    public ChosenLevel? Level { get; init; }

    public IReadOnlyList<ValidationIssue> Issues { get; init; } = [];

    /// <summary>Fichiers qui seront là après le téléchargement.</summary>
    public IReadOnlyList<string> Expected => Windows?.Format == DownloadFormat.Esd
        ? [WinPath.Combine(Path, "setup.exe"), WinPath.Combine(Path, "sources", "install.wim"), WinPath.Combine(Path, "sources", "boot.wim")]
        : [Path];
}

/// <summary>Refus d'une demande, avec sa raison.</summary>
internal sealed class CompositionException(CompositionOutcomeState state, string code, string message, string? detail = null, string? path = null) : Exception(message)
{
    public CompositionOutcomeState State { get; } = state;

    public ValidationIssue Issue { get; } = new(IssueSeverity.Error, code, message) { Detail = detail, Path = path };
}

/// <summary>Trouve l'image de départ : dernière publication d'une version, ou fichier du disque.</summary>
internal sealed class CompositionSources(ComposeServices services)
{
    private const string EnglishMedia = "en-US";

    public async Task<CompositionSource> FindAsync(Composition composition, string workspace, bool refresh, CancellationToken cancellationToken)
    {
        if (composition.Source is not { Length: > 0 })
        {
            return composition.System == PresetSystem.Linux
                ? await FindLinuxAsync(composition, workspace, refresh, cancellationToken).ConfigureAwait(false)
                : await FindWindowsAsync(composition, workspace, refresh, cancellationToken).ConfigureAwait(false);
        }

        var source = await Task.Run(() => FromDisk(composition, cancellationToken), cancellationToken).ConfigureAwait(false);
        return composition.System == PresetSystem.Windows ? source with { Level = await LevelOfAsync(composition, source.Images, cancellationToken).ConfigureAwait(false) } : source;
    }

    /// <summary>
    /// Niveau de la mise à jour cumulative choisie : écrit dans la composition (<c>26200.8037</c>), ou lu dans le titre que le catalogue donne
    /// à son numéro KB. Null si la composition n'en choisit pas, ou si le catalogue ne le dit pas (titres de Windows 10, catalogue muet : la
    /// recherche des mises à jour le dira).
    /// </summary>
    private async Task<ChosenLevel?> LevelOfAsync(Composition composition, IReadOnlyList<WimImageInfo> images, CancellationToken cancellationToken)
    {
        if (ChosenLevel.Of(composition) is { } written)
        {
            return written;
        }

        if (composition.Updates != CompositionUpdates.Build || UpdateChoice.Parse(composition.Build) is not { Kb: not null } chosen
            || images.FirstOrDefault(i => i.Build is not null && UpdateTarget.From(i) is not null) is not { } image)
        {
            return null;
        }

        var advices = await new UpdateAdvisor(services.Updates)
            .AdviseAsync(UpdateTarget.From(image)! with { Chosen = chosen }, [UpdateKind.Cumulative], includePreviews: true, CatalogRead.Normal, null, cancellationToken).ConfigureAwait(false);
        return advices.FirstOrDefault(a => a.Kind == UpdateKind.Cumulative)?.Title?.Revision is { } revision ? new ChosenLevel(image.InstalledBuild ?? image.Build!.Value, revision) : null;
    }

    /// <summary>Relit l'image une fois sur le disque.</summary>
    public CompositionSource Read(CompositionSource source, string path, Composition composition, CancellationToken cancellationToken)
    {
        var local = LocalPathFileSystem.PathForThisComputer(path);
        try
        {
            if (composition.System == PresetSystem.Linux)
            {
                return source with
                {
                    Path = path,
                    IsPresent = true,
                    LinuxImage = LinuxImageProbe.Read(local, null, cancellationToken)
                        ?? throw new CompositionException(CompositionOutcomeState.Refused, ComposeIssueCodes.InvalidSource, $"Ce n'est pas une image Linux : {ShortText.Path(path)}", path: "source"),
                };
            }

            var build = source.Windows is { } published ? published.WindowsBuild : ImageLibrary.BuildOf(local);
            return source with { Path = path, IsPresent = true, Images = [.. WindowsImageReader.ReadEditions(local).Select(i => i.WithInstalledBuild(build))] };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            throw new CompositionException(CompositionOutcomeState.Refused, ComposeIssueCodes.InvalidSource, $"Image illisible : {ShortText.Path(path)}", ex.Message, "source");
        }
    }

    private CompositionSource FromDisk(Composition composition, CancellationToken cancellationToken)
    {
        var path = composition.Source!.Trim().Trim('"');
        if (services.Files.GetStamp(path) is not { } stamp)
        {
            throw new CompositionException(CompositionOutcomeState.Refused, ComposeIssueCodes.InvalidSource, $"Image introuvable : {ShortText.Path(path)}", path: "source");
        }

        var identity = string.Create(CultureInfo.InvariantCulture, $"{path}|{stamp.Bytes}|{stamp.Modified:O}|{stamp.Files}");
        var read = Read(new CompositionSource { Base = new CompositionBase(identity, WinPath.GetFileName(WinPath.Normalize(path))), Path = path, Size = stamp.Bytes }, path, composition, cancellationToken);
        return read with { Version = read.LinuxImage?.Version ?? VersionOf(read.Images) };
    }

    private async Task<CompositionSource> FindLinuxAsync(Composition composition, string workspace, bool refresh, CancellationToken cancellationToken)
    {
        try
        {
            var system = services.LinuxCatalogs.FindSystem(composition.Distribution!) is { IsListed: true } listed ? listed
                : throw NotPublished($"Distribution inconnue : {ShortText.Cut(composition.Distribution!)}", "Identifiants : ntlike download list --families", "distribution");
            if (refresh)
            {
                await RefreshAsync(system.Id, composition.Version, cancellationToken).ConfigureAwait(false);
            }

            var words = new[] { composition.Variant?.Trim(), composition.Architecture == ImageArchitecture.Amd64 ? null : ImageArchitectures.Tag(composition.Architecture) };
            var id = $"{system.Id}/{composition.Version?.Trim()}/{string.Join('-', words.Where(w => !string.IsNullOrWhiteSpace(w)))}".TrimEnd('/');
            var found = await services.LinuxCatalogs.FindAsync(id, cancellationToken).ConfigureAwait(false)
                ?? throw NotPublished($"{ShortText.Cut(composition.SystemText)} : image introuvable chez son éditeur.", id, "version");
            var file = await services.LinuxCatalogs.ResolveAsync(found, cancellationToken).ConfigureAwait(false);
            var library = new ImageLibrary(services.ImagesFolder(workspace));
            var item = library.List().FirstOrDefault(i => i.Entry is { Linux: { } known } entry && known.Id == file.Id
                && (file.Checksum is null ? entry.Address == file.Address : string.Equals(entry.Expected, file.Checksum, StringComparison.OrdinalIgnoreCase)));
            var source = new CompositionSource
            {
                Base = new CompositionBase($"{file.Id}|{file.Checksum ?? file.Size?.ToString(CultureInfo.InvariantCulture)}", $"{file.Name}, {file.FileName}"),
                Path = item?.Path ?? Path.Combine(library.Folder, file.FileName),
                Size = file.ShownSize,
                Linux = file,
                Version = file.Version,
            };
            return item is { State: LibraryState.Ready } ? await Task.Run(() => Read(source, item.Path, composition, cancellationToken), cancellationToken).ConfigureAwait(false) : source;
        }
        catch (DownloadException ex)
        {
            throw Unreachable(ex);
        }
    }

    private async Task RefreshAsync(string system, string? version, CancellationToken cancellationToken)
    {
        var versions = await services.LinuxCatalogs.GetVersionsAsync(system, refresh: true, cancellationToken).ConfigureAwait(false);
        var wanted = string.IsNullOrWhiteSpace(version) ? versions.Default : versions.Versions.FirstOrDefault(v => LinuxDownloadService.IsNamed(v, version));
        var errors = versions.Errors;
        if (wanted is not null)
        {
            errors = [.. errors, .. (await services.LinuxCatalogs.GetFilesAsync(system, wanted.Version, refresh: true, cancellationToken).ConfigureAwait(false)).Errors];
        }

        // Une page gardée d'avant ne dit pas ce qui vient d'être publié.
        if (errors.Count > 0)
        {
            throw new CompositionException(CompositionOutcomeState.Unreachable, ComposeIssueCodes.Unreachable, "Publications de la distribution non lues.", errors[0]);
        }
    }

    private async Task<CompositionSource> FindWindowsAsync(Composition composition, string workspace, bool refresh, CancellationToken cancellationToken)
    {
        var query = new DownloadQuery { Version = composition.Version, Architecture = composition.Architecture, Evaluation = IsEvaluation(composition) };
        DownloadCatalog catalog;
        try
        {
            catalog = await services.Catalogs.LoadAsync(composition.Family, query, refresh, cancellationToken).ConfigureAwait(false);
        }
        catch (DownloadException ex)
        {
            throw Unreachable(ex);
        }

        var published = catalog.Find(query).Where(i => i.IsDownloadable).ToList();

        // Le catalogue muet d'une version plus ancienne que la dernière trouvée ne change rien au choix.
        var last = published.Select(i => DownloadCatalog.ReleaseOrder(composition.Family, i.Version)).DefaultIfEmpty(0).Max();
        var errors = (IsEvaluation(composition) ? catalog.Catalogs.Concat(catalog.Evaluations) : catalog.Catalogs)
            .Where(c => c.Error is not null && (c.Version is null
                || (string.IsNullOrWhiteSpace(composition.Version) ? DownloadCatalog.ReleaseOrder(composition.Family, c.Version) >= last : c.Version.Equals(composition.Version.Trim(), StringComparison.OrdinalIgnoreCase))))
            .Select(c => c.Error!).Distinct().ToList();
        if (published.Count == 0)
        {
            throw errors.Count > 0
                ? new CompositionException(CompositionOutcomeState.Unreachable, ComposeIssueCodes.Unreachable, $"Catalogue de {composition.SystemText} non lu.", errors[0])
                : NotPublished($"{composition.SystemText} {ImageArchitectures.Tag(composition.Architecture)} n'est pas proposé par Microsoft.", catalog.Versions.Count == 0 ? null : "Versions : " + string.Join(", ", catalog.Versions.Select(v => v.Version)), "version");
        }

        // Une édition donnée par son index n'est pas nommée par le catalogue : elle sera cherchée dans l'image.
        var named = composition.Editions.Where(e => !int.TryParse(e, NumberStyles.None, CultureInfo.InvariantCulture, out _)).Select(e => e.Trim()).ToList();
        var suited = published.Where(i => i.Editions.Count == 0 || named.TrueForAll(e => Holds(i, e))).ToList();
        if (suited.Count == 0)
        {
            throw NotPublished($"Aucune image de {composition.SystemText} ne réunit : {ShortText.Cut(string.Join(", ", named), 60)}",
                "Éditions proposées :\n" + string.Join('\n', published.Select(i => string.Join(", ", i.Editions)).Distinct()), "editions");
        }

        // Un build choisi ne s'atteint que d'un support qui ne l'a pas dépassé : le plus récent de ceux-là. Quand le catalogue n'en propose
        // plus, celui qui est encore dans la bibliothèque sert : l'image gardée en vient, et elle ne se refait pas au-delà de son build.
        var library = new ImageLibrary(services.ImagesFolder(workspace));
        var level = await LevelOfAsync(composition, Announced(DownloadCatalog.Newest(suited)[0], composition), cancellationToken).ConfigureAwait(false);
        if (level is not null)
        {
            var within = suited.Where(i => level.Holds(i.Build)).ToList();
            if (within.Count == 0)
            {
                // Dans la langue que le catalogue donnerait : une autre ferait ajouter la langue demandée à un support qui l'a déjà ailleurs.
                var latest = DownloadCatalog.Newest(suited);
                var usual = (latest.FirstOrDefault(i => i.Language.Equals(composition.Language, StringComparison.OrdinalIgnoreCase)) ?? latest.FirstOrDefault(i => i.Language.Equals(EnglishMedia, StringComparison.OrdinalIgnoreCase)))?.Language;
                within = [.. library.List().Where(i => i.State == LibraryState.Ready).Select(i => i.Entry?.Image).OfType<DownloadableImage>()
                    .Where(i => i.Family == composition.Family && query.Matches(i) && i.Language.Equals(usual, StringComparison.OrdinalIgnoreCase)
                        && MediaCatalogParser.BuildKey(i.Build).Build == level.Build && level.Holds(i.Build) && (i.Editions.Count == 0 || named.TrueForAll(e => Holds(i, e))))];
            }

            suited = within.Count > 0 ? within : suited;
        }

        var newest = DownloadCatalog.Newest(suited).OrderBy(i => i.EditionFamily).ToList();
        var language = composition.Language!;
        var image = newest.Find(i => i.Language.Equals(language, StringComparison.OrdinalIgnoreCase))
            ?? newest.Find(i => i.Language.Equals(EnglishMedia, StringComparison.OrdinalIgnoreCase))
            ?? throw NotPublished($"{composition.SystemText} n'est pas proposé en {language}.", "Langues : " + string.Join(", ", newest.Select(i => i.Language).Distinct().Order(StringComparer.Ordinal)), "languages");
        var issues = new List<ValidationIssue>();
        if (!image.Language.Equals(language, StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new ValidationIssue(IssueSeverity.Warning, ComposeIssueCodes.LanguageAdded, $"Support publié en {image.Language} seulement : {language} y sera ajouté.") { Path = "languages" });
        }

        if (errors.Count > 0)
        {
            // Le catalogue gardé ne dit pas ce qui vient d'être publié.
            throw new CompositionException(CompositionOutcomeState.Unreachable, ComposeIssueCodes.Unreachable, $"Catalogue de {composition.SystemText} non relu.", errors[0]);
        }

        var item = library.List().FirstOrDefault(i => i.Entry?.IsSameFile(image) == true);
        var folder = Path.Combine(library.Folder, image.BaseName);
        var source = new CompositionSource
        {
            Base = new CompositionBase(image.Sha256 ?? image.Sha1 ?? $"{image.Id}|{image.Address}", $"{image.Name} {image.Language}{(image.EvaluationDays is null ? null : " (évaluation)")}{(image.Build is null ? null : ", " + image.Build)}"),
            Path = item?.Path ?? (image.Format == DownloadFormat.Esd ? folder : folder + ".iso"),
            Size = image.Size,
            Windows = image,
            Images = Announced(image, composition),
            Version = image.Build,
            Level = level,
            Issues = issues,
        };
        return item is { State: LibraryState.Ready }
            ? await Task.Run(() => Read(source, item.Path, composition, cancellationToken), cancellationToken).ConfigureAwait(false)
            : source with { Path = image.Format == DownloadFormat.Esd ? Path.Combine(library.Folder, item?.Name ?? image.BaseName) : source.Path };
    }

    /// <summary>Index des éditions demandées ; toutes sans choix.</summary>
    public static List<int> Select(Composition composition, CompositionSource source)
    {
        if (composition.Editions.Count == 0)
        {
            return [.. source.Images.Select(i => i.Index)];
        }

        var wanted = SelectorsOf(composition);
        var chosen = source.Images.Where(i => EditionSelector.Matches(wanted, i.Index, i)).Select(i => i.Index).ToList();
        var absent = composition.Editions.Where(e => !source.Images.Any(i => EditionSelector.Matches(SelectorsOf(composition with { Editions = [e] }), i.Index, i))).ToList();
        return source.IsPresent && absent.Count > 0
            ? throw new CompositionException(CompositionOutcomeState.Refused, ComposeIssueCodes.InvalidEdition, $"Édition absente de l'image : {ShortText.Cut(string.Join(", ", absent), 80)}",
                "Éditions : " + string.Join(", ", source.Images.Select(i => $"{i.Index} {i.EditionId}")), "editions")
            : chosen;
    }

    /// <summary>L'évaluation porte un identifiant à elle : « EnterpriseEval » pour « Enterprise ».</summary>
    private static List<string> SelectorsOf(Composition composition) =>
        [.. composition.Editions.Select(e => e.Trim()).SelectMany(e => IsEvaluation(composition) && !e.EndsWith("Eval", StringComparison.OrdinalIgnoreCase) && !int.TryParse(e, out _) ? new[] { e, e + "Eval" } : [e])];

    /// <summary>Microsoft ne publie Windows Server qu'en évaluation.</summary>
    private static bool IsEvaluation(Composition composition) => composition.Evaluation || (composition.Family == WindowsFamily.Server && composition.Source is null);

    private static bool Holds(DownloadableImage image, string edition) => image.Editions.Any(e =>
        e.Equals(edition, StringComparison.OrdinalIgnoreCase) || (image.EvaluationDays is not null && (e.Equals(edition + "Eval", StringComparison.OrdinalIgnoreCase) || edition.Equals(e + "Eval", StringComparison.OrdinalIgnoreCase))));

    /// <summary>
    /// Éditions annoncées, tant que l'image n'est pas là : de quoi chercher ses mises à jour et ses langues. Leur ordre réel n'est pas connu, donc
    /// celles qui sont demandées par un index portent cet index.
    /// </summary>
    private static List<WimImageInfo> Announced(DownloadableImage image, Composition composition)
    {
        var parts = (image.Build ?? string.Empty).Split('.');
        int? revision = parts.Length > 1 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var service) ? service : null;
        var editions = image.Editions.Count > 0 ? image.Editions : [image.Family == WindowsFamily.Server ? "ServerStandard" : "Professional"];
        var highest = composition.Editions.Select(e => int.TryParse(e, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : 0).Append(editions.Count).Max();
        return [.. Enumerable.Range(1, highest).Select(i => new WimImageInfo
        {
            Index = i,
            Name = image.Name,
            EditionId = editions[Math.Min(i, editions.Count) - 1],
            Architecture = image.Architecture,
            Build = image.WindowsBuild,
            InstalledBuild = image.WindowsBuild,
            ServicePackBuild = revision,
            Languages = [image.Language],
            DefaultLanguage = image.Language,
            InstallationType = image.Family == WindowsFamily.Server ? "Server" : "Client",
        })];
    }

    /// <summary>« 26200.6584 » : la plus haute révision des éditions ; le build installé, s'il est connu, plutôt que celui du fichier.</summary>
    internal static string? VersionOf(IEnumerable<WimImageInfo> images) =>
        images.Where(i => i.Build is not null).MaxBy(i => (i.InstalledBuild ?? i.Build, i.ServicePackBuild)) is { } image && (image.InstalledBuild ?? image.Build) is { } build
            ? image.ServicePackBuild is { } revision ? string.Create(CultureInfo.InvariantCulture, $"{build}.{revision}") : build.ToString(CultureInfo.InvariantCulture)
            : null;

    private static CompositionException NotPublished(string message, string? detail, string path) => new(CompositionOutcomeState.Refused, ComposeIssueCodes.NotPublished, message, detail, path);

    private static CompositionException Unreachable(DownloadException ex) =>
        new(CompositionOutcomeState.Unreachable, ComposeIssueCodes.Unreachable, "Publications non lues.", ex.Message);
}
