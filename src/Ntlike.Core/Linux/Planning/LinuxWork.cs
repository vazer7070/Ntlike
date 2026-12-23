using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Planning;

/// <summary>Étapes à exécuter dans la racine d'une cible, dans l'ordre.</summary>
public sealed record LinuxTargetWork(LinuxTarget Target, IReadOnlyList<LinuxStep> Steps);

/// <summary>Tout ce que les modules demandent, prêt à être disposé par le type d'image (<see cref="Media.LinuxMedia"/>).</summary>
/// <param name="Targets">Étapes par cible ; une seule pour un installeur sans système racine, exécutée à la fin de l'installation.</param>
/// <param name="Install">Étapes de la fin de l'installation.</param>
/// <param name="Content">Fichiers du support, menu de démarrage, paramètres du noyau.</param>
public sealed record LinuxWork(IReadOnlyList<LinuxTargetWork> Targets, IReadOnlyList<LinuxStep> Install, LinuxMediaContent Content);

/// <summary>Contenu que les modules demandent d'ajouter au support ou d'en retirer.</summary>
public sealed class LinuxMediaContent
{
    /// <summary>Fichiers ajoutés ou remplacés ; chemins relatifs à la racine du support.</summary>
    public List<LinuxFile> Files { get; } = [];

    /// <summary>Entrées ajoutées au menu de démarrage, avant celles de l'image.</summary>
    public List<LinuxBootEntry> Entries { get; } = [];

    /// <summary>Paramètres du noyau pour le support seulement, ajoutés à toutes les entrées qui démarrent l'image.</summary>
    public List<string> KernelParameters { get; } = [];

    /// <summary>Paramètres des seules entrées qui démarrent le noyau principal de l'image (<c>layerfs-path=</c>).</summary>
    public List<string> MainKernelParameters { get; } = [];

    /// <summary>initrd ajoutés à toutes les entrées qui démarrent l'image, par chemin sur le support, chargés après le premier.</summary>
    public List<string> Initrds { get; } = [];

    /// <summary>Paramètres du noyau du système installé.</summary>
    public List<string> InstalledKernelParameters { get; } = [];

    /// <summary>Paramètres que le système installé ne reprend pas de l'image (<c>splash</c>) ; <c>*</c> accepté.</summary>
    public List<string> RemovedInstalledKernelParameters { get; } = [];

    /// <summary>
    /// Paquet du noyau que les modifications posent dans chaque système (<c>linux-virtual</c>), ou null : celui que le catalogue des
    /// variantes (<c>kernel: default:</c>) et les réponses doivent nommer, sinon l'installeur d'Ubuntu le remplace par le sien.
    /// </summary>
    public string? InstalledKernel { get; set; }

    /// <summary>Chemins et motifs retirés du support.</summary>
    public List<string> Remove { get; } = [];

    /// <summary>Entrées de l'image retirées du menu de démarrage, comme <c>linux.media.removeEntries</c>.</summary>
    public List<string> RemovedEntries { get; } = [];

    /// <summary>
    /// Paquets des dépôts qu'ajoutent les étapes faites sur le poste : joints au support avec leurs dépendances si
    /// <c>linux.media.embedPackages</c> le demande. Un nom inconnu des dépôts est ignoré.
    /// </summary>
    public List<string> Packages { get; } = [];
}

/// <summary>Entrée ajoutée au menu de démarrage du support : une copie de l'entrée principale de l'image, avec ces différences.</summary>
/// <param name="Id">Identifiant stable, en minuscules, sans espace.</param>
/// <param name="Title">Texte du menu.</param>
public sealed record LinuxBootEntry(string Id, string Title)
{
    /// <summary>Paramètres ajoutés, pour le support seulement ; « clé=valeur » remplace la même clé.</summary>
    public IReadOnlyList<string> Parameters { get; init; } = [];

    /// <summary>Paramètres de l'entrée principale qui ne sont pas repris (<c>file=*</c>).</summary>
    public IReadOnlyList<string> Without { get; init; } = [];

    /// <summary>Noyau, par chemin sur le support (<c>/casper/ntlike-vmlinuz</c>) ; null = celui de l'image.</summary>
    public string? Kernel { get; init; }

    /// <summary>initrd, par chemin sur le support ; null = celui de l'image.</summary>
    public string? Initrd { get; init; }

    /// <summary>initrd supplémentaires, par chemin sur le support, chargés après le premier.</summary>
    public IReadOnlyList<string> Initrds { get; init; } = [];

    /// <summary>Entrée choisie sans intervention.</summary>
    public bool IsDefault { get; init; }
}
