using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.PostSetup;

/// <summary>Libellés et messages courts des pages « Logiciels », « Post-installation » et « Commandes ».</summary>
internal static class PostSetupText
{
    /// <summary>
    /// Messages affichés sous un champ, où le nom de l'élément et celui de la propriété sont déjà visibles. Le message complet du
    /// moteur est en infobulle.
    /// </summary>
    private static readonly Dictionary<string, string> Short = new(StringComparer.Ordinal)
    {
        ["NTL-PRESET-027"] = "Jeton inconnu.",
        ["NTL-PRESET-028"] = "Chemin relatif : {preset}\\ le rattache au dossier du preset.",
        ["NTL-POST-001"] = "Fichier introuvable.",
        ["NTL-POST-003"] = "Un fichier est attendu, pas un dossier.",
        ["NTL-POST-005"] = "Ignoré pour un paquet.",
        ["NTL-POST-006"] = "Extension inattendue pour ce type.",
        ["NTL-POST-007"] = "Sans argument silencieux, l'installateur peut rester bloqué.",
        ["NTL-POST-013"] = "Fichier introuvable.",
        ["NTL-POST-015"] = "À enregistrer en UTF-8 avec BOM : les accents seraient perdus.",
        ["NTL-POST-021"] = "Lisible par tous les utilisateurs du poste.",
        ["NTL-POST-022"] = "Paquet installé avec les seuls droits de l'utilisateur.",
        ["NTL-POST-026"] = "Ignoré pour ce type.",
        ["NTL-POST-027"] = "Ignoré pour ce type.",
        ["NTL-POST-029"] = "Identifiant du Microsoft Store, inutilisable avant l'ouverture de session.",
        ["NTL-POST-036"] = "winget n'est pas pris en charge par cette version de Windows.",
        ["NTL-POST-039"] = "Extension inattendue pour ce type.",
        ["NTL-POST-042"] = "Sysprep n'est pas pris en charge sous le compte SYSTEM.",
        ["NTL-POST-101"] = "Sans nom.",
        ["NTL-POST-102"] = "Nom déjà utilisé.",
        ["NTL-POST-103"] = "Fichier ou commande à indiquer.",
        ["NTL-POST-104"] = "Identifiant à indiquer.",
        ["NTL-POST-105"] = "Adresse https attendue.",
        ["NTL-POST-106"] = "Adresse https attendue.",
        ["NTL-POST-107"] = "Extension inattendue pour ce type.",
        ["NTL-POST-108"] = "Réseau nécessaire, mais son attente est désactivée.",
        ["NTL-POST-109"] = "Sans fichier de réponses, attend l'ouverture de session d'un administrateur.",
        ["NTL-POST-110"] = "Fichier de réponses personnalisé : attend l'ouverture de session d'un administrateur.",
        ["NTL-POST-111"] = "Sans élévation : une installation pour la machine échouera.",
        ["NTL-POST-112"] = "Délai illimité.",
        ["NTL-POST-113"] = "Seul le code 0 sera accepté.",
        ["NTL-POST-114"] = "Sans nom.",
        ["NTL-POST-115"] = "Script vide.",
        ["NTL-POST-116"] = "Fichier ignoré : le texte est utilisé.",
        ["NTL-POST-117"] = "Extension inattendue pour ce type.",
        ["NTL-POST-118"] = "Au moins 1 seconde.",
        ["NTL-POST-119"] = "Chemin local sans accent attendu : le dossier par défaut sera utilisé.",
        ["NTL-POST-120"] = "Ignoré pour une adresse.",
        ["NTL-POST-121"] = "Les identifiants de l'adresse seraient lisibles dans l'image.",
        ["NTL-POST-122"] = "64 caractères hexadécimaux attendus.",
        ["NTL-POST-123"] = "Lettres, chiffres et . _ + - seulement.",
        ["NTL-POST-124"] = "Copierait toute la racine du lecteur ou du partage.",
        ["NTL-POST-125"] = "Adresse https sans identifiants attendue.",
    };

    public static IReadOnlyList<Choice<SoftwareKind>> SoftwareKinds { get; } = Choices.ForEnum<SoftwareKind>(Kind);

    public static IReadOnlyList<Choice<ScriptKind>> ScriptKinds { get; } = Choices.ForEnum<ScriptKind>(k => k switch
    {
        ScriptKind.Cmd => "Commandes (.cmd)",
        _ => "PowerShell",
    });

    public static IReadOnlyList<Choice<BuildCommandKind>> CommandKinds { get; } = Choices.ForEnum<BuildCommandKind>(k => k switch
    {
        BuildCommandKind.Cmd => "Commandes (.cmd)",
        BuildCommandKind.Dism => "DISM",
        _ => "PowerShell",
    });

    /// <summary>Phases, dans l'ordre de leur exécution sur le poste.</summary>
    public static IReadOnlyList<Choice<PostSetupPhase>> Phases { get; } = Choices.ForEnum<PostSetupPhase>(p => p switch
    {
        PostSetupPhase.FirstLogon => "Première ouverture de session",
        PostSetupPhase.EveryUserFirstLogon => "Première session de chaque utilisateur",
        _ => "Fin de l'installation (SYSTEM)",
    });

    /// <summary>Moments de la construction, dans l'ordre où le plan les atteint.</summary>
    public static IReadOnlyList<Choice<BuildStage>> Stages { get; } =
    [
        new(BuildStage.BeforeBuild, "Avant la construction"),
        new(BuildStage.SourceReady, "Source prête"),
        new(BuildStage.ImageMounted, "Édition montée"),
        new(BuildStage.WinREMounted, "WinRE monté"),
        new(BuildStage.RegistryLoaded, "Registre de l'édition chargé"),
        new(BuildStage.BeforeUnmount, "Édition modifiée, avant démontage"),
        new(BuildStage.WinPEMounted, "Windows PE monté (boot.wim 1)"),
        new(BuildStage.SetupMounted, "Programme d'installation monté (boot.wim 2)"),
        new(BuildStage.MediaReady, "Support prêt, avant l'ISO"),
        new(BuildStage.AfterBuild, "Après la construction"),
    ];

    public static string Kind(SoftwareKind kind) => kind switch
    {
        SoftwareKind.Msi => "MSI",
        SoftwareKind.Exe => "EXE",
        SoftwareKind.Msix => "MSIX",
        SoftwareKind.Winget => "winget",
        SoftwareKind.Chocolatey => "Chocolatey",
        SoftwareKind.Command => "Commande",
        _ => "PowerShell",
    };

    public static int RankOf<T>(IReadOnlyList<Choice<T>> choices, T value) =>
        choices.TakeWhile(c => !EqualityComparer<T>.Default.Equals(c.Value, value)).Count();

    public static string LabelOf<T>(IReadOnlyList<Choice<T>> choices, T value) =>
        choices.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value))?.Label ?? value?.ToString() ?? string.Empty;

    /// <summary>Message court d'un problème du moteur.</summary>
    public static string Message(ValidationIssue issue) => Short.GetValueOrDefault(issue.Code, issue.Message);
}
