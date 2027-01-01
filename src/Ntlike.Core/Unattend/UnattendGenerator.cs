using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Unattend;

/// <summary>Scénario de génération du fichier de réponses.</summary>
public enum UnattendScenario
{
    /// <summary><c>autounattend.xml</c> à la racine d'un ISO/clé USB : toutes les passes, y compris windowsPE (disque, édition, clé).</summary>
    MediaInstall,

    /// <summary>Fichier copié dans l'image (<c>Windows\Panther\unattend.xml</c>) : specialize et oobeSystem.</summary>
    ImageEmbedded,

    /// <summary>Fichier passé à <c>sysprep /generalize /oobe /unattend:</c> (référence capturée par FOG) : generalize, specialize, oobeSystem.</summary>
    Sysprep,

    /// <summary>Fichier de réponses du client WDS (passe windowsPE uniquement : identifiants WDS, sélection d'image, disque).</summary>
    WdsClient,
}

/// <summary>Paramètres de connexion WDS pour le scénario <see cref="UnattendScenario.WdsClient"/>.</summary>
public sealed class WdsClientSettings
{
    /// <summary>Domaine du compte de connexion au serveur WDS (facultatif).</summary>
    public string? Domain { get; init; }

    /// <summary>Compte de connexion au serveur WDS ; sans compte, le client WDS demande les identifiants.</summary>
    public string? Username { get; init; }

    /// <summary>Mot de passe du compte WDS, écrit en clair dans le fichier (le client WDS ne sait pas lire une valeur masquée).</summary>
    public string? Password { get; init; }

    /// <summary>Groupe d'images WDS de l'image d'installation.</summary>
    public string ImageGroup { get; init; } = "NTLike";

    /// <summary>Nom de l'image d'installation dans WDS ; null = choisie dans le client WDS.</summary>
    public string? ImageName { get; init; }

    /// <summary>Nom du fichier de l'image dans le groupe (ex. <c>install.wim</c>), facultatif.</summary>
    public string? FileName { get; init; }
}

/// <summary>Demande de génération.</summary>
public sealed class UnattendRequest
{
    /// <summary>Scénario (passes produites et placement prévu).</summary>
    public required UnattendScenario Scenario { get; init; }

    /// <summary>Options du fichier de réponses du preset.</summary>
    public required UnattendOptions Options { get; init; }

    /// <summary>Jonction au domaine ou au groupe de travail (passe specialize, comptes du domaine en oobeSystem).</summary>
    public DomainJoinOptions Domain { get; init; } = new();

    /// <summary>Architecture effective (si <c>Options.Architecture</c> est null).</summary>
    public ImageArchitecture Architecture { get; init; } = ImageArchitecture.Amd64;

    /// <summary>Build de l'image cible (adaptations selon la version), si connue.</summary>
    public int? Build { get; init; }

    /// <summary>Résolution des mots de passe (comptes, autologon, jonction).</summary>
    public ISecretResolver Secrets { get; init; } = SecretResolver.Basic;

    /// <summary>L'image de ce fichier contient le script qui demande le nom (<see cref="ComputerNameMode.Prompt"/>).</summary>
    public bool HasNameScript { get; init; }

    /// <summary>Contenu du blob djoin (base64) pour <c>Provisioning/AccountData</c>, déjà lu.</summary>
    public string? OfflineDomainBlob { get; init; }

    /// <summary>
    /// Édition et clé écrites sur le support (<c>ei.cfg</c>, <c>PID.txt</c>) : la règle du disque applique l'image à la place de
    /// l'installation de Windows, qui les lit.
    /// </summary>
    public MediaOptions? Media { get; init; }

    /// <summary>Paramètres WDS du scénario <see cref="UnattendScenario.WdsClient"/>.</summary>
    public WdsClientSettings? Wds { get; init; }

    /// <summary>Commandes windowsPE contribuées par d'autres modules (après celles du preset).</summary>
    public IReadOnlyList<UnattendCommand> ExtraWinPECommands { get; init; } = [];

    /// <summary>Commandes specialize contribuées par d'autres modules (après celles du preset).</summary>
    public IReadOnlyList<UnattendCommand> ExtraSpecializeCommands { get; init; } = [];

