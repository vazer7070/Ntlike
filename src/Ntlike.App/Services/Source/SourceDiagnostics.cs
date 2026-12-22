using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Source;

/// <summary>Remarque sur la source chargée (information, avertissement ou erreur), affichée sur la page « Source ».</summary>
public sealed record SourceNotice(IssueSeverity Severity, string Text);

/// <summary>Éléments connus de la source, tels que les contrôles de <see cref="SourceDiagnostics"/> en ont besoin.</summary>
public sealed record SourceDiagnosticsInput
{
    public required IReadOnlyList<WimImageInfo> Editions { get; init; }

    public string? InstallImagePath { get; init; }

    /// <summary>Nature du fichier d'installation (WIM, ESD ou SWM).</summary>
    public SourceKind InstallKind { get; init; } = SourceKind.Wim;

    /// <summary>Racine du support, ou null pour une image choisie seule.</summary>
    public string? MediaRoot { get; init; }

    /// <summary>Présence de <c>sources\boot.wim</c> ; null si elle n'a pas été vérifiée.</summary>
    public bool? HasBootWim { get; init; }

    /// <summary>Support complet auquel appartient l'image choisie seule, ou null.</summary>
    public string? ContainingMedia { get; init; }

    /// <summary>Version du dism.exe utilisé, ou null si elle est inconnue.</summary>
    public Version? DismVersion { get; init; }
}

/// <summary>Contrôles de cohérence d'une source : compression, architecture, builds et version de DISM.</summary>
public static class SourceDiagnostics
{
    /// <summary>Remarques, des plus graves aux simples informations.</summary>
    public static IReadOnlyList<SourceNotice> Analyze(SourceDiagnosticsInput source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var notices = new List<SourceNotice>();
        var editions = source.Editions;
        if (editions.Count == 0)
        {
            return notices;
        }

        var detailed = editions.Where(e => e.HasDetails).ToList();
        var isBootImage = IsBootImage(source, detailed);
        if (isBootImage)
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Warning,
                "Cette image est un environnement de démarrage (Windows PE), pas une image d'installation : choisissez install.wim, install.esd ou le support complet."));
        }

        var unread = editions.Count - detailed.Count;
        if (unread > 0)
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Warning,
                $"Architecture, build et langues non lues pour {Count(unread, "édition")} : cliquez sur « Actualiser » pour les relire. "
                + "Sans elles, NTLike ne peut pas vérifier que les mises à jour et les pilotes conviennent."));
        }

        AddArchitectureNotices(detailed, notices);
        AddBuildNotices(source, detailed, isBootImage, notices);

        if (source is { MediaRoot: not null, HasBootWim: false })
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Warning,
                "Le support ne contient pas sources\\boot.wim : un ISO produit à partir de cette source ne pourra pas démarrer un poste."));
        }

        var fileName = source.InstallImagePath is { Length: > 0 } path ? WinPath.GetFileName(path) : "L'image";
        switch (source.InstallKind)
        {
            case SourceKind.Esd:
                notices.Add(new SourceNotice(
                    IssueSeverity.Info,
                    $"{fileName} utilise la compression ESD, qui ne peut pas être montée. Pour explorer une édition, NTLike l'exporte d'abord dans un WIM temporaire ; "
                    + "lors de l'application, l'image est convertie automatiquement."));
                break;
            case SourceKind.Swm:
                notices.Add(new SourceNotice(
                    IssueSeverity.Info,
                    $"{fileName} est une image découpée, qui ne peut pas être montée. Pour explorer une édition, NTLike l'exporte d'abord dans un WIM temporaire ; "
                    + "lors de l'application, les fichiers sont réunis automatiquement."));
                break;
        }

        if (source is { MediaRoot: null, ContainingMedia: { } media })
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Info,
                $"Ce fichier fait partie d'un support complet. Choisissez plutôt le dossier {media} si vous voulez aussi personnaliser boot.wim ou créer un ISO."));
        }

        return notices.OrderByDescending(n => n.Severity).ToList();
    }

    /// <summary>
    /// Vrai si l'image est plus récente que l'outil : Microsoft ne prend en charge la maintenance d'une image qu'avec un DISM
    /// au moins aussi récent. Les versions qui partagent la même base de maintenance (24H2 et 25H2, par exemple) sont équivalentes.
    /// </summary>
    public static bool IsNewerThanDism(int? imageBuild, Version? dismVersion) =>
        imageBuild is { } build && dismVersion is { Build: > 0 } version && ServicingBase(build) > ServicingBase(version.Build);

    /// <summary>« x64 », « ARM64 », « x86 » ou « inconnue ».</summary>
    public static string ArchitectureText(ImageArchitecture architecture) => architecture switch
    {
        ImageArchitecture.Amd64 => "x64",
        ImageArchitecture.Arm64 => "ARM64",
        ImageArchitecture.X86 => "x86",
        _ => "inconnue",
    };

    private static void AddArchitectureNotices(List<WimImageInfo> detailed, List<SourceNotice> notices)
    {
        var unknown = detailed.Count(e => e.Architecture == ImageArchitecture.Unknown);
        if (unknown > 0)
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Warning,
                $"Architecture inconnue pour {Count(unknown, "édition")} : NTLike la traitera comme une image x64. Vérifiez vos pilotes et vos mises à jour."));
        }

        var architectures = detailed.Select(e => e.Architecture).Where(a => a != ImageArchitecture.Unknown).Distinct().ToList();
        if (architectures.Count > 1)
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Warning,
                $"L'image mélange plusieurs architectures ({string.Join(", ", architectures.Select(ArchitectureText))}) : traitez les éditions d'une seule architecture à la fois."));
        }
    }

    private static void AddBuildNotices(SourceDiagnosticsInput source, List<WimImageInfo> detailed, bool isBootImage, List<SourceNotice> notices)
    {
        var builds = detailed.Where(e => e.Build is not null).Select(e => e.Build!.Value).Distinct().Order().ToList();
        if (builds.Count > 1)
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Warning,
                $"Les éditions n'ont pas toutes la même build ({string.Join(", ", builds)}) : une mise à jour intégrée doit convenir à toutes les éditions traitées ensemble."));
        }

        if (builds.Count == 0)
        {
            return;
        }

        if (!isBootImage && builds[^1] < 10240)
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Warning,
                $"Windows antérieur à Windows 10 (build {builds[^1]}) : les catalogues de NTLike visent Windows 10, Windows 11 et Windows Server 2016 ou ultérieur."));
        }

        if (IsNewerThanDism(builds[^1], source.DismVersion))
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Warning,
                $"L'image (build {builds[^1]}) est plus récente que DISM ({source.DismVersion}) : Microsoft exige un DISM au moins aussi récent pour modifier une image. "
                + "Installez l'ADK correspondant (page « Espace de travail »)."));
        }
    }

    private static bool IsBootImage(SourceDiagnosticsInput source, List<WimImageInfo> detailed) =>
        detailed.Count > 0
            ? detailed.All(e => e.IsWindowsPE)
            : source.InstallImagePath is { Length: > 0 } path && string.Equals(WinPath.GetFileName(path), "boot.wim", StringComparison.OrdinalIgnoreCase);

    /// <summary>Première build de la famille qui partage les mêmes mises à jour (paquet d'activation).</summary>
    private static int ServicingBase(int build) => build switch
    {
        >= 19041 and <= 19045 => 19041,
        22621 or 22631 => 22621,
        26100 or 26200 => 26100,
        _ => build,
    };

    private static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
