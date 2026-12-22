using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Source;

/// <summary>Problème de la source ou de l'espace de travail, en une ligne.</summary>
/// <param name="Severity">Gravité.</param>
/// <param name="Text">Phrase affichée.</param>
/// <param name="Detail">Complément montré en infobulle, ou null.</param>
public sealed record SourceNotice(IssueSeverity Severity, string Text, string? Detail = null);

/// <summary>Éléments connus de la source, tels que les contrôles de <see cref="SourceDiagnostics"/> en ont besoin.</summary>
public sealed record SourceDiagnosticsInput
{
    public required IReadOnlyList<WimImageInfo> Editions { get; init; }

    public string? InstallImagePath { get; init; }

    /// <summary>Racine du support, ou null pour une image choisie seule.</summary>
    public string? MediaRoot { get; init; }

    /// <summary>Présence de <c>sources\boot.wim</c> ; null si elle n'a pas été vérifiée.</summary>
    public bool? HasBootWim { get; init; }

    /// <summary>Version du dism.exe utilisé, ou null si elle est inconnue.</summary>
    public Version? DismVersion { get; init; }
}

/// <summary>Contrôles de cohérence d'une source : architecture, builds et version de DISM.</summary>
public static class SourceDiagnostics
{
    /// <summary>Problèmes, des plus graves aux moins graves.</summary>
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
                "Image de démarrage (Windows PE), pas une image d'installation."));
        }

        var unread = editions.Count - detailed.Count;
        if (unread > 0)
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Warning,
                $"Détails non lus pour {Count(unread, "édition")} : actualisez.",
                "Architecture, build et langues : elles servent à vérifier les mises à jour et les pilotes."));
        }

        AddArchitectureNotices(detailed, notices);
        AddBuildNotices(source, detailed, isBootImage, notices);

        if (source is { MediaRoot: not null, HasBootWim: false })
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Warning,
                "sources\\boot.wim absent : l'ISO produit ne démarrera pas."));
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
                $"Architecture inconnue pour {Count(unknown, "édition")} : x64 supposé."));
        }

        var architectures = detailed.Select(e => e.Architecture).Where(a => a != ImageArchitecture.Unknown).Distinct().ToList();
        if (architectures.Count > 1)
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Warning,
                $"Plusieurs architectures : {string.Join(", ", architectures.Select(ArchitectureText))}.",
                "Les pilotes et les mises à jour ne conviennent qu'à une architecture : traitez-les séparément."));
        }
    }

    private static void AddBuildNotices(SourceDiagnosticsInput source, List<WimImageInfo> detailed, bool isBootImage, List<SourceNotice> notices)
    {
        var builds = detailed.Where(e => e.Build is not null).Select(e => e.Build!.Value).Distinct().Order().ToList();
        if (builds.Count > 1)
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Warning,
                $"Plusieurs builds : {string.Join(", ", builds)}.",
                "Une mise à jour intégrée doit convenir à toutes les éditions traitées ensemble."));
        }

        if (builds.Count == 0)
        {
            return;
        }

        if (!isBootImage && builds[^1] < 10240)
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Warning,
                $"Windows antérieur à Windows 10 (build {builds[^1]}) : catalogues de NTLike incomplets."));
        }

        if (IsNewerThanDism(builds[^1], source.DismVersion))
        {
            notices.Add(new SourceNotice(
                IssueSeverity.Warning,
                $"Image (build {builds[^1]}) plus récente que DISM ({source.DismVersion}) : installez l'ADK correspondant.",
                "Microsoft exige un DISM au moins aussi récent que l'image à modifier."));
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
