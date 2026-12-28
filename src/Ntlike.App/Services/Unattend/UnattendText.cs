using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Unattend;

/// <summary>Libellés et messages courts des pages « Fichier de réponses » et « Domaine ».</summary>
internal static partial class UnattendText
{
    /// <summary>
    /// Messages affichés sous un champ, dont le libellé est déjà visible ; le message complet du moteur est en infobulle.
    /// </summary>
    private static readonly Dictionary<string, string> Short = new(StringComparer.Ordinal)
    {
        ["NTL-UNATT-001"] = "Fichier introuvable.",
        ["NTL-UNATT-002"] = "Ce n'est pas un fichier de réponses valide.",
        ["NTL-UNATT-003"] = "Pas vérifié ici : il sera copié tel quel.",
        ["NTL-UNATT-004"] = "Les commandes ajoutées par les autres pages n'y seront pas.",
        ["NTL-UNATT-005"] = "Sans passe windowsPE, Windows ne le garde pas après l'installation.",
        ["NTL-UNATT-010"] = "Nom refusé par Windows.",
        ["NTL-UNATT-021"] = "Compte défini plusieurs fois.",
        ["NTL-UNATT-022"] = "Aucun compte n'est administrateur.",
        ["NTL-UNATT-023"] = "Sans mot de passe.",
        ["NTL-UNATT-024"] = "Compte à indiquer.",
        ["NTL-UNATT-025"] = "Compte absent de la liste des comptes locaux.",
        ["NTL-UNATT-028"] = "Activé sans mot de passe.",
        ["NTL-UNATT-029"] = "Trop long : la fin est coupée.",
        ["NTL-UNATT-030"] = "Clé invalide : 5 groupes de 5 caractères attendus.",
        ["NTL-UNATT-031"] = "Cette clé est celle d'une autre édition.",
        ["NTL-UNATT-032"] = "Cette édition n'est pas dans l'image finale.",
        ["NTL-UNATT-033"] = "Édition absente de l'image.",
        ["NTL-UNATT-036"] = "Ignoré : l'index est utilisé.",
        ["NTL-UNATT-040"] = "L'installation échoue si le disque a déjà des partitions.",
        ["NTL-UNATT-043"] = "Taille inférieure à celle recommandée par Microsoft.",
        ["NTL-UNATT-051"] = "Langue inconnue.",
        ["NTL-UNATT-053"] = "Fuseau horaire inconnu.",
        ["NTL-UNATT-054"] = "Windows n'existe pas dans cette langue.",
        ["NTL-UNATT-055"] = "Langue absente de l'image.",
        ["NTL-UNATT-061"] = "Une seule ligne attendue.",
        ["NTL-UNATT-062"] = "259 caractères au plus.",
        ["NTL-UNATT-063"] = "Never, Always ou OnRequest attendu.",
        ["NTL-UNATT-065"] = "Dossier de pilotes invalide.",
        ["NTL-UNATT-070"] = "Installée depuis le support, l'image utilise le fichier du support.",
        ["NTL-UNATT-072"] = "Architecture de l'image inconnue : amd64 est utilisé.",
        ["NTL-UNATT-081"] = "Selon la version de Windows, sans effet : créez un compte local.",
        ["NTL-UNATT-082"] = "Tout programme s'exécute avec les droits d'administrateur.",
        ["NTL-UNATT-083"] = "À réserver aux essais : l'état d'activation n'est pas réinitialisé.",
        ["NTL-UNATT-084"] = "Valeur inconnue.",
        ["NTL-UNATT-085"] = "L'écran de connexion est accessible sans authentification.",
        ["NTL-UNATT-086"] = "L'écran reste affiché : aucun compte n'est créé.",
        ["NTL-UNATT-087"] = "Des caractères interdits en XML ont été retirés.",
        ["NTL-UNATT-088"] = "À utiliser avec « Conserver les pilotes installés ».",
        ["NTL-UNATT-101"] = "Fichier créé nulle part : cochez « Sur le support » ou « Dans l'image ».",
        ["NTL-UNATT-102"] = "Désactivé : les réglages de cette page ne s'appliquent pas.",
        ["NTL-UNATT-103"] = "Les autres réglages de cette page ne s'appliquent pas.",
        ["NTL-UNATT-104"] = "Forme attendue : fr-FR.",
        ["NTL-UNATT-105"] = "Forme attendue : 040c:0000040c.",
        ["NTL-UNATT-106"] = "Identifiant Windows attendu, comme Romance Standard Time.",
        ["NTL-UNATT-107"] = "Clé invalide : 5 groupes de 5 caractères attendus.",
        ["NTL-UNATT-108"] = "Ignoré : l'index est utilisé.",
        ["NTL-UNATT-109"] = "1 au moins.",
        ["NTL-UNATT-110"] = "L'installation échoue si le disque a déjà des partitions.",
        ["NTL-UNATT-112"] = "Valeur trop petite.",
        ["NTL-UNATT-113"] = "Nom à indiquer.",
        ["NTL-UNATT-114"] = "15 caractères au plus.",
        ["NTL-UNATT-115"] = "Lettres, chiffres et tirets seulement.",
        ["NTL-UNATT-116"] = "Pas seulement des chiffres.",
        ["NTL-UNATT-117"] = "Un nom à indiquer, ou le mode « Aléatoire ».",
        ["NTL-UNATT-118"] = "Pas de tiret au début ni à la fin.",
        ["NTL-UNATT-119"] = "Nom ignoré dans ce mode.",
        ["NTL-UNATT-121"] = "Aucun jeton dans ce modèle.",
        ["NTL-UNATT-122"] = "Nom déjà utilisé par un compte local.",
        ["NTL-UNATT-123"] = "Nom de compte invalide.",
        ["NTL-UNATT-124"] = "Nom réservé par Windows.",
        ["NTL-UNATT-125"] = "Compte défini plusieurs fois.",
        ["NTL-UNATT-126"] = "Sans mot de passe.",
        ["NTL-UNATT-127"] = "Aucun compte n'est administrateur.",
        ["NTL-UNATT-129"] = "Activé sans mot de passe.",
        ["NTL-UNATT-130"] = "Compte à indiquer.",
        ["NTL-UNATT-131"] = "Sans mot de passe, échoue si le compte en a un.",
        ["NTL-UNATT-132"] = "1 au moins.",
        ["NTL-UNATT-133"] = "Compte absent de la liste des comptes locaux.",
        ["NTL-UNATT-134"] = "Plus fiable sur cette version de Windows : créez un compte local.",
        ["NTL-UNATT-136"] = "Mots de passe lisibles dans le fichier.",
        ["NTL-UNATT-137"] = "Ils resteront sur le poste : le nettoyage de « Post-installation » est désactivé.",
        ["NTL-UNATT-138"] = "Commande vide.",
        ["NTL-UNATT-139"] = "Never, Always ou OnRequest attendu.",
        ["NTL-UNATT-140"] = "Tout programme s'exécute avec les droits d'administrateur.",
        ["NTL-UNATT-141"] = "256 caractères au plus.",
        ["NTL-UNATT-143"] = "Windows Server demandera le mot de passe d'Administrateur.",
        ["NTL-UNATT-144"] = "Sans effet : le fichier n'est pas écrit sur le support.",
        ["NTL-UNATT-145"] = "Fichier .xml attendu.",
        ["NTL-UNATT-146"] = "Langue inconnue.",
        ["NTL-UNATT-147"] = "Fuseau horaire inconnu.",
        ["NTL-UNATT-148"] = "Trop petite pour WinRE et ses mises à jour.",
        ["NTL-UNATT-149"] = "Tous les postes porteront ce nom.",
        ["NTL-UNATT-150"] = "Nom trop court.",
        ["NTL-UNATT-151"] = "Nom réservé par Windows.",
        ["NTL-UNATT-153"] = "Sans effet : cette passe n'est lue que depuis le support.",
        ["NTL-UNATT-154"] = "Adresse MAC ou préfixe attendu, comme 00:50:B6.",
        ["NTL-UNATT-155"] = "Accès SSH au serveur FOG nécessaire ; sinon, la carte filaire intégrée sert.",
        ["NTL-DOM-001"] = "Domaine à indiquer.",
        ["NTL-DOM-002"] = "Nom de domaine invalide.",
        ["NTL-DOM-003"] = "Compte à indiquer.",
        ["NTL-DOM-004"] = "Nom seul ou nom@domaine attendu.",
        ["NTL-DOM-005"] = "Mot de passe à indiquer.",
        ["NTL-DOM-006"] = "Chemin invalide : OU=Postes,DC=contoso,DC=local attendu.",
        ["NTL-DOM-007"] = "Fichier à indiquer.",
        ["NTL-DOM-008"] = "Fichier introuvable.",
        ["NTL-DOM-009"] = "Fichier illisible.",
        ["NTL-DOM-010"] = "Ce n'est pas un fichier de djoin /provision.",
        ["NTL-DOM-011"] = "Donnez au poste le nom du compte, en nom fixe.",
        ["NTL-DOM-012"] = "Un seul poste : ce fichier vaut pour un compte ordinateur.",
        ["NTL-DOM-013"] = "Le fichier de réponses est désactivé.",
        ["NTL-DOM-014"] = "En clair dans le fichier de réponses : compte limité à la jonction conseillé.",
        ["NTL-DOM-015"] = "Nom de groupe de travail invalide.",
        ["NTL-DOM-016"] = "Cette unité est dans un autre domaine.",
        ["NTL-DOM-018"] = "Valeur ramenée dans les limites acceptées.",
        ["NTL-DOM-020"] = "Le poste rejoint le domaine sous un nom aléatoire et le garde.",
        ["NTL-DOM-021"] = "Ignorée : elle se choisit à la création du fichier.",
        ["NTL-DOM-022"] = "Ignoré : FOG utilise les paramètres de l'hôte.",
        ["NTL-DOM-025"] = "Ignorés dans ce mode.",
        ["NTL-DOM-028"] = "Forme attendue : DOMAINE\\Nom, nom@domaine ou Nom.",
        ["NTL-DOM-029"] = "Le fichier de réponses existant ne contient pas cette jonction.",
        ["NTL-DOM-030"] = "Nom de domaine invalide.",
        ["NTL-DOM-031"] = "Aucun fichier de réponses : choisissez « Dans l'image montée ».",
        ["NTL-DOM-033"] = "Fichier illisible.",
        ["NTL-DOM-034"] = "Ce fichier n'est pas en UTF-16 : djoin risque de le refuser.",
        ["NTL-DOM-036"] = "Valeur inconnue : aucune jonction.",
        ["NTL-DOM-101"] = "Nom de groupe de travail invalide.",
        ["NTL-DOM-102"] = "Domaine à indiquer.",
        ["NTL-DOM-103"] = "Compte à indiquer.",
        ["NTL-DOM-104"] = "Mot de passe à indiquer.",
        ["NTL-DOM-105"] = "Nom seul ou nom@domaine attendu.",
        ["NTL-DOM-106"] = "Nom de domaine invalide.",
        ["NTL-DOM-107"] = "Nom DNS complet conseillé, comme corp.contoso.local.",
        ["NTL-DOM-108"] = "Chemin invalide : OU=Postes,DC=contoso,DC=local attendu.",
        ["NTL-DOM-109"] = "Le fichier de réponses est désactivé.",
        ["NTL-DOM-110"] = "En clair dans le fichier de réponses.",
        ["NTL-DOM-111"] = "Fichier à indiquer.",
        ["NTL-DOM-114"] = "Valeur ramenée dans les limites acceptées.",
        ["NTL-DOM-115"] = "Client FOG à installer : activez FOG ou ajoutez-le à l'image.",
        ["NTL-DOM-116"] = "Client FOG à installer, sauf s'il est déjà dans l'image.",
        ["NTL-DOM-118"] = "Cette unité est dans un autre domaine.",
        ["NTL-DOM-119"] = "Forme attendue : DOMAINE\\Nom, nom@domaine ou Nom.",
        ["NTL-DOM-120"] = "Nom vide dans la liste.",
        ["NTL-DOM-122"] = "Gardé dans l'image jusqu'à la fin de la post-installation.",
        ["NTL-DOM-123"] = "Déploiement en série : tous les postes utiliseraient le même compte.",
        ["NTL-DOM-125"] = "Nom de domaine invalide.",
        ["NTL-PRESET-024"] = "En clair dans le preset.",
        ["NTL-FOG-123"] = "Capture FOG : les postes déployés ne seront pas joints, seule la machine de référence le sera.",
        ["NTL-WDS-108"] = "WDS n'accepte pas un fichier contenant ce mot de passe : choisissez « Après l'installation ».",
    };

