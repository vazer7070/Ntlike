using System.Globalization;
using Ntlike.Core.Dism.Parsing;
using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Dism;

/// <summary>Code d'erreur connu de DISM (ou de Windows), avec explication et piste de résolution en français.</summary>
/// <param name="Code">
/// Code normalisé : code Win32 (ex. 87) pour les HRESULT <c>0x8007xxxx</c> (HRESULT_FROM_WIN32), sinon le HRESULT
/// (ex. <c>0x800F081F</c>).
/// </param>
/// <param name="SymbolicName">Nom symbolique (ex. <c>CBS_E_SOURCE_MISSING</c>), null s'il n'est pas vérifié.</param>
/// <param name="Explanation">Signification (français).</param>
/// <param name="Remediation">Cause probable et résolution (français).</param>
public sealed record DismErrorEntry(uint Code, string? SymbolicName, string Explanation, string Remediation)
{
    /// <summary>Code de réussite (3010 : redémarrage requis ; 1641 : redémarrage lancé).</summary>
    public bool IsSuccess { get; init; }

    /// <summary>Cause documentée propre à <c>/Apply-Image</c>, ajoutée à l'explication de l'échec ; null sans objet.</summary>
    public string? ApplyImageNote { get; init; }

    /// <summary>Code Win32 (affiché en décimal par DISM, ex. <c>Error: 87</c>).</summary>
    public bool IsWin32 => Code <= 0xFFFF;

    /// <summary>HRESULT équivalent (ex. 87 → <c>0x80070057</c>).</summary>
    public uint HResult => IsWin32 && Code != 0 ? 0x80070000u | Code : Code;

    /// <summary>Code tel que DISM l'affiche : décimal pour Win32 (<c>87</c>), hexadécimal sinon (<c>0x800F081F</c>).</summary>
    public string CodeText => DismErrors.FormatCode(Code);

    /// <summary>Code de sortie de dism.exe correspondant (entier signé : un HRESULT est négatif).</summary>
    public int ExitCode => unchecked((int)Code);

    /// <summary>Explication suivie de la résolution, pour l'affichage.</summary>
    public string FullText => $"{Explanation} Solution : {Remediation}";
}

/// <summary>
/// Catalogue des codes d'erreur rencontrés avec DISM (servicing CBS, API DISM, WIMGAPI, Win32) et enrichissement des
/// échecs en <see cref="DismException"/>. Recherche par HRESULT (<c>0x800f081f</c>), code Win32 (<c>87</c>) ou code de
/// sortie du processus (y compris un HRESULT négatif sur 32 bits, ex. <c>-2146498529</c>).
/// </summary>
/// <remarks>
/// Les noms symboliques marqués null et certaines significations ne sont pas confirmés par une source Microsoft
/// (voir docs/dev/modules/a-dism-images.md).
/// </remarks>
public static class DismErrors
{
    /// <summary>
    /// Codes de sortie de réussite de dism.exe (3010 = redémarrage requis). Une commande <c>/Online</c> accepte en plus 1641
    /// (<see cref="OnlineSuccessExitCodes"/>).
    /// </summary>
    public static IReadOnlyList<int> SuccessExitCodes { get; } = [0, 3010];

    /// <summary>Codes de réussite d'une commande <c>/Online</c> : 0, 3010 et 1641 (redémarrage lancé).</summary>
    public static IReadOnlyList<int> OnlineSuccessExitCodes { get; } = [0, 3010, 1641];

    /// <summary>Enregistrement refusé : un démontage précédent, arrêté par un fichier resté ouvert, n'a fait que la moitié du travail.</summary>
    internal const uint HalfUnmounted = 0xC142011D;

    /// <summary>Réponse de <c>/Unmount-Image</c> quand rien n'est monté dans le dossier, lue sur DISM 10.0.26100.</summary>
    internal const int NothingMounted = 50;

