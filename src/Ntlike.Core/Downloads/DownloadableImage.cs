using System.Text.Json.Serialization;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Downloads;

/// <summary>Famille d'éditions contenue dans un fichier.</summary>
public enum DownloadEditionFamily
{
    /// <summary>Famille, Professionnel, Éducation.</summary>
    Consumer,

    /// <summary>Entreprise, Professionnel, Éducation (licence en volume).</summary>
    Business,

    /// <summary>Entreprise seule (évaluation).</summary>
    Enterprise,

    /// <summary>Entreprise LTSC.</summary>
    Ltsc,

    /// <summary>IoT Entreprise LTSC.</summary>
    IotLtsc,

    /// <summary>Éditions propres à la Chine.</summary>
    China,

    /// <summary>Windows Server.</summary>
    Server,

    /// <summary>Hyper-V Server.</summary>
    HyperV,

    /// <summary>Autre fichier.</summary>
    Other,
}

/// <summary>Format du fichier téléchargé.</summary>
public enum DownloadFormat
{
    /// <summary>Fichier <c>.esd</c> de l'outil de création de support : à préparer avant usage.</summary>
    Esd,

    /// <summary>Image <c>.iso</c>, utilisable telle quelle.</summary>
    Iso,
}

/// <summary>Image Windows proposée au téléchargement.</summary>
public sealed record DownloadableImage
{
    /// <summary>Identifiant stable, utilisable en ligne de commande.</summary>
    public required string Id { get; init; }

    public required WindowsFamily Family { get; init; }

    /// <summary>Version (ex. <c>25H2</c>, <c>2022</c>) ou numéro de build s'il n'est pas répertorié.</summary>
    public required string Version { get; init; }

    /// <summary>Build et révision (ex. <c>26200.6584</c>), si connus.</summary>
    public string? Build { get; init; }

    /// <summary>Langue (ex. <c>fr-FR</c>).</summary>
    public required string Language { get; init; }

    public ImageArchitecture Architecture { get; init; } = ImageArchitecture.Amd64;

    public DownloadEditionFamily EditionFamily { get; init; } = DownloadEditionFamily.Other;

    /// <summary>Identifiants d'édition annoncés (ex. <c>Professional</c>).</summary>
    public IReadOnlyList<string> Editions { get; init; } = [];

    /// <summary>Éditions en français (ex. « Famille, Professionnel, Éducation »).</summary>
    public required string EditionLabel { get; init; }

    /// <summary>Durée d'évaluation en jours ; null pour une image normale.</summary>
    public int? EvaluationDays { get; init; }

    public DownloadFormat Format { get; init; }

    /// <summary>Nom du fichier chez Microsoft, si connu.</summary>
    public string? FileName { get; init; }

    /// <summary>Adresse du fichier ; null si seule la page officielle est connue.</summary>
    public string? Address { get; init; }

    /// <summary>Page officielle à ouvrir quand <see cref="Address"/> est absente.</summary>
    public string? PageAddress { get; init; }

    public long? Size { get; init; }

    public string? Sha1 { get; init; }

    public string? Sha256 { get; init; }

    /// <summary>Fichier chiffré par Microsoft : NTLike ne peut pas s'en servir.</summary>
    public bool IsEncrypted { get; init; }

    /// <summary>Catalogue d'origine.</summary>
    public string? CatalogId { get; init; }

    /// <summary>Le fichier peut être téléchargé directement.</summary>
    [JsonIgnore]
    public bool IsDownloadable => Address is not null && !IsEncrypted;

    /// <summary>Le contenu est vérifié par une empreinte publiée.</summary>
    [JsonIgnore]
    public bool HasChecksum => Sha256 is not null || Sha1 is not null;

    /// <summary>Nom court (ex. <c>Windows 11 25H2</c>).</summary>
    [JsonIgnore]
    public string Name => new WindowsRelease(Family, 0, Version).Name;

    /// <summary>Numéro de build de Windows, d'après celui qui est publié, sinon d'après la version ; null s'ils ne sont pas connus.</summary>
    [JsonIgnore]
    public int? WindowsBuild => MediaCatalogParser.BuildKey(Build).Build is > 0 and var build ? build
        : WindowsReleases.All.FirstOrDefault(r => r.Family == Family && r.Label == Version)?.Build;

    /// <summary>Éditions, avec la durée d'évaluation (ex. « Entreprise (90 jours) »).</summary>
    [JsonIgnore]
    public string EditionText => EvaluationDays is { } days ? $"{EditionLabel} ({days} jours)" : EditionLabel;

    /// <summary>Nom de base du fichier ou du dossier enregistré (ex. <c>Windows11_25H2_26200.6584_fr-FR_x64_Consumer</c>).</summary>
    [JsonIgnore]
    public string BaseName => string.Join(
        '_',
        new[]
        {
            Family switch { WindowsFamily.Windows10 => "Windows10", WindowsFamily.Windows11 => "Windows11", _ => "WindowsServer" },
            Version.Replace(" ", string.Empty, StringComparison.Ordinal),
            Build,
            Language,
            ImageArchitectures.Tag(Architecture),
            EditionFamily.ToString(),
            EvaluationDays is null ? null : "Eval",
        }.Where(p => !string.IsNullOrEmpty(p)));
}

/// <summary>Écriture courte des architectures.</summary>
public static class ImageArchitectures
{
    /// <summary><c>x64</c>, <c>x86</c>, <c>arm64</c>.</summary>
    public static string Tag(ImageArchitecture architecture) => architecture switch
    {
        ImageArchitecture.Amd64 => "x64",
        ImageArchitecture.X86 => "x86",
        ImageArchitecture.Arm64 => "arm64",
        _ => "?",
    };

    /// <summary>Lit <c>x64</c>, <c>amd64</c>, <c>x86</c>, <c>arm64</c> ; null si inconnue.</summary>
    public static ImageArchitecture? Parse(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "x64" or "amd64" => ImageArchitecture.Amd64,
        "x86" or "i386" => ImageArchitecture.X86,
        "arm64" or "aarch64" => ImageArchitecture.Arm64,
        _ => null,
    };
}
