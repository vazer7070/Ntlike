using Ntlike.Core.Downloads;

namespace Ntlike.App.Services.Downloads;

/// <summary>Téléchargement de la file qui n'est pas une image de la bibliothèque (mise à jour, pilote…).</summary>
/// <remarks>Il n'est pas retrouvé au démarrage suivant ; ce qui est reçu est repris si le même est redemandé.</remarks>
public abstract class DownloadJob
{
    /// <summary>Identifiant : un même téléchargement n'est présent qu'une fois dans la file.</summary>
    public abstract string Key { get; }

    /// <summary>Nom affiché.</summary>
    public abstract string Title { get; }

    /// <summary>Précisions affichées sous le nom.</summary>
    public virtual string? Details => null;

    /// <summary>Télécharge, sur un fil d'arrière-plan.</summary>
    /// <exception cref="DownloadException">Échec, en une phrase.</exception>
    public abstract Task RunAsync(IProgress<DownloadProgress> progress, CancellationToken cancellationToken);

    /// <summary>Le téléchargement est abandonné : supprime ce qui a été reçu.</summary>
    public virtual void Discard()
    {
    }

    /// <summary>Le téléchargement a réussi (fil de l'interface).</summary>
    public virtual void Complete()
    {
    }
}