    private static readonly DismErrorEntry[] Entries =
    [
        // ----- Réussite -----
        new(3010, "ERROR_SUCCESS_REBOOT_REQUIRED",
            "Opération réussie ; un redémarrage est nécessaire pour la terminer.",
            "Aucune action pour une image hors ligne ; redémarrez le système pour une opération en ligne.") { IsSuccess = true },
        new(1641, "ERROR_SUCCESS_REBOOT_INITIATED",
            "Opération réussie ; un redémarrage a été lancé.",
            "Aucune (opérations en ligne uniquement).") { IsSuccess = true },

        // ----- Maintenance (CBS) -----
        new(0x800F081F, "CBS_E_SOURCE_MISSING",
            "Les fichiers sources de la fonctionnalité ou de la capacité sont introuvables.",
            @"Indiquez une source de la même build : sources\sxs pour NetFx3, « Languages and Optional Features » pour les capacités."),
        new(0x800F0906, "CBS_E_DOWNLOAD_FAILURE",
            "Les fichiers sources n'ont pas pu être téléchargés (Windows Update inaccessible).",
            "Utilisez une source locale (/Source) avec /LimitAccess."),
        new(0x800F0907, "CBS_E_GROUPPOLICY_DISALLOWED",
            "Une stratégie réseau ou de groupe empêche le téléchargement du contenu.",
            "Configurez la stratégie d'installation des composants facultatifs ou fournissez une source locale (/Source)."),
        new(0x800F0922, "CBS_E_INSTALLERS_FAILED",
            "Un programme d'installation avancé ou une étape de maintenance a échoué.",
            @"Vérifiez l'édition, l'architecture et la build de la mise à jour, puis le journal DISM et CBS.log de l'image."),
        new(0x800F0954, "CBS_E_NO_OPTIONAL_CONTENT_FOUND_ON_UPDATE_SERVERS",
            "Contenu facultatif introuvable sur le serveur de mises à jour (WSUS).",
            "Fournissez le support « Languages and Optional Features » de la même build."),
        new(0x800F0950, null,
            "Échec de l'ajout d'une capacité ou de l'activation d'une fonctionnalité.",
            "Utilisez une source locale correspondant à la build (/Source) avec /LimitAccess."),
        new(0x800F0838, null,
            "La mise à jour cumulative exige d'abord une mise à jour de point de contrôle (checkpoint).",
            "Placez la mise à jour et ses points de contrôle seuls dans un même dossier, ou installez d'abord le point de contrôle."),
        new(0x800F0823, "CBS_E_NEW_SERVICING_STACK_REQUIRED",
            "Le paquet exige une pile de maintenance plus récente.",
            "Ajoutez d'abord la pile de maintenance (SSU) ou la mise à jour cumulative combinée."),
        new(0x800F0985, "PSFX_E_APPLY_REVERSE_DELTA_FAILED",
            "Un delta inverse de mise à jour (PSF) n'a pas pu être appliqué.",
            "Partez d'un support de base propre ou plus récent."),
        new(0x800F0806, null,
            "Des opérations sont en attente dans l'image.",
            "Nettoyez les composants avant d'activer NetFx3, ou annulez les actions en attente (/RevertPendingActions)."),
        new(0x800F082F, null,
            "Erreur signalée lors d'une maintenance en attente ou interrompue.",
            "Annulez les actions en attente (/Cleanup-Image /RevertPendingActions) et consultez le journal DISM."),
        new(0x800F0820, null,
            "Opération annulée.",
            "Relancez l'opération sans l'interrompre."),
        new(0x800F0805, "CBS_E_INVALID_PACKAGE",
            "Le paquet n'est pas un paquet Windows valide.",
            "Vérifiez que le paquet correspond à l'architecture et à la build de l'image, ou téléchargez-le de nouveau."),
        new(0x800F080C, "DISMAPI_E_UNKNOWN_FEATURE",
            "La fonctionnalité n'existe pas dans le paquet.",
            "Vérifiez le nom exact avec /Get-Features."),
        new(0x800F0831, "CBS_E_STORE_CORRUPTION",
            "Le magasin de composants est endommagé.",
            "Réparez-le (/Cleanup-Image /RestoreHealth /Source:wim:<fichier>:<index> /LimitAccess) ou partez d'une image saine."),
        new(0x800F0830, "CBS_E_IMAGE_UNSERVICEABLE",
            "L'image ne peut plus être maintenue.",
            "Partez d'une image d'origine propre."),
        new(0x800F0911, "CBS_E_SOURCE_MODIFIED",
            "La source a été modifiée pendant l'opération.",
            "Utilisez une source stable et relancez l'opération."),
        new(0x800F0821, "CBS_E_ABORT",
            "Transaction de maintenance interrompue (délai dépassé).",
            "Relancez ; vérifiez l'espace disque et l'antivirus."),
        new(0x800F0825, "CBS_E_CANNOT_UNINSTALL",
            "Le paquet ne peut pas être désinstallé.",
            "Laissez le paquet en place (paquet permanent, ou intégré définitivement par /ResetBase)."),
        new(0x800F0920, "CBS_E_HANG_DETECTED",
            "Blocage détecté pendant la maintenance.",
            "Relancez l'opération ; consultez le journal DISM, puis CBS.log."),
        new(0x800F0902, "DISMAPI_E_BUSY",
            "L'infrastructure de maintenance des paquets et fonctionnalités est occupée.",
            "Patientez puis réessayez."),
        new(0x800F0982, "PSFX_E_MATCHING_COMPONENT_NOT_FOUND",
            "Composant correspondant introuvable lors de l'application d'une mise à jour (PSF).",
            "Vérifiez que la mise à jour correspond à la build ; partez d'un support propre ou plus récent."),
        new(0x800F0984, "PSFX_E_MATCHING_BINARY_MISSING",
            "Fichier binaire correspondant manquant lors de l'application d'une mise à jour (PSF).",
            "Vérifiez que la mise à jour correspond à la build ; partez d'un support propre ou plus récent."),
        new(0x800F0986, "PSFX_E_APPLY_FORWARD_DELTA_FAILED",
            "Un delta direct de mise à jour (PSF) n'a pas pu être appliqué.",
            "Partez d'un support de base propre ou plus récent."),
        new(0x800F0987, "PSFX_E_NULL_DELTA_HYDRATION_FAILED",
            "L'hydratation d'un delta nul de mise à jour (PSF) a échoué.",
            "Partez d'un support de base propre ou plus récent."),
        new(0x800F0988, "PSFX_E_INVALID_DELTA_COMBINATION",
            "Combinaison de deltas de mise à jour (PSF) invalide.",
            "Partez d'un support de base propre ou plus récent."),
        new(0x800F0989, "PSFX_E_REVERSE_DELTA_MISSING",
            "Delta inverse de mise à jour (PSF) manquant.",
            "Partez d'un support de base propre ou plus récent."),
        new(0x800F0991, "PSFX_E_MISSING_PAYLOAD_FILE",
            "Fichier de charge utile de mise à jour (PSF) manquant.",
            "Téléchargez de nouveau la mise à jour ; partez d'un support propre."),

        // ----- Magasin de composants et applications (HRESULT_FROM_WIN32) -----
        new(14098, "ERROR_SXS_COMPONENT_STORE_CORRUPT",
            "Le magasin de composants (WinSxS) est endommagé.",
            "Réparez-le avec /Cleanup-Image /RestoreHealth et une source saine, ou partez d'une image d'origine propre."),
        new(14107, "ERROR_SXS_TRANSACTION_CLOSURE_INCOMPLETE",
            "Transaction de composants incomplète : des composants requis manquent.",
            "Réparez le magasin de composants ou partez d'une image d'origine propre."),
        new(14081, "ERROR_SXS_ASSEMBLY_MISSING",
            "Un composant référencé est absent du magasin de composants.",
            "Intégrez d'abord les mises à jour prérequises ou réparez le magasin de composants."),
        new(15602, "ERROR_INSTALL_INVALID_PACKAGE",
            "Les données du paquet d'application ne sont pas valides.",
            "Téléchargez de nouveau le paquet, signé, avec toutes ses dépendances."),

        // ----- API DISM -----
        new(0xC0040001, "DISMAPI_E_DISMAPI_NOT_INITIALIZED",
            "L'API DISM n'est pas initialisée.",
            "Relancez l'opération ; vérifiez l'installation de DISM (ADK)."),
        new(0xC0040007, "DISMAPI_E_UNABLE_TO_UNMOUNT_IMAGE_PATH",
            "Impossible de démonter l'image.",
            "Fermez les programmes qui utilisent le dossier de montage, puis réessayez ou exécutez /Cleanup-Mountpoints."),
        new(0xC004000A, "DISMAPI_E_OPEN_HANDLES_UNABLE_TO_UNMOUNT_IMAGE_PATH",
            "Des fichiers ouverts empêchent le démontage de l'image.",
            "Fermez les programmes ouverts dans le dossier de montage (Explorateur, consoles, antivirus), puis réessayez."),
        new(0xC004000B, "DISMAPI_E_OPEN_HANDLES_UNABLE_TO_MOUNT_IMAGE_PATH",
            "Des fichiers ouverts empêchent le montage de l'image.",
            "Fermez les programmes qui accèdent au dossier de montage ou au fichier image, puis réessayez."),
        new(0xC004000C, "DISMAPI_E_OPEN_HANDLES_UNABLE_TO_REMOUNT_IMAGE_PATH",
            "Des fichiers ouverts empêchent le remontage de l'image.",
            "Fermez les programmes qui accèdent au dossier de montage, puis réessayez /Remount-Image."),
        new(0xC004000D, "DISMAPI_E_PARENT_FEATURE_DISABLED",
            "Une fonctionnalité parente est désactivée.",
            "Ajoutez /All pour activer aussi les fonctionnalités parentes."),

        // ----- Montage (WIMGAPI / DISM) -----
        new(0xC1420117, null,
            "Démontage incomplet : des fichiers du dossier de montage sont encore ouverts.",
            "Fermez les programmes ouverts dans ce dossier ; à défaut, /Unmount-Image /Discard puis /Cleanup-Mountpoints."),
        new(HalfUnmounted, null,
            "Image à moitié démontée : elle ne peut plus être enregistrée.",
            "Si le démontage précédent l'enregistrait, c'est sans doute fait : démontez-la sans enregistrer."),
        new(0xC1420115, null,
            "Échec d'une opération de montage.",
            "Vérifiez les montages (/Get-MountedImageInfo), exécutez /Cleanup-Mountpoints, puis réessayez."),
        new(0xC1420127, null,
            "Échec d'une opération de montage, peut-être d'une image déjà montée.",
            "Vérifiez les montages (/Get-MountedImageInfo) et démontez l'autre image."),
        new(0xC142011C, null,
            "Échec d'une opération de montage.",
            "Vérifiez les montages (/Get-MountedImageInfo), exécutez /Cleanup-Mountpoints, puis réessayez."),
        new(0xC1420121, null,
            "Échec du montage du fichier WIM.",
            "Vérifiez que le fichier existe, sans lecture seule, et que le dossier de montage est vide, local et NTFS."),
        new(0xC1510111, null,
            "Échec du montage en écriture, souvent à cause d'un fichier WIM en lecture seule.",
            "Retirez l'attribut lecture seule du fichier ou montez l'image avec /ReadOnly."),
        new(0xC1510114, "DISMAPI_E_NEEDS_REMOUNT",
            "L'image doit être remontée avant toute opération de maintenance.",
            "Exécutez /Remount-Image sur le dossier de montage."),

        // ----- Win32 -----
        new(2, "ERROR_FILE_NOT_FOUND",
            "Le fichier spécifié est introuvable.",
            "Vérifiez le chemin (entre guillemets s'il contient des espaces) et la présence du fichier ou du paquet."),
        new(3, "ERROR_PATH_NOT_FOUND",
            "Le chemin d'accès spécifié est introuvable.",
            "Vérifiez que les dossiers de montage, de travail et de destination existent."),
        new(5, "ERROR_ACCESS_DENIED",
            "Accès refusé.",
            "Exécutez NTLike en tant qu'administrateur ; vérifiez l'antivirus et les droits.")
        {
            ApplyImageNote = "Image Windows 10 1607 avec le paquet Ubuntu (WSL) : capturez-la sans ce paquet (KB3179598).",
        },
        new(11, "ERROR_BAD_FORMAT",
            "Tentative de charger un programme au format incorrect.",
            "Utilisez un dism.exe 64 bits et des paquets de l'architecture de l'image ; pour exporter un ESD, essayez /Compress:fast."),
        new(13, "ERROR_INVALID_DATA",
            "Les données ne sont pas valides.",
            "Paquet ou image endommagé : téléchargez-le de nouveau."),
        new(50, "ERROR_NOT_SUPPORTED",
            "La requête n'est pas prise en charge.",
            "Ajoutez /All si une fonctionnalité parente est désactivée ; sinon l'option ne convient pas à ce type d'image."),
        new(87, "ERROR_INVALID_PARAMETER",
            "Le paramètre est incorrect.",
            "Utilisez un dism.exe au moins aussi récent que l'image (ADK) ; sinon, l'option est inconnue ou mal écrite.")
        {
            ApplyImageNote = "Un DISM de Windows 8.1 n'applique pas une image compressée par Compact OS (KB3082581).",
        },
        new(112, "ERROR_DISK_FULL",
            "Espace disque insuffisant.",
            "Libérez de l'espace ; placez l'espace de travail et /ScratchDir sur un grand volume local."),
        new(126, "ERROR_MOD_NOT_FOUND",
            "Le module spécifié est introuvable.",
            "Sans conséquence pour une mise à jour cumulative de WinRE ou WinPE ; ailleurs, vérifiez l'installation de DISM."),
        new(183, "ERROR_ALREADY_EXISTS",
            "Impossible de créer un fichier qui existe déjà.",
            "Videz la destination (dossier de montage, fichier d'export) ou choisissez-en une autre."),
        new(740, "ERROR_ELEVATION_REQUIRED",
            "L'opération requiert une élévation.",
            "Exécutez NTLike en tant qu'administrateur."),
        new(1392, "ERROR_FILE_CORRUPT",
            "Le fichier ou le dossier est endommagé et illisible.",
            "Image WIM/ESD ou support endommagé : vérifiez-le avec /CheckIntegrity et recopiez la source."),
        new(1450, "ERROR_NO_SYSTEM_RESOURCES",
            "Ressources système insuffisantes pour terminer l'opération.",
            "Fermez des applications et évitez les traitements en parallèle."),
        new(1726, "RPC_S_CALL_FAILED",
            "Le processus DismHost.exe s'est probablement arrêté.",
            "Réessayez ; vérifiez l'antivirus et consultez le journal DISM."),
        new(3017, "ERROR_FAIL_REBOOT_REQUIRED",
            "L'opération a échoué ; un redémarrage est nécessaire pour annuler les modifications.",
            "En ligne : redémarrez ; hors ligne : /Cleanup-Image /RevertPendingActions."),
        new(4350, "ERROR_FILE_OFFLINE",
            "Ce fichier n'est actuellement pas disponible sur cet ordinateur.",
            "Montez l'image sans /Optimize."),
    ];

