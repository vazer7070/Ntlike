using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Finish;

/// <summary>État d'un prérequis.</summary>
public enum PreconditionStatus
{
    Ok,

    /// <summary>L'exécution est possible, avec un risque ou une limite.</summary>
    Warning,

    /// <summary>L'exécution est impossible tant que ce point n'est pas réglé.</summary>
    Missing,
}

/// <summary>Ce qu'un prérequis non satisfait propose à l'utilisateur.</summary>
public enum PreconditionAction
{
    None,

    /// <summary>Ouvrir <see cref="Precondition.Page"/>.</summary>
    OpenPage,

    /// <summary>Démonter l'image montée depuis l'interface.</summary>
    Unmount,

    /// <summary>Relancer NTLike avec les droits d'administrateur.</summary>
    RestartElevated,
}

/// <summary>Prérequis d'une exécution réelle, vérifié avant de lancer.</summary>
/// <param name="Status">État.</param>
/// <param name="Title">Ce qui est vérifié (« Source »).</param>
/// <param name="Text">Constat et, si besoin, quoi faire.</param>
public sealed record Precondition(PreconditionStatus Status, string Title, string Text)
{
    public PreconditionAction Action { get; init; }

    public IssuePage? Page { get; init; }
}

/// <summary>
/// Vérifie ce qu'une exécution demande à l'ordinateur : source, Windows et droits d'administrateur, DISM, espace libre et
/// absence de conflit avec l'image montée depuis l'interface. Les contrôles sont immédiats, sauf
/// <see cref="FindLeftoverMountsAsync"/> qui interroge DISM.
/// </summary>
public sealed class ExecutionPreconditions
{
    /// <summary>Espace conseillé pour une édition : support extrait, montage, export et ISO.</summary>
    public const long RecommendedFreeBytes = 25L * 1024 * 1024 * 1024;

    private readonly ProjectSession _session;
    private readonly BuildService _build;
    private readonly IHostEnvironment _host;
    private readonly IFreeSpaceProbe _space;
    private readonly IFileSystem _files;
    private readonly IDismService _dism;
    private readonly LinuxSessions _linux;

    public ExecutionPreconditions(
        ProjectSession session, BuildService build, IHostEnvironment host, IFreeSpaceProbe space, IFileSystem files, IDismService dism, LinuxSessions linux)
    {
        _session = session;
        _build = build;
        _host = host;
        _space = space;
        _files = files;
        _dism = dism;
        _linux = linux;
    }

    private bool IsLinux => _session.Preset.System == PresetSystem.Linux;

    /// <summary>Prérequis de l'exécution du preset.</summary>
    /// <param name="request">Demande de construction ; null si aucune source n'est choisie.</param>
    public IReadOnlyList<Precondition> Check(BuildRequest? request)
    {
        if (IsLinux)
        {
            return [CheckLinuxSource(request), .. CheckHost()];
        }

        var editions = request is null ? [] : PlanBuilder.ResolveEditions(request);
        return [CheckSource(request, editions), .. CheckHost(editions.Max(e => e.Info?.Build)), .. CheckFogImage(), .. CheckMountedImage(request)];
    }

    /// <summary>Prérequis de la reprise d'un plan déjà construit : la source n'est plus à choisir.</summary>
    public IReadOnlyList<Precondition> CheckResume(BuildRequest? request) => [.. CheckHost(), .. CheckFogImage(), .. CheckMountedImage(request)];

    /// <summary>Prérequis qui ne dépendent que de l'ordinateur : système, droits, DISM et espace libre.</summary>
    /// <param name="imageBuild">Build de l'image à modifier, s'il est connu.</param>
    public IReadOnlyList<Precondition> CheckHost(int? imageBuild = null)
    {
        var result = new List<Precondition> { IsLinux ? CheckLinux() : CheckSystem() };
        if (_host.IsWindows && !IsLinux)
        {
            result.Add(CheckDism(imageBuild));
        }

        if (CheckFreeSpace() is { } space)
        {
            result.Add(space);
        }

        return result;
    }

    /// <summary>
    /// Images laissées montées par une exécution ou une session interrompue : elles occupent un dossier de montage du plan,
    /// ou verrouillent le support de l'espace de travail. L'image montée depuis l'interface n'en fait pas partie.
    /// </summary>
    /// <exception cref="DismException">DISM n'a pas pu lister les images montées.</exception>
    public async Task<IReadOnlyList<MountedImageInfo>> FindLeftoverMountsAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (IsLinux)
        {
            // Une session Linux interrompue, même tuée, ne laisse aucun montage.
            return [];
        }

