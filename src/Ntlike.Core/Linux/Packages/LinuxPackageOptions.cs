namespace Ntlike.Core.Linux.Packages;

/// <summary>Paquets mis à jour pendant la construction.</summary>
public enum LinuxUpgrade
{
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

    /// <summary>Paquets à retirer avec leurs réglages, <c>*</c> accepté ; ce qui dépend d'eux part aussi.</summary>
    public List<string> Remove { get; set; } = new();

    /// <summary>Paquets à retirer seuls : ce qui dépend d'eux reste.</summary>
    public List<string> RemoveOnly { get; set; } = new();

    /// <summary>Paquets jamais retirés par conséquence.</summary>
    public List<string> Keep { get; set; } = new();

    /// <summary>Retire aussi les paquets devenus inutiles.</summary>
    public bool RemoveUnused { get; set; } = true;

    /// <summary>Paquets à ajouter depuis les dépôts, avec une version facultative (<c>nom=version</c>).</summary>
    public List<string> Install { get; set; } = new();

    /// <summary>Fichiers <c>.deb</c>, <c>.rpm</c>… de l'ordinateur, ou dossiers qui en contiennent.</summary>
    public List<string> Files { get; set; } = new();

    /// <summary>Ajoute aussi les paquets recommandés ; null = choix de la distribution.</summary>
    public bool? Recommended { get; set; }

    public LinuxUpgrade Upgrade { get; set; } = LinuxUpgrade.None;

    /// <summary>Paquets gardés à leur version par les mises à jour du poste.</summary>
    public List<string> Hold { get; set; } = new();
}
