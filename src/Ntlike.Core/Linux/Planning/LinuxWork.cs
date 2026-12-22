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

    /// <summary>Paramètres du noyau du système installé.</summary>
    public List<string> InstalledKernelParameters { get; } = [];

    /// <summary>Chemins et motifs retirés du support.</summary>
    public List<string> Remove { get; } = [];
}

/// <summary>Entrée du menu de démarrage du support.</summary>
/// <param name="Id">Identifiant stable, en minuscules.</param>
/// <param name="Title">Texte du menu.</param>
public sealed record LinuxBootEntry(string Id, string Title)
{
    /// <summary>Paramètres ajoutés à ceux de l'entrée principale de l'image.</summary>
    public IReadOnlyList<string> Parameters { get; init; } = [];

    /// <summary>initrd supplémentaires, par chemin sur le support, chargés après celui de l'image.</summary>
    public IReadOnlyList<string> Initrds { get; init; } = [];

    /// <summary>Entrée choisie sans intervention.</summary>
    public bool IsDefault { get; init; }
}
