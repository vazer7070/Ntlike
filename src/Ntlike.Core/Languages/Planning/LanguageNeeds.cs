using Ntlike.Core.Components;
using Ntlike.Core.Dism;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Languages.Planning;

/// <summary>Source où le plan prend des langues ou des fonctionnalités.</summary>
/// <param name="Path">Dossier ou ISO.</param>
/// <param name="Content">Contenu ; null s'il n'a pas pu être lu (source créée pendant la construction, autre ordinateur).</param>
/// <param name="Option">Option du preset, ou null.</param>
public sealed record PlannedLanguageSource(string Path, LanguageSource? Content, string? Option)
{
    /// <summary>Absente ou illisible, vérifié : elle ne donnera rien.</summary>
    internal bool IsUnusable { get; init; }

    /// <summary>Peut servir cette image : DISM refuse les fichiers d'une autre version de Windows.</summary>
    internal bool Suits(WimImageInfo? image) =>
        !IsUnusable && (Content?.Build is not { } build || image?.Build is not { } own || DismCompatibility.ServicingBaseBuild(build) == DismCompatibility.ServicingBaseBuild(own));
}

/// <summary>ISO ou programme de Microsoft à télécharger.</summary>
/// <param name="Media">Support et son adresse.</param>
/// <param name="Path">Fichier une fois téléchargé.</param>
/// <param name="IsPresent">Déjà téléchargé.</param>
public sealed record PlannedLanguageDownload(LanguageMedia Media, string Path, bool IsPresent);

/// <summary>Provenance d'une langue ou d'une fonctionnalité.</summary>
public enum LanguageOriginKind
{
    /// <summary>Un dossier ou un ISO du preset, ou le support de l'image.</summary>
    Source,

    /// <summary>ISO dont Microsoft publie l'adresse.</summary>
    Download,

    /// <summary>Windows Update seulement : absente des supports de Microsoft.</summary>
    WindowsUpdate,

    /// <summary>Aucune adresse publique : l'utilisateur fournit le support.</summary>
    ToProvide,
}

/// <param name="Kind">Provenance.</param>
/// <param name="Text">Nom de la source, ou de la provenance.</param>
public sealed record LanguageOrigin(LanguageOriginKind Kind, string Text)
{
    internal static LanguageOrigin Microsoft { get; } = new(LanguageOriginKind.Download, "À télécharger");

    internal static LanguageOrigin WindowsUpdate { get; } = new(LanguageOriginKind.WindowsUpdate, "Windows Update");

    internal static LanguageOrigin ToProvide { get; } = new(LanguageOriginKind.ToProvide, "À fournir");
}

/// <summary>Fichiers dont les langues et les fonctionnalités d'un preset ont besoin : trouvés, à télécharger, ou à fournir.</summary>
public sealed class LanguageNeeds
{
    private LanguageNeeds()
    {
    }

    /// <summary>Sources dans l'ordre où elles sont consultées, téléchargements compris.</summary>
    public IReadOnlyList<PlannedLanguageSource> Sources { get; private init; } = [];

    /// <summary>Supports de Microsoft qui contiennent ce que les sources n'ont pas.</summary>
    public IReadOnlyList<PlannedLanguageDownload> Downloads { get; private init; } = [];

    /// <summary>Ce qui manque et dont Microsoft ne publie pas l'adresse.</summary>
    public IReadOnlyList<LanguageMediaContent> ToProvide { get; private init; } = [];

    /// <summary>Le preset permet le téléchargement.</summary>
    public bool CanDownload { get; private init; }

    /// <summary>Remarques sur les sources et les fichiers qui manquent.</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; private init; } = [];

    /// <summary>Toutes les sources ont été lues et rien n'est à télécharger : une absence y est certaine.</summary>
    internal bool IsCertain => Sources.All(s => s.Content is not null) && !(CanDownload && Downloads.Count > 0);