    /// <summary>Informations utiles à l'utilisateur ; les autres ne décrivent que le fonctionnement normal.</summary>
    private static readonly HashSet<string> UsefulInformation = new(StringComparer.Ordinal) { "NTL-UNATT-102", "NTL-UNATT-103" };

    public static IReadOnlyList<Choice<ComputerNameMode>> NameModes { get; } = Choices.ForEnum<ComputerNameMode>(m => m switch
    {
        ComputerNameMode.Fixed => "Nom fixe",
        ComputerNameMode.Pattern => "Modèle",
        ComputerNameMode.Prompt => "Demandé à l'installation",
        _ => "Aléatoire",
    });

    public static IReadOnlyList<Choice<ComputerNameAddress>> NameAddresses { get; } = Choices.ForEnum<ComputerNameAddress>(a => a switch
    {
        ComputerNameAddress.BuiltInWiredOnly => "Filaire intégrée seulement",
        ComputerNameAddress.AnyConnected => "N'importe quelle carte connectée",
        ComputerNameAddress.FogHost => "Adresse principale de l'hôte FOG",
        _ => "Filaire intégrée d'abord",
    });

    public static IReadOnlyList<Choice<ComputerNameFallback>> NameFallbacks { get; } = Choices.ForEnum<ComputerNameFallback>(f => f switch
    {
        ComputerNameFallback.None => "Aucun : ni renommé, ni joint au domaine",
        _ => "Autre identifiant, puis aléatoire",
    });