    private static readonly Dictionary<uint, DismErrorEntry> ByCode = Entries.ToDictionary(e => Normalize(e.Code));

    /// <summary>Toutes les entrées du catalogue.</summary>
    public static IReadOnlyList<DismErrorEntry> All => Entries;

    /// <summary>Indique si le code de sortie de dism.exe est une réussite (0 ou 3010).</summary>
    public static bool IsSuccessExitCode(int exitCode) => SuccessExitCodes.Contains(exitCode);

    /// <summary>
    /// Indique si le code de sortie est une réussite pour ces arguments : 0 ou 3010, et 1641 si la commande porte sur le
    /// système en cours d'exécution (<see cref="IsOnline"/>).
    /// </summary>
    public static bool IsSuccessExitCode(int exitCode, string? arguments) => SuccessCodesFor(arguments).Contains(exitCode);

    /// <summary>Codes de réussite à accepter pour une ligne d'arguments.</summary>
    internal static IReadOnlyList<int> SuccessCodesFor(string? arguments) => IsOnline(arguments) ? OnlineSuccessExitCodes : SuccessExitCodes;

    /// <summary>Indique si la commande porte sur le système en cours d'exécution (option <c>/Online</c>).</summary>
    public static bool IsOnline(string? arguments) =>
        !string.IsNullOrWhiteSpace(arguments)
        && CommandLine.Split(arguments).Any(t => string.Equals(t, "/Online", StringComparison.OrdinalIgnoreCase));

