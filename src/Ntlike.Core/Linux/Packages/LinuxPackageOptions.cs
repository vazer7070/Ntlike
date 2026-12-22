namespace Ntlike.Core.Linux.Packages;

/// <summary>Paquets mis à jour pendant la construction.</summary>
public enum LinuxUpgrade
{
    None,

    /// <summary>Correctifs de sécurité seulement.</summary>
    Security,

    All,
}

/// <summary>Mises à jour faites seules par le poste.</summary>
public enum LinuxAutomaticUpdates
{
    /// <summary>Choix de la distribution.</summary>
    Unchanged,

    /// <summary>Aucune.</summary>
    None,

    /// <summary>Correctifs de sécurité seulement.</summary>
    Security,

    All,
}

/// <summary>Paquets d'une image Linux (<c>linux.packages</c>).</summary>
public sealed class LinuxPackageOptions
{
    /// <summary>Groupes du catalogue à retirer, par identifiant.</summary>
    public List<string> RemoveGroups { get; set; } = new();

    /// <summary>
    /// Paquets à retirer avec leurs réglages ; ce qui dépend d'eux part aussi. <c>*</c>, <c>section:games</c> et <c>hunspell-{l}</c> (toute
    /// langue non gardée) sont acceptés ; <c>!nom</c> sort un paquet du choix.
    /// </summary>
    public List<string> Remove { get; set; } = new();

    /// <summary>Paquets à retirer seuls : ce qui dépend d'eux reste.</summary>
    public List<string> RemoveOnly { get; set; } = new();

    /// <summary>Paquets jamais retirés par conséquence.</summary>
    public List<string> Keep { get; set; } = new();

    /// <summary>Retire aussi les paquets devenus inutiles.</summary>
    public bool RemoveUnused { get; set; } = true;

    /// <summary>Garde les réglages des paquets retirés (<c>/etc</c>) ; sans effet pour rpm, qui garde ceux qui ont été modifiés.</summary>
    public bool KeepConfiguration { get; set; }

    /// <summary>Paquets qui ne reviendront pas, même comme dépendance d'un autre ; <c>*</c> accepté.</summary>
    public List<string> Block { get; set; } = new();

    /// <summary>Fichiers effacés et refusés aux mises à jour (<c>/usr/share/man</c>), <c>*</c> accepté ; <c>!</c> devant une exception.</summary>
    public List<string> ExcludeFiles { get; set; } = new();

    /// <summary>Groupes du catalogue à ajouter, par identifiant ; <c>gnome:full</c> pour la version complète.</summary>
    public List<string> InstallGroups { get; set; } = new();

    /// <summary>
    /// Paquets à ajouter depuis les dépôts, avec une version (<c>nom=version</c>) ou une suite (<c>nom/noble-backports</c>) facultative ;
    /// <c>@groupe</c> pour dnf et pacman, <c>tache^</c> pour apt, <c>pattern:nom</c> pour zypper.
    /// </summary>
    public List<string> Install { get; set; } = new();

    /// <summary>Fichiers <c>.deb</c>, <c>.rpm</c>… de l'ordinateur, ou dossiers qui en contiennent.</summary>
    public List<string> Files { get; set; } = new();

    /// <summary>Ajoute aussi les paquets recommandés ; null = choix de la distribution.</summary>
    public bool? Recommended { get; set; }

    public LinuxUpgrade Upgrade { get; set; } = LinuxUpgrade.None;

    /// <summary>Mises à jour faites seules par le poste.</summary>
    public LinuxAutomaticUpdates AutomaticUpdates { get; set; }

    /// <summary>Langues dont les traductions sont ajoutées et gardées (<c>fr</c>, <c>pt_BR</c>), en plus de celle du système.</summary>
    public List<string> Languages { get; set; } = new();

    /// <summary>Paquets gardés à leur version par les mises à jour du poste ; <c>nom=1.2*</c> pour une version précise.</summary>
    public List<string> Hold { get; set; } = new();
}
