using Ntlike.Core.Linux;

namespace Ntlike.Core.Presets;

/// <summary>
/// Preset : configuration réutilisable décrivant l'ensemble des modifications à appliquer à une image Windows.
/// Sérialisé en JSON (voir <c>docs/presets.md</c>). Toutes les listes de composants acceptent des motifs à jokers.
/// </summary>
/// <remarks>
/// Propriété des fichiers d'options (modifications additives uniquement, jamais de renommage) :
/// ComponentOptions/FeatureOptions/UpdateOptions/DriverOptions → module Composants ;
/// RegistryOptions/ServiceOptions/SystemSettingsOptions → module Registre ;
/// UnattendOptions/DomainJoinOptions → module Unattend ; PostSetupOptions → module Post-installation ;
/// DeploymentOptions → module Déploiement ; OutputOptions/BootImageOptions → module Image (DISM).
/// </remarks>
public sealed class Preset
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string Name { get; set; } = "Nouveau preset";

    /// <summary>Système des images à personnaliser.</summary>
    public PresetSystem System { get; set; }

    public string? Description { get; set; }

    public string? Author { get; set; }

    public DateTimeOffset? CreatedAt { get; set; }

    public DateTimeOffset? ModifiedAt { get; set; }

    /// <summary>Suppression d'applications, capacités, fonctionnalités, paquets et fichiers.</summary>
    public ComponentOptions Components { get; set; } = new();

    /// <summary>Activation de fonctionnalités, ajout de capacités et d'applications provisionnées.</summary>
    public FeatureOptions Features { get; set; } = new();

    /// <summary>Langues de Windows, de WinRE et du programme d'installation.</summary>
    public LanguageOptions Languages { get; set; } = new();

    /// <summary>Intégration de mises à jour (.msu/.cab).</summary>
    public UpdateOptions Updates { get; set; } = new();

    /// <summary>Intégration et suppression de pilotes.</summary>
    public DriverOptions Drivers { get; set; } = new();

    /// <summary>Réglages du registre hors ligne (catalogue, fichiers .reg, opérations personnalisées).</summary>
    public RegistryOptions Registry { get; set; } = new();

    /// <summary>Mode de démarrage des services.</summary>
    public ServiceOptions Services { get; set; } = new();

    /// <summary>Paramètres système hors ligne (langue, fuseau, associations, fichiers, OEM).</summary>
    public SystemSettingsOptions Settings { get; set; } = new();

    /// <summary>Éléments ajoutés à Windows : certificats, réseau, services, tâches, raccourcis, polices, stratégies.</summary>
    public AdditionOptions Additions { get; set; } = new();

    /// <summary>Commandes libres exécutées à chaque étape de la construction.</summary>
    public List<BuildCommandItem> Commands { get; set; } = new();

    /// <summary>Fichier de réponses (unattend.xml / autounattend.xml).</summary>
    public UnattendOptions Unattend { get; set; } = new();

    /// <summary>Jonction au domaine.</summary>
    public DomainJoinOptions Domain { get; set; } = new();

    /// <summary>Logiciels et scripts exécutés après l'installation.</summary>
    public PostSetupOptions PostSetup { get; set; } = new();

    /// <summary>Certificats Secure Boot des ordinateurs installés.</summary>
    public SecureBootOptions SecureBoot { get; set; } = new();

    /// <summary>Images de démarrage (boot.wim) et de récupération (WinRE).</summary>
    public BootImageOptions BootImage { get; set; } = new();

    /// <summary>Contenu du support d'installation.</summary>
    public MediaOptions Media { get; set; } = new();

    /// <summary>Reconstruction, compression, découpage et création d'ISO.</summary>
    public OutputOptions Output { get; set; } = new();

    /// <summary>Rapport, inventaires, identité et points de reprise de la construction.</summary>
    public PresetBuildOptions Build { get; set; } = new();

    /// <summary>Intégrations FOG, WDS et kit de déploiement réseau.</summary>
    public DeploymentOptions Deployment { get; set; } = new();

    /// <summary>Essai de l'image construite dans une machine virtuelle.</summary>
    public TrialOptions Trial { get; set; } = new();

    /// <summary>Modifications d'une image Linux.</summary>
    public LinuxOptions Linux { get; set; } = new();
}

/// <summary>Cibles d'image pour les pilotes et mises à jour.</summary>
[Flags]
public enum ImageTargets
{
    None = 0,

    /// <summary>Image d'installation (install.wim).</summary>
    Install = 1,

    /// <summary>Environnement de récupération (Winre.wim dans l'image d'installation).</summary>
    WinRE = 2,

    /// <summary>boot.wim index 1 (Windows PE).</summary>
    BootWinPE = 4,

    /// <summary>boot.wim index 2 (programme d'installation).</summary>
    BootSetup = 8,

    Boot = BootWinPE | BootSetup,

    All = Install | WinRE | Boot,
}