    /// <summary>Cartes réseau du preset (<c>additions.networkAdapters</c>), réglées pendant la passe specialize.</summary>
    public IReadOnlyList<NetworkAdapterAddition> NetworkAdapters { get; init; } = [];

    /// <summary>Commandes de première ouverture de session contribuées par d'autres modules (après celles du preset).</summary>
    public IReadOnlyList<UnattendCommand> ExtraFirstLogonCommands { get; init; } = [];

    /// <summary>
    /// Un script de l'image lance les commandes de première session du preset (<see cref="Planning.PlanContributions.RunsFirstLogonCommands"/>) :
    /// le fichier ne les contient pas, mais signale encore celles qui sont invalides.
    /// </summary>
    public bool FirstLogonCommandsInImage { get; init; }

    /// <summary>
    /// Édition cible, si connue (<c>dism /Get-ImageInfo</c>) : build, type d'installation (serveur), <c>EditionID</c> (clé
    /// générique, cohérence de la clé fournie) et langues installées. Sa build est prioritaire sur <see cref="Build"/>.
    /// </summary>
    public WimImageInfo? TargetImage { get; init; }

    /// <summary>
    /// Scénario <see cref="UnattendScenario.MediaInstall"/> : index de l'édition dans le fichier d'installation final
    /// (<c>/IMAGE/INDEX</c>), prioritaire sur <c>Options.EditionIndex</c> (index recalculé après suppression d'éditions).
    /// </summary>
    public int? InstallImageIndex { get; init; }

    /// <summary>
    /// Scénario <see cref="UnattendScenario.MediaInstall"/> : nom de l'édition dans le fichier d'installation final
    /// (<c>/IMAGE/NAME</c>), prioritaire sur <c>Options.EditionName</c> (nom après renommage).
    /// </summary>
    public string? InstallImageName { get; init; }

    /// <summary>
    /// Scénario <see cref="UnattendScenario.MediaInstall"/> : la sélection de l'édition a déjà été résolue (par
    /// <see cref="UnattendPlanner"/>) ; seuls <see cref="InstallImageIndex"/> et <see cref="InstallImageName"/> sont utilisés
    /// (aucune sélection s'ils sont absents) et <c>Options.EditionIndex</c> / <c>Options.EditionName</c> sont ignorés.
    /// </summary>
    public bool UseResolvedEdition { get; init; }
}

/// <summary>
/// Génère un fichier de réponses Windows pour un scénario donné. Le résultat est déterministe (ordre canonique des passes,
/// des composants et des éléments) et la génération ne lève pas d'exception pour une valeur invalide : la valeur est omise
/// ou remplacée par une valeur sûre et le problème est signalé dans <see cref="UnattendDocument.Issues"/>.
/// </summary>
public sealed partial class UnattendGenerator
{
    /// <summary>Texte du fichier de réponses (ASCII, CRLF) ; voir <see cref="GenerateDocument"/> pour les problèmes et les secrets.</summary>
    public string Generate(UnattendRequest request) => GenerateDocument(request).Text;

    /// <summary>Génère le fichier de réponses : texte, octets, présence de secrets, passes et problèmes détectés.</summary>
    /// <exception cref="ArgumentNullException">Demande ou options absentes.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Scénario inconnu.</exception>
    public UnattendDocument GenerateDocument(UnattendRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Options is null)
        {
            throw new ArgumentNullException(nameof(request), "La demande de génération ne contient pas d'options (Options).");
        }

        var state = new GenerationState(request);
        switch (request.Scenario)
        {
            case UnattendScenario.MediaInstall:
                AddWindowsPE(state);
                AddOfflineServicing(state);
                AddSpecialize(state);
                AddOobeSystem(state);
                break;

            case UnattendScenario.ImageEmbedded:
                AddSpecialize(state);
                AddOobeSystem(state);
                break;

            case UnattendScenario.Sysprep:
                AddGeneralize(state);
                AddSpecialize(state);
                AddOobeSystem(state);
                break;

            case UnattendScenario.WdsClient:
                AddWdsWindowsPE(state);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(request), request.Scenario, "Scénario de fichier de réponses inconnu.");
        }

        AddFragments(state);
        AddDiskRuleCommands(state);
        return state.Build();
    }
}