    /// <summary>Normalise un code : un HRESULT <c>0x8007xxxx</c> devient le code Win32 <c>xxxx</c>.</summary>
    public static uint Normalize(uint code) => (code & 0xFFFF0000u) == 0x80070000u ? code & 0xFFFFu : code;

    /// <summary>Convertit un code de sortie (entier signé) en code non signé (<c>-2146498529</c> → <c>0x800F081F</c>).</summary>
    public static uint FromExitCode(int exitCode) => unchecked((uint)exitCode);

    /// <summary>
    /// Arrêt brutal d'un programme (code NTSTATUS, sauf Ctrl+C) ou manque de mémoire ou de ressources : recommencer peut réussir. Les erreurs de montage de
    /// DISM (<c>0xC142xxxx</c>) n'en sont pas.
    /// </summary>
    public static bool IsCrash(uint code) =>
        code is >= 0xC0000000 and <= 0xC0FFFFFF and not 0xC000013A
        || Normalize(code) is 8 or 14 or 1450 or 1455 or 1726;

    /// <summary>
    /// Magasin de composants endommagé, que <c>/RestoreHealth</c> peut réparer : <c>0x80073712</c> et <c>0x8007371B</c>. <c>0x800F081F</c> n'en est pas : ce
    /// sont des fichiers source qui manquent.
    /// </summary>
    public static bool IsStoreDamaged(uint code) => Normalize(code) is 14098 or 14107;