    public static IReadOnlyList<Choice<ImageArchitecture?>> Architectures { get; } =
    [
        new(null, "Celle de l'image"),
        new(ImageArchitecture.Amd64, "x64"),
        new(ImageArchitecture.Arm64, "ARM64"),
        new(ImageArchitecture.X86, "x86"),
    ];

    public static IReadOnlyList<Choice<ProtectYourPcLevel>> ProtectionLevels { get; } =
    [
        new(ProtectYourPcLevel.Off, "Tout désactivé"),
        new(ProtectYourPcLevel.UpdatesOnly, "Mises à jour seulement"),
        new(ProtectYourPcLevel.Recommended, "Paramètres recommandés"),
    ];

    /// <summary>Passes qui exécutent des commandes, dans l'ordre de l'installation.</summary>
    public static IReadOnlyList<Choice<UnattendPass>> CommandPasses { get; } =
    [
        new(UnattendPass.WindowsPE, "Windows PE, avant l'installation"),
        new(UnattendPass.Specialize, "Installation, compte SYSTEM"),
        new(UnattendPass.OobeSystem, "Première ouverture de session"),
    ];

    public static IReadOnlyList<Choice<UnattendPass>> Passes { get; } = Choices.ForEnum<UnattendPass>(FragmentXml.PassName);

