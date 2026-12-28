using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Media;

/// <summary>Réglages d'amorçage de l'ISO (déduits du preset, de l'architecture et de l'outil de création).</summary>
/// <param name="Mode">BIOS et UEFI, ou UEFI seul.</param>
/// <param name="NoPrompt">Image UEFI sans « Press any key to boot from CD or DVD » (<c>efisys_noprompt*.bin</c>).</param>
/// <param name="Certificate">Certificat Secure Boot des fichiers UEFI (automatique, PCA 2011 ou Windows UEFI CA 2023).</param>
public sealed record IsoBootSettings(IsoBootMode Mode, bool NoPrompt, IsoBootCertificate Certificate);

/// <summary>
/// Combinaison de fichiers d'amorçage El Torito essayée à l'exécution. Les candidats sont rangés par ordre de
/// préférence ; le script de création retient le premier groupe de certificat dont une image UEFI existe, puis,
/// dans ce groupe, le premier candidat dont tous les fichiers existent.
/// </summary>
public sealed record IsoBootCandidate
{
    /// <summary>Groupe de certificat (<see cref="IsoBootCertificate.Pca2011"/> ou <see cref="IsoBootCertificate.UefiCa2023"/>).</summary>
    public required IsoBootCertificate Certificate { get; init; }

    /// <summary>Secteur d'amorçage BIOS (<c>boot\etfsboot.com</c>, entrée El Torito <c>p0</c>), ou null pour un ISO UEFI seul.</summary>
    public string? BiosBootFile { get; init; }

    /// <summary>Image d'amorçage UEFI (<c>efisys*.bin</c>, entrée El Torito <c>pEF</c>).</summary>
    public required string UefiBootFile { get; init; }

    /// <summary>L'image UEFI est la variante sans invite.</summary>
    public bool NoPrompt { get; init; }

    /// <summary>Avertissements (français) affichés si ce candidat est retenu (solution de repli).</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Mode d'amorçage obtenu avec ce candidat.</summary>
    public IsoBootMode BootMode => BiosBootFile is null ? IsoBootMode.UefiOnly : IsoBootMode.BiosAndUefi;
}

/// <summary>
/// Fichiers d'amorçage d'un support Windows (chemins relatifs à sa racine) et choix des candidats El Torito.
/// Les variantes <c>_EX</c> (« Windows UEFI CA 2023 ») sont copiées depuis boot.wim par l'étape de mise à jour des
/// fichiers de démarrage (<c>Windows\Boot\DVD_EX\EFI\en-US\efisys*_EX.bin</c>).
/// </summary>
public static class IsoBootFiles
{
    /// <summary>Secteur d'amorçage BIOS (El Torito, plateforme 0).</summary>
    public const string BiosBootSector = @"boot\etfsboot.com";

    /// <summary>Image UEFI d'origine (invite « Press any key »).</summary>
    public const string UefiImage = @"efi\microsoft\boot\efisys.bin";

    /// <summary>Image UEFI d'origine sans invite.</summary>
    public const string UefiNoPromptImage = @"efi\microsoft\boot\efisys_noprompt.bin";

    /// <summary>Image UEFI signée « Windows UEFI CA 2023 » (invite « Press any key »).</summary>
    public const string Uefi2023Image = @"efi\microsoft\boot\efisys_EX.bin";

    /// <summary>Image UEFI signée « Windows UEFI CA 2023 » sans invite.</summary>
    public const string Uefi2023NoPromptImage = @"efi\microsoft\boot\efisys_noprompt_EX.bin";

    /// <summary>Image UEFI relative à la racine du support pour une variante donnée.</summary>
    public static string UefiImageFor(bool noPrompt, bool uefiCa2023) => (noPrompt, uefiCa2023) switch
    {
        (false, false) => UefiImage,
        (true, false) => UefiNoPromptImage,
        (false, true) => Uefi2023Image,
        (true, true) => Uefi2023NoPromptImage,
    };

    /// <summary>
    /// Candidats El Torito par ordre de préférence pour le support <paramref name="mediaRoot"/>.
    /// <list type="bullet">
    /// <item>Groupes : <see cref="IsoBootCertificate.Auto"/> → 2023 puis PCA 2011 ; sinon le seul groupe demandé.</item>
    /// <item>Dans un groupe : entrées BIOS + UEFI d'abord (si demandées), puis UEFI seul (repli si <c>etfsboot.com</c> manque).</item>
    /// <item>Sans invite demandé : variante sans invite, puis variante avec invite (repli signalé) ; avec invite : variante avec invite uniquement.</item>
    /// </list>
    /// </summary>
    public static IReadOnlyList<IsoBootCandidate> Candidates(string mediaRoot, IsoBootSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaRoot);
        ArgumentNullException.ThrowIfNull(settings);

