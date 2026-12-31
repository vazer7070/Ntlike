using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Conversion;

/// <summary>Ce que produit une conversion.</summary>
public enum ConversionResult
{
    /// <summary>Fichier WIM, ESD, ou jeu SWM.</summary>
    Image,

    /// <summary>Disque virtuel qui démarre (UEFI), avec une seule édition.</summary>
    VirtualDisk,

    /// <summary>Dossier d'un support d'installation.</summary>
    Folder,

    /// <summary>ISO d'un support d'installation.</summary>
    Iso,
}

/// <summary>
/// Édition du résultat. Leur ordre donne les numéros ; la même édition peut être citée deux fois (copie), une édition absente est supprimée.
/// </summary>
/// <param name="Source">Rang de la source dans <see cref="ConversionRequest.Sources"/>.</param>
/// <param name="Index">Numéro de l'édition dans la source.</param>
/// <remarks>Une valeur null garde celle de la source ; une valeur vide la retire.</remarks>
public sealed record ConversionEdition(int Source, int Index)
{
    public string? Name { get; init; }

    public string? Description { get; init; }

    /// <summary>Nom montré par le programme d'installation.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Description montrée par le programme d'installation.</summary>
    public string? DisplayDescription { get; init; }

    /// <summary>Identifiant d'édition (<c>FLAGS</c>, ex. <c>Professional</c>).</summary>
    public string? Flags { get; init; }
}

/// <summary>Conversion à faire. Les trois opérations (convertir, modifier les éditions, réunir) sont une même demande.</summary>
public sealed record ConversionRequest
{
    /// <summary>Sources lues par <see cref="ConversionSourceReader"/>.</summary>
    public required IReadOnlyList<ConversionSource> Sources { get; init; }

    /// <summary>Éditions du résultat ; vide : toutes, source après source.</summary>
    public IReadOnlyList<ConversionEdition> Editions { get; init; } = [];

    public required ConversionResult Result { get; init; }

    /// <summary>Fichier ou dossier produit, chemin complet. Celui de la source la remplace, avec <see cref="Overwrite"/>.</summary>
    public required string Destination { get; init; }

    /// <summary>Format de l'image d'installation ; null : celui de la première source (WIM pour un disque ou plusieurs sources).</summary>
    public InstallImageFormat? Format { get; init; }

    /// <summary>Compression d'un WIM ou d'un jeu SWM ; null : maximale, ou inchangée pour une simple copie. Un ESD a la sienne.</summary>
    public CompressionKind? Compression { get; init; }

    /// <summary>Taille des parties .swm ; celle de la documentation de Microsoft, qui tient sur une clé FAT32.</summary>
    public int PartSizeMb { get; init; } = DefaultPartSizeMb;

    /// <summary>Table d'intégrité écrite, puis relue.</summary>
    public bool CheckIntegrity { get; init; } = true;

    /// <summary>Remplace un résultat existant.</summary>
    public bool Overwrite { get; init; }

    /// <summary>Source dont viennent boot.wim et les autres fichiers ; null : celle du programme d'installation le plus récent.</summary>
    public int? MediaSource { get; init; }

    /// <summary>Laisse ei.cfg et PID.txt comme ils sont.</summary>
    public bool KeepEditionFiles { get; init; }

    public int DiskSizeGb { get; init; } = 64;

    public bool FixedSizeDisk { get; init; }

    public bool RecoveryPartition { get; init; } = true;

    /// <summary>Étiquette de l'ISO ; null : <see cref="ConversionPlanner.LabelOf"/>.</summary>
    public string? IsoLabel { get; init; }

    public IsoBootMode IsoBootMode { get; init; } = IsoBootMode.BiosAndUefi;

    /// <summary>L'ISO démarre sans attendre une touche.</summary>
    public bool IsoNoPrompt { get; init; }

    public IsoBootCertificate IsoBootCertificate { get; init; } = IsoBootCertificate.Auto;

    /// <summary>Espace de travail : fichiers temporaires et journaux.</summary>
    public string WorkspaceRoot { get; init; } = @"C:\NTLike";

    /// <summary>Date du plan ; null = maintenant.</summary>
    public DateTimeOffset? Timestamp { get; init; }

    public const int DefaultPartSizeMb = 3800;

    /// <summary>Taille des parties d'une image modifiée sur place : celles d'un jeu .swm gardent la leur.</summary>
    public static int PartSizeOf(ConversionSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Format == InstallImageFormat.Swm && source.LargestPartBytes > 0 ? (int)Math.Clamp((source.LargestPartBytes + (1 << 20) - 1) >> 20, 50, 1 << 20) : DefaultPartSizeMb;
    }

    /// <summary>Toutes les éditions d'une source, à modifier avant de les mettre dans <see cref="Editions"/>.</summary>
    public static IReadOnlyList<ConversionEdition> AllOf(IReadOnlyList<ConversionSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return sources.SelectMany((s, n) => s.Images.Select(i => new ConversionEdition(n, i.Info.Index))).ToList();
    }
}

/// <summary>Édition telle qu'elle sera dans le résultat.</summary>
/// <param name="Index">Numéro dans le résultat.</param>
/// <param name="Edition">Édition demandée.</param>
/// <param name="Image">Édition de la source.</param>
/// <param name="Name">Nom final.</param>
public sealed record ConvertedEdition(int Index, ConversionEdition Edition, ConversionImage Image, string Name)
{
    /// <summary>Nom montré par le programme d'installation, final.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Nom de l'édition dans les textes : celui que DISM montrera.</summary>
    public string ShownName => string.IsNullOrWhiteSpace(DisplayName) ? Name : DisplayName;

    /// <summary>Le nom a été complété pour rester unique.</summary>
    public bool IsRenamed { get; init; }

    /// <summary>Valeurs à écrire, dans l'ordre de <c>WimContainer.Elements</c> ; null = inchangée.</summary>
    internal IReadOnlyList<string?> Changes { get; init; } = [];

    internal bool HasChanges => Changes.Any(c => c is not null);
}