        var folders = Enum.GetValues<ImageTargetKind>().Select(layout.MountDirectoryFor).ToList();
        var mounted = await _dism.GetMountedImagesAsync(cancellationToken);
        return mounted
            .Where(m => folders.Any(f => WinPath.EqualsPath(f, m.MountDir)) || WinPath.IsUnder(m.ImageFile, layout.MediaDirectory))
            .Where(m => _session.Mounted is not { } browsed || !WinPath.EqualsPath(browsed.MountDirectory, m.MountDir))
            .ToList();
    }

    private static Precondition CheckSource(BuildRequest? request, IReadOnlyList<(int Index, WimImageInfo? Info)> editions)
    {
        if (request is null)
        {
            return new Precondition(PreconditionStatus.Missing, "Source", "À choisir")
            {
                Action = PreconditionAction.OpenPage,
                Page = IssuePages.Source,
            };
        }

        var names = editions.Select(e => e.Info?.Name is { Length: > 0 } name ? name : $"édition {e.Index}").ToList();
        var text = names.Count <= 3
            ? string.Join(", ", names)
            : $"{string.Join(", ", names.Take(2))} et {names.Count - 2} autres éditions";
        return new Precondition(PreconditionStatus.Ok, "Source", $"{WinPath.GetFileName(request.SourcePath)} : {text}")
        {
            Action = PreconditionAction.OpenPage,
            Page = IssuePages.Source,
        };
    }

    private static Precondition CheckLinuxSource(BuildRequest? request)
    {
        const string title = "Source";
        var result = request?.LinuxImage is { } image
            ? new Precondition(PreconditionStatus.Ok, title, $"{WinPath.GetFileName(request.SourcePath)} : {image.Name ?? image.Label}")
            : new Precondition(PreconditionStatus.Missing, title, request is null ? "À choisir" : "Image Linux non reconnue");
        return result with { Action = PreconditionAction.OpenPage, Page = IssuePages.Source };
    }

    /// <summary>Système qui exécute les étapes ; ses programmes sont contrôlés juste avant la première.</summary>
    private Precondition CheckLinux(string title = "Système")
    {
        return _linux.Host.Problem is { } problem
            ? new Precondition(PreconditionStatus.Missing, title, $"{_linux.Host.Name} : {problem}") { Action = PreconditionAction.OpenPage, Page = IssuePages.Workspace }
            : new Precondition(PreconditionStatus.Ok, title, _linux.Host.Name);
    }

    /// <summary>Image FOG d'un Windows faite sans machine : le système Linux en fait la dernière partie.</summary>
    private IEnumerable<Precondition> CheckFogImage() =>
        FogDirectImagePlanner.IsWindowsRequested(_session.Preset) ? [CheckLinux("Linux")] : [];

    private Precondition CheckSystem()
    {
        const string title = "Système";
        if (!_host.IsWindows)
        {
            return new Precondition(PreconditionStatus.Missing, title, "Windows est requis");
        }

        return _host.IsElevated
            ? new Precondition(PreconditionStatus.Ok, title, "Windows, avec les droits d'administrateur")
            : new Precondition(
                PreconditionStatus.Missing,
                title,
                "Droits d'administrateur requis")
            {
                Action = PreconditionAction.RestartElevated,
            };
    }

    private Precondition CheckDism(int? imageBuild)
    {
        const string title = "DISM";
        var path = _build.Tools.DismPath;
        if (WinPath.IsRooted(path) && !_files.FileExists(path))
        {
            return new Precondition(PreconditionStatus.Missing, title, $"dism.exe introuvable : {path}")
            {
                Action = PreconditionAction.OpenPage,
                Page = IssuePages.Workspace,
            };
        }

        var version = _build.Tools.DismVersion;
        if (version is { } known && DismCompatibility.Supports(known, imageBuild) == false)
        {
            return new Precondition(
                PreconditionStatus.Warning,
                title,
                $"Version {known.Build}, plus ancienne que l'image ({imageBuild}) : installez l'ADK correspondant.")
            {
                Action = PreconditionAction.OpenPage,
                Page = IssuePages.Workspace,
            };
        }

        return new Precondition(PreconditionStatus.Ok, title, version is null ? path : $"Version {version}");
    }

    private Precondition? CheckFreeSpace()
    {
        var root = _build.Layout.Root;
        if (_space.GetFreeBytes(root) is not { } free)
        {
            return null;
        }

        const string title = "Espace libre";
        var text = $"{FinishText.Gigabytes(free)} pour {root}";
        return free >= RecommendedFreeBytes
            ? new Precondition(PreconditionStatus.Ok, title, text)
            : new Precondition(PreconditionStatus.Warning, title, $"{text}, {FinishText.Gigabytes(RecommendedFreeBytes)} conseillés")
            {
                Action = PreconditionAction.OpenPage,
                Page = IssuePages.Workspace,
            };
    }

    /// <summary>
    /// L'image montée pour consultation gêne l'exécution si elle occupe un dossier de montage du plan, si c'est le fichier
    /// que le plan modifie, ou si elle se trouve dans le support que le plan prépare.
    /// </summary>
    private IReadOnlyList<Precondition> CheckMountedImage(BuildRequest? request)
    {
        if (_session.Mounted is not { Installed: null } mounted || IsLinux)
        {
            return [];
        }

        const string title = "Image montée";
        return IsInTheWay(mounted, request)
            ?
            [
                new Precondition(
                    PreconditionStatus.Missing,
                    title,
                    $"{mounted.DisplayName} doit être démontée")
                {
                    Action = PreconditionAction.Unmount,
                },
            ]
            :
            [
                new Precondition(
                    PreconditionStatus.Ok,
                    title,
                    $"{mounted.DisplayName} reste montée"),
            ];
    }

    private bool IsInTheWay(MountedImageState mounted, BuildRequest? request)
    {
        var folder = WinPath.Normalize(mounted.MountDirectory);
        var file = WinPath.Normalize(mounted.ImageFile);
        if (Enum.GetValues<ImageTargetKind>()
            .Select(_build.Layout.MountDirectoryFor)
            .Any(f => WinPath.IsUnder(folder, f) || WinPath.IsUnder(f, folder)))
        {
            return true;
        }

        if (request is null)
        {
            return false;
        }

        try
        {
            var context = _build.CreateContext(request);
            return WinPath.EqualsPath(ImagePlanner.DescribeFinalInstallImage(context).WorkingImagePath, file)
                || (context.MediaRoot is { } media && WinPath.IsUnder(file, media));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // Source inattendue : la construction du plan donnera l'erreur.
            return false;
        }
    }
}
