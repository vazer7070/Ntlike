using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Planning;

/// <summary>Quand une étape s'applique au système.</summary>
public enum LinuxMoment
{
    /// <summary>À la construction de l'image ; à la fin de l'installation pour un installeur sans système racine.</summary>
    Image,

    /// <summary>À la fin de l'installation, dans le système installé, disques en place.</summary>
    Install,

    /// <summary>Au premier démarrage de chaque poste : jonction au domaine, matériel, réseau.</summary>
    FirstBoot,
}

/// <summary>Place d'une étape parmi celles du même moment. À égalité, l'ordre des modules, puis celui du module.</summary>
public enum LinuxStage
{
    /// <summary>Avant tout le reste : scripts de l'utilisateur « au début », nom de l'ordinateur au premier démarrage.</summary>
    Start,

    /// <summary>Dépôts, clés, retenues.</summary>
    Repositories,

    /// <summary>Paquets, snaps et flatpaks retirés.</summary>
    Remove,

    /// <summary>Mise à jour des paquets.</summary>
    Upgrade,

    /// <summary>Paquets, snaps et flatpaks ajoutés.</summary>
    Install,

    /// <summary>Noyau, modules, pilotes, microprogrammes.</summary>
    Kernel,

    /// <summary>Langue, comptes, nom, heure.</summary>
    Identity,

    /// <summary>Réglages.</summary>
    Settings,

    /// <summary>Services.</summary>
    Services,

    /// <summary>Réseau, pare-feu, certificats.</summary>
    Network,

    /// <summary>Bureau.</summary>
    Desktop,

    /// <summary>Fichiers ajoutés ou modifiés.</summary>
    Files,

    /// <summary>Domaine.</summary>
    Domain,

    /// <summary>Logiciels hors dépôts.</summary>
    Software,

    /// <summary>Scripts de l'utilisateur.</summary>
    Scripts,

    /// <summary>Client FOG et autres besoins du déploiement.</summary>
    Deployment,

    /// <summary>Retraits qui empêcheraient les étapes précédentes : fichiers, dépôts de construction.</summary>
    LastRemovals,

    /// <summary>Remise en ordre : initramfs, chargeur de démarrage, identité de la machine, caches, journaux.</summary>
    Finish,

    /// <summary>Paquets de base : plus rien n'est sûr de fonctionner après leur retrait, pas même la remise en ordre.</summary>
    BasePackages,
}

/// <summary>Modification du système installé, décrite par un module sans savoir où elle s'exécutera.</summary>
public sealed record LinuxStep
{
    /// <summary>Nom stable, en minuscules (<c>packages-remove</c>) : identifiant d'étape et nom de fichier.</summary>
    public required string Name { get; init; }

    /// <summary>Titre montré à l'utilisateur.</summary>
    public required string Title { get; init; }

    public PlanPhase Phase { get; init; } = PlanPhase.Settings;

    public LinuxMoment Moment { get; init; }

    public LinuxStage Stage { get; init; } = LinuxStage.Settings;

    /// <summary>
    /// Où l'étape s'exécute pendant la construction ; sur le système qui construit, <c>$NTL_TARGET</c> est la racine de l'image. Une étape
    /// jointe à un support s'exécute toujours dans le système installé.
    /// </summary>
    public LinuxPlace Place { get; init; } = LinuxPlace.Root;

    /// <summary>Instructions bash : appels des fonctions de <c>Templates/Linux/common</c>. Jamais de secret.</summary>
    public required string Body { get; init; }

    /// <summary>Arguments de position (<c>"$@"</c>).</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>Détails de l'aperçu, sans secret.</summary>
    public IReadOnlyList<string> Lines { get; init; } = [];

    /// <summary>Fichiers et dossiers de l'ordinateur, montrés sous <c>$NTL_DIR/inputs/NOM</c>.</summary>
    public IReadOnlyList<LinuxInput> Inputs { get; init; } = [];

    /// <summary>Secrets (variable en majuscules, valeur), reçus par l'entrée standard.</summary>
    public IReadOnlyDictionary<string, string> Secrets { get; init; } = new Dictionary<string, string>();

    /// <summary>Secrets que l'étape laisse dans le système, tels que les avertissements les nomment ; vide = aucun n'y reste.</summary>
    public IReadOnlyList<string> SecretNames { get; init; } = [];

    /// <summary>Script de l'utilisateur que lance l'étape ; null pour les autres.</summary>
    public OutsideEffect? Effect { get; init; }

    /// <summary>L'étape a besoin d'Internet.</summary>
    public bool NeedsNetwork { get; init; }

    /// <summary>Ne sert qu'à un poste rempli par son installeur : un disque ou une image FOG faits par la construction s'en passent.</summary>
    public bool NeedsInstaller { get; init; }

    /// <summary>
    /// Un échec est signalé et la suite continue. Sur le poste, seul l'échec d'un logiciel ou d'un script de l'utilisateur
    /// (<see cref="LinuxStage.Software"/>, <see cref="LinuxStage.Scripts"/>) arrête ceux qui le suivent ; les autres étapes s'exécutent toujours.
    /// </summary>
    public bool ContinueOnError { get; init; }

    public bool IsLongRunning { get; init; }

    /// <summary>Conditions évaluées sur le poste, à la fin de l'installation ou au premier démarrage ; null = toujours.</summary>
    public DeploymentConditions? Conditions { get; init; }

    /// <summary>Redémarrage du poste après une étape du premier démarrage ; la suite reprend ensuite.</summary>
    public RestartBehavior Restart { get; init; }

    /// <summary>Délai maximal en minutes, sur le poste ; 0 = illimité.</summary>
    public int TimeoutMinutes { get; init; }

    /// <summary>Nombre d'essais sur le poste, quand l'étape échoue.</summary>
    public int Attempts { get; init; } = 1;

    /// <summary>Au premier démarrage, ne fait rien si la fin de l'installation l'a déjà faite.</summary>
    internal bool SkipWhenInstalled { get; init; }
}