        IsoBootCertificate[] groups = settings.Certificate switch
        {
            IsoBootCertificate.Pca2011 => [IsoBootCertificate.Pca2011],
            IsoBootCertificate.UefiCa2023 => [IsoBootCertificate.UefiCa2023],
            _ => [IsoBootCertificate.UefiCa2023, IsoBootCertificate.Pca2011],
        };
        bool[] prompts = settings.NoPrompt ? [true, false] : [false];
        bool[] withBios = settings.Mode == IsoBootMode.BiosAndUefi ? [true, false] : [false];

        var root = WinPath.TrimTrailingSeparator(WinPath.Normalize(mediaRoot));
        var candidates = new List<IsoBootCandidate>();
        foreach (var group in groups)
        {
            var ca2023 = group == IsoBootCertificate.UefiCa2023;
            foreach (var bios in withBios)
            {
                foreach (var noPrompt in prompts)
                {
                    var notes = new List<string>();
                    if (settings.Mode == IsoBootMode.BiosAndUefi && !bios)
                    {
                        notes.Add($"{BiosBootSector} est absent du support : l'ISO ne démarrera qu'en mode UEFI.");
                    }

                    if (settings.NoPrompt && !noPrompt)
                    {
                        notes.Add($"{WinPath.GetFileName(UefiImageFor(true, ca2023))} est absent du support : l'ISO affichera « Press any key to boot from CD or DVD » au démarrage UEFI.");
                    }

                    candidates.Add(new IsoBootCandidate
                    {
                        Certificate = group,
                        BiosBootFile = bios ? WinPath.Combine(root, BiosBootSector) : null,
                        UefiBootFile = WinPath.Combine(root, UefiImageFor(noPrompt, ca2023)),
                        NoPrompt = noPrompt,
                        Notes = notes,
                    });
                }
            }
        }

        return candidates;
    }
}

/// <summary>
/// Ligne de commande oscdimg.exe (ADK) d'un ISO amorçable, selon la commande de Microsoft (KB947024) :
/// <c>-m -o -u2 -udfver102 -l&lt;étiquette&gt; -bootdata:2#p0,e,b"&lt;etfsboot.com&gt;"#pEF,e,b"&lt;efisys.bin&gt;" "&lt;racine&gt;" "&lt;iso&gt;"</c>.
/// <c>-m</c> lève la limite de taille, <c>-o</c> déduplique les fichiers identiques, <c>-u2 -udfver102</c> produit un
/// système de fichiers UDF 1.02 seul ; un ISO UEFI seul utilise <c>-bootdata:1#pEF,e,b"&lt;efisys.bin&gt;"</c>.
/// Les chemins des fichiers d'amorçage sont entre guillemets à l'intérieur de <c>-bootdata</c> (forme de W10UI).
/// </summary>
public static class OscdimgCommandLine
{
    /// <summary>Arguments d'oscdimg pour un candidat d'amorçage.</summary>
    public static string Build(string mediaRoot, string isoPath, string label, IsoBootCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return Build(mediaRoot, isoPath, label, candidate.BiosBootFile, candidate.UefiBootFile);
    }

    /// <summary>
    /// Arguments d'oscdimg. <paramref name="biosBootFile"/> null : ISO UEFI seul.
    /// </summary>
    /// <exception cref="ArgumentException">Étiquette non valide (voir <see cref="IsoVolumeLabel"/>) ou chemin vide ou contenant un guillemet.</exception>
    public static string Build(string mediaRoot, string isoPath, string label, string? biosBootFile, string uefiBootFile)
    {
        RequirePath(isoPath, nameof(isoPath));
        return BuildPrefix(mediaRoot, label, biosBootFile, uefiBootFile) + " " + CommandLine.QuoteAlways(isoPath);
    }

    /// <summary>Arguments fixes. Le script ajoute le nom provisoire choisi au moment de la création.</summary>
    internal static string BuildPrefix(string mediaRoot, string label, string? biosBootFile, string uefiBootFile)
    {
        RequirePath(mediaRoot, nameof(mediaRoot));
        RequirePath(uefiBootFile, nameof(uefiBootFile));
        if (biosBootFile is not null)
        {
            RequirePath(biosBootFile, nameof(biosBootFile));
        }

        if (IsoVolumeLabel.Validate(label) is { } problem)
        {
            throw new ArgumentException($"Étiquette de volume non valide « {label} » : {problem}.", nameof(label));
        }

        var bootData = biosBootFile is null
            ? $"-bootdata:1#pEF,e,b\"{uefiBootFile}\""
            : $"-bootdata:2#p0,e,b\"{biosBootFile}\"#pEF,e,b\"{uefiBootFile}\"";
        return $"-m -o -u2 -udfver102 -l{label} {bootData} "
            + CommandLine.QuoteAlways(WinPath.TrimTrailingSeparator(mediaRoot));
    }

    private static void RequirePath(string value, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, name);
        if (value.Contains('"', StringComparison.Ordinal))
        {
            throw new ArgumentException($"Chemin non valide (guillemet) : {value}", name);
        }
    }
}