    /// <summary>Entrée du catalogue pour un code (HRESULT ou Win32), ou null si le code est inconnu.</summary>
    public static DismErrorEntry? Find(uint code) => ByCode.GetValueOrDefault(Normalize(code));

    /// <summary>Entrée pour un code de sortie de dism.exe (HRESULT négatif accepté), ou null.</summary>
    public static DismErrorEntry? FindByExitCode(int exitCode) => Find(FromExitCode(exitCode));

    /// <summary>Entrée pour un code texte (<c>0x800f081f</c>, <c>87</c>, <c>-2146498529</c>), ou null.</summary>
    public static DismErrorEntry? Find(string? codeText) =>
        DismOutput.TryParseErrorCode(codeText, out var code) ? Find(code) : null;

    /// <summary>Code tel que DISM l'affiche : décimal pour un code Win32 (<c>87</c>), hexadécimal sinon (<c>0x800F081F</c>).</summary>
    public static string FormatCode(uint code) => code <= 0xFFFF
        ? code.ToString(CultureInfo.InvariantCulture)
        : "0x" + code.ToString("X8", CultureInfo.InvariantCulture);

    /// <summary>
    /// Construit l'exception d'un échec de dism.exe : code affiché (<c>Error:</c>) ou déduit du code de sortie, message
    /// de DISM, explication du catalogue et chemin du journal.
    /// </summary>
    /// <param name="exitCode">Code de sortie du processus.</param>
    /// <param name="output">Sortie complète (standard et erreur).</param>
    /// <param name="arguments">Arguments de la commande (pour nommer l'opération), ou null.</param>
    /// <param name="logPathHint">Journal DISM attendu (option <c>/LogPath</c>), utilisé si la sortie n'en indique pas.</param>
    public static DismException CreateException(int exitCode, string? output, string? arguments = null, string? logPathHint = null)
    {
        output ??= string.Empty;
        var error = DismOutput.FindError(output);
        var code = error?.Code ?? FromExitCode(exitCode);
        var entry = Find(code) is { IsSuccess: false } found ? found : null;
        var codeText = error?.CodeText ?? FormatCode(code);
        var logPath = error?.LogPath ?? DismOutput.FindLogPath(output) ?? logPathHint;
        var operation = OperationName(arguments);

        var message = (operation is null ? "La commande DISM a échoué" : $"L'opération DISM {operation} a échoué")
            + $" (erreur {codeText}" + (entry?.SymbolicName is { } name ? $", {name}" : string.Empty) + ")";
        var detail = error?.Message ?? entry?.Explanation;
        if (!string.IsNullOrWhiteSpace(detail))
        {
            message += " : " + detail.TrimEnd();
        }

        if (!message.EndsWith('.'))
        {
            message += ".";
        }

        if (!string.IsNullOrWhiteSpace(logPath))
        {
            message += $" Journal DISM : {logPath}";
        }

        var explanation = entry is not null
            ? entry.FullText
            : "Code d'erreur absent du catalogue NTLike : consultez le journal DISM"
              + (string.IsNullOrWhiteSpace(logPath) ? "." : $" ({logPath}).");
        if (entry?.ApplyImageNote is { } note && string.Equals(operation, "/Apply-Image", StringComparison.OrdinalIgnoreCase))
        {
            explanation += " " + note;
        }

        return new DismException(message, exitCode, codeText, output, explanation);
    }

    /// <summary>Nom de l'opération DISM (ex. <c>/Mount-Image</c>) d'une ligne d'arguments, hors options globales et cible.</summary>
    public static string? OperationName(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return null;
        }

        foreach (var token in CommandLine.Split(arguments))
        {
            if (!token.StartsWith('/'))
            {
                continue;
            }

            var colon = token.IndexOf(':', StringComparison.Ordinal);
            var name = colon > 0 ? token[..colon] : token;
            if (!GlobalOptions.Contains(name))
            {
                return name;
            }
        }

        return null;
    }

    private static readonly HashSet<string> GlobalOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "/Image", "/Online", "/English", "/LogPath", "/LogLevel", "/ScratchDir", "/WinDir", "/SysDriveDir", "/Quiet",
        "/NoRestart", "/Format",
    };
}