    public static IReadOnlyList<Choice<string?>> Reboots { get; } =
    [
        new(null, "Non précisé"),
        new("Never", "Jamais"),
        new("Always", "Toujours"),
        new("OnRequest", "À la demande de la commande"),
    ];

    public static IReadOnlyList<Choice<PartitionKind>> PartitionKinds { get; } = Choices.ForEnum<PartitionKind>(k => k switch
    {
        PartitionKind.Efi => "EFI",
        PartitionKind.Msr => "MSR",
        PartitionKind.Recovery => "Récupération",
        PartitionKind.Extended => "Étendue",
        PartitionKind.Logical => "Logique",
        _ => "Principale",
    });

    public static IReadOnlyList<Choice<string?>> Formats { get; } = [new("NTFS", "NTFS"), new("FAT32", "FAT32"), new(null, "Aucun")];

    public static IReadOnlyList<Choice<AnswerFileKind>> FileKinds { get; } =
    [
        new(AnswerFileKind.Media, "Support (autounattend.xml)"),
        new(AnswerFileKind.Image, "Image (Windows\\Panther)"),
        new(AnswerFileKind.Sysprep, "Sysprep"),
    ];

    public static IReadOnlyList<Choice<DomainJoinMode>> JoinModes { get; } =
    [
        new(DomainJoinMode.None, "Aucune"),
        new(DomainJoinMode.Workgroup, "Groupe de travail"),
        new(DomainJoinMode.PostSetup, "Après l'installation"),
        new(DomainJoinMode.Unattend, "Pendant l'installation (fichier de réponses)"),
        new(DomainJoinMode.OfflineBlob, "Hors ligne (djoin)"),
        new(DomainJoinMode.FogClient, "Par le client FOG"),
    ];