    /// <summary>Dossiers et ISO passés aux scripts.</summary>
    internal IReadOnlyList<string> Paths => [.. Sources.Select(s => s.Path)];

    /// <summary>Programme d'installation de .NET Framework 3.5 téléchargé, ou à télécharger ; null si aucun.</summary>
    internal string? NetFx3Installer => CanDownload ? Downloads.FirstOrDefault(d => d.Media.Content.Contains(LanguageMediaContent.NetFx3))?.Path : null;

    /// <summary>Fichiers nécessaires pour ce preset et ces éditions.</summary>
    public static LanguageNeeds Of(Preset preset, BuildRequest request, IPlanInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(request);
        return Of(new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), Security.SecretResolver.Basic, null, inputs));
    }

    internal static LanguageNeeds Of(PlanContext context)
    {
        var preset = context.Preset;
        var options = preset.Languages;
        var issues = new List<ValidationIssue>();
        var sources = ReadSources(context, issues);
        var installed = context.Request.Installed?.Windows;
        var images = installed is not null ? [installed.ToImageInfo()] : context.Request.KnownImages.Where(i => context.Request.Indexes.Count == 0 || context.Request.Indexes.Contains(i.Index)).ToList();
        var missing = new List<(LanguageMediaContent Content, WimImageInfo Image)>();
        foreach (var image in images.DistinctBy(i => (i.Build, i.IsServer, i.Architecture, string.Join(',', i.Languages))))
        {
            missing.AddRange(Missing(preset, image, sources, installed is not null).Where(c => installed is null || !UpdateGives(preset, installed, sources, c)).Select(c => (c, image)));
            foreach (var source in sources.Where(s => !s.IsUnusable && !s.Suits(image)))
            {
                issues.Add(new ValidationIssue(IssueSeverity.Warning, LanguageIssueCodes.SourceVersion, $"{ShortText.Cut(WinPath.GetFileName(source.Path), 60)} : pour la build {source.Content!.Build}, l'image est en {image.Build}.")
                {
                    Path = source.Option,
                    Detail = "DISM refuse les langues et les fonctionnalités d'une autre version de Windows.",
                });
            }
        }

        var chosen = new List<LanguageMedia>();
        var toProvide = new List<LanguageMediaContent>();
        foreach (var (content, image) in missing)
        {
            var media = image.Build is { } build ? LanguageCatalog.MediaFor(build, image.IsServer, image.Architecture) : [];
            if (chosen.Exists(c => media.Contains(c) && c.Content.Contains(content)))
            {
                continue;
            }

            if (media.FirstOrDefault(m => m.Content.Contains(content)) is { } found)
            {
                chosen.Add(found);
            }
            else if (!toProvide.Contains(content))
            {
                toProvide.Add(content);
            }
        }

        bool IsOther(PlannedLanguageSource source) => images.Count > 0 && !source.IsUnusable && !images.Exists(source.Suits);
        var folder = Folder(context);
        var downloads = chosen.Select(m => LanguageFileStore.PathOf(folder, m) is var path ? new PlannedLanguageDownload(m, path, context.Inputs.FileExists(path)) : null!).ToList();
        var canDownload = options?.Download == true;
        if (installed is not null && canDownload)
        {
            // Un ISO déjà téléchargé passe avant Windows Update ; il n'est pas téléchargé pour ce que Windows Update donne.
            downloads.AddRange(Missing(preset, installed.ToImageInfo(), sources, isInstalled: true).Where(c => UpdateGives(preset, installed, sources, c))
                .SelectMany(c => LanguageCatalog.MediaFor(installed.Build, installed.IsServer, installed.Architecture).Where(m => m.Content.Contains(c)).Take(1)).Distinct().Except(chosen)
                .Select(m => new PlannedLanguageDownload(m, LanguageFileStore.PathOf(folder, m), IsPresent: true)).Where(d => context.Inputs.FileExists(d.Path)));
        }

        Report(context, downloads, toProvide, canDownload, sources.Exists(s => !s.IsUnusable), issues);
        return new LanguageNeeds
        {
            Sources =
            [
                .. sources.Where(s => !IsOther(s)),
                .. canDownload
                    ? downloads.Where(d => LanguageSource.IsImagePath(d.Path)).Select(d => new PlannedLanguageSource(d.Path, d.IsPresent ? LanguageSource.Read(context.Inputs, d.Path) : null, null))
                    : [],

                // Le script prend le premier fichier trouvé : ceux d'une autre version ne passent pas avant les bons.
                .. sources.Where(IsOther),
            ],
            Downloads = downloads,
            ToProvide = toProvide,
            CanDownload = canDownload,
            Issues = issues,
        };
    }

    /// <summary>Windows Update donne ce contenu à ce Windows : les langues à Windows client seulement, et rien à un Windows éteint.</summary>
    private static bool UpdateGives(Preset preset, Installed.InstalledWindows windows, List<PlannedLanguageSource> sources, LanguageMediaContent content) =>
        UsesWindowsUpdate(preset, windows, sources) && (content == LanguageMediaContent.Features || (content == LanguageMediaContent.Languages && !windows.IsServer));

    /// <summary><c>features.limitAccess</c> réserve les ajouts aux sources, même introuvables ; si le preset n'en a pas, un Windows démarré les prend dans Windows Update.</summary>
    internal static bool UsesWindowsUpdate(Preset preset, Installed.InstalledWindows windows, IReadOnlyList<PlannedLanguageSource> sources) =>
        windows.Online && (preset.Features?.LimitAccess == false || sources.Count == 0);

    /// <summary>Hors de Windows, le plan écrit les chemins à la façon de Windows ; les fichiers téléchargés gardent le leur.</summary>
    private static string Folder(PlanContext context) =>
        LanguageFileStore.DefaultRoot(!OperatingSystem.IsWindows() && Path.IsPathRooted(context.Request.WorkspaceRoot) ? context.Request.WorkspaceRoot : context.Layout.Root);

    private static List<PlannedLanguageSource> ReadSources(PlanContext context, List<ValidationIssue> issues)
    {
        var result = new List<PlannedLanguageSource>();
        var paths = (context.Preset.Languages?.Sources ?? []).Select((path, i) => (Path: (string?)path, Option: $"languages.sources[{i}]"))
            .Append((Path: context.Preset.Features?.CapabilitySource, Option: "features.capabilitySource"));
        foreach (var (raw, option) in paths)
        {
            var path = PlanningSupport.ExpandPath(context, raw, out _);
            if (path is null || result.Exists(s => WinPath.EqualsPath(s.Path, path)))
            {
                continue;
            }

            var verified = PlanningSupport.CanVerify(context, path);
            var content = verified ? LanguageSource.Read(context.Inputs, path) : null;
            if (content is null && verified && option != "features.capabilitySource")
            {
                issues.Add(new ValidationIssue(IssueSeverity.Warning, LanguageIssueCodes.SourceUnusable, $"Source de langues illisible : {ShortText.Path(path, 80)}") { Path = option });
            }
            else if (content is { IsUseful: false } && option != "features.capabilitySource")
            {
                issues.Add(new ValidationIssue(IssueSeverity.Warning, LanguageIssueCodes.SourceUnusable, $"Aucune langue ni fonctionnalité dans {ShortText.Path(path, 80)}") { Path = option });
            }

            result.Add(new PlannedLanguageSource(path, content, option) { IsUnusable = content is null && verified });
        }

        // L'image elle-même : un support refait par un constructeur contient parfois ses langues.
        if (context.MediaRoot is { } media && context.Inputs.IsAvailable && !string.IsNullOrWhiteSpace(context.Request.SourcePath) && LanguageSource.Read(context.Inputs, WinPath.Normalize(context.Request.SourcePath)) is { } own
            && (own.HasFeatures || own.Languages.Count > 0 || own.WinPE.Count > 0))
        {
            result.Add(new PlannedLanguageSource(media, own, null));
        }

        return result;
    }

    /// <summary>Contenus qu'aucune source lue ne donne pour cette image.</summary>
    private static IEnumerable<LanguageMediaContent> Missing(Preset preset, WimImageInfo image, List<PlannedLanguageSource> sources, bool isInstalled)
    {
        var request = LanguageRequest.Of(preset.Languages, image.Languages, image.Build, image.IsServer);
        var known = sources.Where(s => s.Suits(image)).Select(s => s.Content).OfType<LanguageSource>().ToList();
        var unread = sources.Exists(s => s.Content is null && !s.IsUnusable);
        if (unread)
        {
            // Une source que NTLike ne peut pas lire maintenant contient peut-être tout : rien n'est annoncé comme manquant.
            yield break;
        }

        var packages = request.Packages.Where(t => !request.Installed.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
        if (packages.Exists(t => !known.Exists(s => HasPack(s, t, image))))
        {
            yield return LanguageMediaContent.Languages;
        }

        if (request.Apps.Any(t => !known.Exists(s => s.FindApp(t) is not null)))
        {
            yield return LanguageMediaContent.Interfaces;
        }

        if (request.Features.Any(c => !known.Exists(s => s.Find(c, image.Architecture) is not null))
            || (!isInstalled && ComponentPlanner.RequestedCapabilities(preset).Any(c => FeatureOnDemandCatalog.Find(c) is not { OnMedia: false } && !known.Exists(s => s.Holds(c, image.Architecture)))))
        {
            yield return LanguageMediaContent.Features;
        }

        if (isInstalled)
        {
            // Windows Update lui donne les autres capacités ; WinRE, le programme d'installation et .NET Framework 3.5 ne passent pas par ici.
            yield break;
        }

        if (preset.Languages is { } options && (options.Recovery || options.Setup) && request.Packages.Any(t => !known.Exists(s => s.FindWinPE(t, image.Architecture) is not null)))
        {
            yield return LanguageMediaContent.WinPE;
        }

        if (image.Build > ComponentPlanner.NetFx3LastFeatureBuild && ComponentPlanner.EnablesNetFx3(preset) && string.IsNullOrWhiteSpace(preset.Features?.NetFx3Installer))
        {
            yield return LanguageMediaContent.NetFx3;
        }
    }

    private static bool HasPack(LanguageSource source, string tag, WimImageInfo image) =>
        source.FindPack(LanguageCatalog.Find(tag) ?? new LanguageInfo { Tag = tag }, image.IsServer, image.Architecture) is not null;

    private static void Report(
        PlanContext context, List<PlannedLanguageDownload> downloads, List<LanguageMediaContent> toProvide, bool canDownload, bool hasSources, List<ValidationIssue> issues)
    {
        if (toProvide.Count > 0)
        {
            var names = string.Join(", ", toProvide.Select(Label));
            issues.Add(new ValidationIssue(IssueSeverity.Warning, LanguageIssueCodes.NoPublicMedia, $"Fichiers à fournir : {names}.")
            {
                Path = "languages.sources",
                Detail = "Microsoft ne publie pas l'adresse du support de cette version. Prenez son ISO de langues et de fonctionnalités dans le centre d'administration Microsoft 365, "
                    + "l'abonnement Visual Studio ou le portail des constructeurs, puis ajoutez-le aux sources.",
            });
        }

        if (downloads.Count == 0)
        {
            return;
        }

        var waiting = downloads.Where(d => !d.IsPresent).ToList();
        if (canDownload && waiting.Count > 0)
        {
            issues.Add(new ValidationIssue(IssueSeverity.Info, LanguageIssueCodes.ToDownload, $"À télécharger chez Microsoft : {ShortText.Cut(string.Join(", ", waiting.Select(d => d.Media.Name)), 80)}.")
            {
                Path = "languages.download",
                Detail = string.Join('\n', waiting.Select(d => $"{d.Media.Name} : {d.Media.Address}")) + $"\nEnregistré dans {Folder(context)}.",
            });
        }
        else if (!canDownload)
        {
            issues.Add(new ValidationIssue(IssueSeverity.Warning, LanguageIssueCodes.NoSource, hasSources ? "Les sources ne contiennent pas toutes les langues et fonctionnalités demandées." : "Aucune source pour les langues et fonctionnalités à ajouter.")
            {
                Path = "languages.sources",
                Detail = "Ajoutez l'ISO de Microsoft, ou laissez NTLike le télécharger (« Télécharger ce qui manque ») :\n" + string.Join('\n', downloads.Select(d => $"{d.Media.Name} : {d.Media.Address}")),
            });
        }
    }

    /// <summary>D'où viendra l'interface d'une langue.</summary>
    /// <param name="tag">Langue.</param>
    /// <param name="image">Image à compléter ; null = inconnue.</param>
    public LanguageOrigin OriginOf(string tag, WimImageInfo? image)
    {
        ArgumentNullException.ThrowIfNull(tag);
        var language = LanguageCatalog.Find(tag) ?? new LanguageInfo { Tag = tag };
        var isServer = image?.IsServer == true;
        var architecture = image?.Architecture ?? ImageArchitecture.Unknown;
        if (language.Kind == LanguageKind.Region)
        {
            return OriginOfFeature(new LanguageCapability(LanguageFeature.Basic, tag).Identity, image);
        }

        var isApp = language.IsApp(image?.Build);
        var origin = Origin(
            s => isApp ? s.FindApp(tag) is not null : s.FindPack(language, isServer, architecture) is not null,
            isApp ? LanguageMediaContent.Interfaces : LanguageMediaContent.Languages,
            image);

        // Une langue inconnue de Microsoft n'est sur aucun de ses supports.
        return origin.Kind == LanguageOriginKind.Download && LanguageCatalog.Find(tag) is null ? LanguageOrigin.ToProvide : origin;
    }

    /// <summary>D'où viendra une fonctionnalité à la demande.</summary>
    /// <param name="identity">Identité complète, ex. <c>Rsat.Dns.Tools~~~~0.0.1.0</c>.</param>
    /// <param name="image">Image à compléter ; null = inconnue.</param>
    public LanguageOrigin OriginOfFeature(string identity, WimImageInfo? image)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (FeatureOnDemandCatalog.Find(identity) is { OnMedia: false })
        {
            return LanguageOrigin.WindowsUpdate;
        }

        var architecture = image?.Architecture ?? ImageArchitecture.Unknown;
        return Origin(s => s.Holds(identity, architecture), LanguageMediaContent.Features, image);
    }

    private LanguageOrigin Origin(Func<LanguageSource, bool> has, LanguageMediaContent content, WimImageInfo? image)
    {
        if (Sources.FirstOrDefault(s => s.Content is { } known && s.Suits(image) && has(known)) is { } source)
        {
            return new LanguageOrigin(LanguageOriginKind.Source, WinPath.GetFileName(source.Path));
        }

        return image?.Build is { } build && LanguageCatalog.MediaFor(build, image.IsServer, image.Architecture).Any(m => m.Content.Contains(content)) ? LanguageOrigin.Microsoft : LanguageOrigin.ToProvide;
    }

    /// <summary>Nom d'un contenu.</summary>
    public static string Label(LanguageMediaContent content) => content switch
    {
        LanguageMediaContent.Languages => "modules linguistiques",
        LanguageMediaContent.Interfaces => "modules d'interface",
        LanguageMediaContent.Features => "fonctionnalités à la demande",
        LanguageMediaContent.WinPE => "langues de Windows PE",
        LanguageMediaContent.NetFx3 => ".NET Framework 3.5",
        _ => content.ToString(),
    };
}
