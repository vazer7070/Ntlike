using System.Text.RegularExpressions;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.PostSetup;

/// <summary>Libellés et messages courts des pages « Logiciels », « Post-installation » et « Commandes ».</summary>
internal static partial class PostSetupText
{
    public static IReadOnlyList<Choice<SoftwareKind>> SoftwareKinds { get; } = Choices.ForEnum<SoftwareKind>(Kind);

    public static IReadOnlyList<Choice<ScriptKind>> ScriptKinds { get; } = Choices.ForEnum<ScriptKind>(k => k switch
    {
        ScriptKind.Cmd => "cmd",
        ScriptKind.Registry => "Registre (.reg)",
        _ => "PowerShell",
    });

    public static IReadOnlyList<Choice<BuildCommandKind>> CommandKinds { get; } = Choices.ForEnum<BuildCommandKind>(k => k switch
    {
        BuildCommandKind.Cmd => "cmd",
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

    public static IReadOnlyList<string> PhaseLabels { get; } = Phases.Select(p => p.Label).ToList();

    public static IReadOnlyList<string> StageLabels { get; } = Stages.Select(s => s.Label).ToList();

    public static IReadOnlyList<Choice<PostSetupLaunch>> Launches { get; } = Choices.ForEnum<PostSetupLaunch>(PostSetupTriggers.Label);

    public static IReadOnlyList<Choice<RestartBehavior>> Restarts { get; } = Choices.ForEnum<RestartBehavior>(r => r switch
    {
        RestartBehavior.WhenRequested => "Aussitôt, si l'élément le demande",
        RestartBehavior.Always => "Toujours, après l'élément",
        _ => "À la fin, si l'élément le demande",
    });

    public static IReadOnlyList<Choice<SoftwareSnapin>> Snapins { get; } = Choices.ForEnum<SoftwareSnapin>(s => s switch
    {
        SoftwareSnapin.Only => "Snapin seulement",
        SoftwareSnapin.Never => "Image seulement",
        _ => "Image et snapin",
    });

    public static IReadOnlyList<Choice<RegistryBitness>> RegistryViews { get; } = Choices.ForEnum<RegistryBitness>(b => b == RegistryBitness.Bits32 ? "32 bits" : "64 bits");

    public static IReadOnlyList<Choice<DetectionKind?>> DetectionKinds { get; } =
    [
        new(null, "Aucune"),
        new(DetectionKind.Msi, "Produit MSI"),
        new(DetectionKind.File, "Fichier"),
        new(DetectionKind.Registry, "Registre"),
        new(DetectionKind.Script, "Script"),
    ];

    /// <summary>Libellé d'un jeton ou d'une variable <c>NTLIKE_*</c>, sans préfixe ; son nom s'il est inconnu.</summary>
    public static string VariableLabel(string name) => name.ToUpperInvariant() switch
    {
        "STAGE" => "Moment de la construction",
        "MOUNT" => "Image montée",
        "MEDIA" => "Support",
        "WORKSPACE" => "Espace de travail",
        "OUTPUT" => "Dossier de sortie",
        "TEMP" => "Fichiers temporaires",
        "PRESET" => "Dossier du preset",
        "INSTALL_IMAGE" => "Fichier install.wim",
        "IMAGE_FILE" => "Fichier de l'image montée",
        "INDEX" => "Index de l'image",
        "EDITION" => "Édition",
        "EDITION_ID" => "Identifiant de l'édition",
        "ARCHITECTURE" => "Architecture",
        "BUILD" => "Numéro de build",
        "HIVE_SOFTWARE" => "Ruche SOFTWARE chargée",
        "HIVE_SYSTEM" => "Ruche SYSTEM chargée",
        "HIVE_DEFAULT" => "Ruche DEFAULT chargée",
        "HIVE_DEFAULTUSER" => "Ruche du profil par défaut chargée",
        _ => name,
    };

    public static string Kind(SoftwareKind kind) => kind switch
    {
        SoftwareKind.Msi => "MSI",
        SoftwareKind.Exe => "EXE",
        SoftwareKind.Msix => "MSIX",
        SoftwareKind.Winget => "winget",
        SoftwareKind.Chocolatey => "Chocolatey",
        SoftwareKind.Command => "Commande",
        SoftwareKind.Registry => "Registre (.reg)",
        _ => "PowerShell",
    };

    public static int RankOf<T>(IReadOnlyList<Choice<T>> choices, T value) =>
        choices.TakeWhile(c => !EqualityComparer<T>.Default.Equals(c.Value, value)).Count();

    public static string LabelOf<T>(IReadOnlyList<Choice<T>> choices, T value) =>
        choices.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value))?.Label ?? value?.ToString() ?? string.Empty;

    /// <summary>
    /// Message du moteur sans le nom de l'élément, déjà visible (« « 7-Zip » : fichier introuvable. », « Logiciel n° 2 : … »).
    /// </summary>
    public static string Message(ValidationIssue issue)
    {
        var text = ItemPrefix().Replace(issue.Message, string.Empty, 1);
        return text.Length == 0 ? issue.Message : char.ToUpperInvariant(text[0]) + text[1..];
    }

    [GeneratedRegex(@"^(« .*? »|(Logiciel|Script) n° \d+) : (?=\S)")]
    private static partial Regex ItemPrefix();
}