    public static IReadOnlyList<Choice<OfflineBlobMethod>> BlobMethods { get; } =
    [
        new(OfflineBlobMethod.Unattend, "Dans le fichier de réponses"),
        new(OfflineBlobMethod.RequestOdj, "Dans l'image montée"),
    ];

    /// <summary>Clés d'installation publiées par Microsoft.</summary>
    public static IReadOnlyList<InternationalChoice> ProductKeys { get; } = [.. ProductKeyCatalog.All.Select(k => new InternationalChoice(k.Key, k.Name))];

    /// <summary>Nom de l'édition d'une clé publiée par Microsoft, ou null.</summary>
    public static string? DescribeKey(string? key) => ProductKeyCatalog.FindByKey(key?.Trim())?.Name;

    public const string XmlFilter = "Fichiers de réponses (*.xml)|*.xml|Tous les fichiers (*.*)|*.*";

    /// <summary>Remarque à afficher, ou null si elle n'apprend rien à l'utilisateur.</summary>
    public static FieldIssue? ToFieldIssue(ValidationIssue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);
        return issue.Severity == IssueSeverity.Info && !UsefulInformation.Contains(issue.Code)
            ? null
            : new FieldIssue(issue.Severity, Short.GetValueOrDefault(issue.Code, issue.Message), $"{issue.Message} ({issue.Code})");
    }

    /// <summary>
    /// Index et propriété d'un chemin d'élément de liste : <c>unattend.localAccounts[2].name</c> → <c>(2, "name")</c>. Null si le
    /// chemin ne désigne pas un élément de cette liste.
    /// </summary>
    public static (int Index, string Property)? ItemOf(string? path, string list)
    {
        var match = ItemPath().Match(path ?? string.Empty);
        return match.Success && match.Groups["list"].Value.Equals(list, StringComparison.OrdinalIgnoreCase)
            ? (int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture), match.Groups["property"].Value)
            : null;
    }

    [GeneratedRegex(@"^(?<list>[\w.]+)\[(?<index>\d{1,6})\](\.(?<property>\w+))?$")]
    private static partial Regex ItemPath();
}
