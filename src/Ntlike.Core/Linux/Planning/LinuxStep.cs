using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Linux.Planning;

/// <summary>Quand une étape s'applique au système.</summary>
public enum LinuxMoment
{
    /// <summary>À la construction de l'image ; à la fin de l'installation pour un installeur sans système racine.</summary>
    Image,

    /// <summary>Au premier démarrage de chaque poste : jonction au domaine, matériel, réseau.</summary>
    FirstBoot,
}

/// <summary>Modification du système installé, décrite par un module sans savoir où elle s'exécutera.</summary>
public sealed class LinuxStep
{
    /// <summary>Nom stable, en minuscules (<c>packages-remove</c>) : identifiant d'étape et nom de fichier.</summary>
    public required string Name { get; init; }

    /// <summary>Titre montré à l'utilisateur.</summary>
    public required string Title { get; init; }

    public PlanPhase Phase { get; init; } = PlanPhase.Settings;

    public LinuxMoment Moment { get; init; }

    /// <summary>Instructions bash : appels des fonctions de <c>common.sh</c>.</summary>
    public required string Body { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>Détails de l'aperçu, sans secret.</summary>
    public IReadOnlyList<string> Lines { get; init; } = [];

    public IReadOnlyList<LinuxInput> Inputs { get; init; } = [];

    public IReadOnlyDictionary<string, string> Secrets { get; init; } = new Dictionary<string, string>();

    public bool NeedsNetwork { get; init; }

    public bool ContinueOnError { get; init; }
}
