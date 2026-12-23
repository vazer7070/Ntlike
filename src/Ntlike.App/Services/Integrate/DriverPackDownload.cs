using Ntlike.App.Services.Downloads;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;

namespace Ntlike.App.Services.Integrate;

/// <summary>Télécharge et extrait des packs de pilotes par la file des téléchargements.</summary>
public sealed class DriverPackDownloader(DriverPackStore store, DownloadQueue queue)
{
    /// <summary>File commune des téléchargements.</summary>
    public DownloadQueue Queue => queue;

    /// <summary>Ajoute un pack à la file.</summary>
    /// <param name="root">Dossier des pilotes de l'espace de travail.</param>
    /// <param name="pack">Pack.</param>
    /// <param name="completed">Pilotes extraits (fil de l'interface).</param>
    public DownloadItem Add(string root, DriverPack pack, Action completed) => queue.Add(new DriverPackDownload(store, root, pack, completed));
}

/// <summary>Téléchargement d'un pack : l'archive est contrôlée, extraite, puis supprimée.</summary>
public sealed class DriverPackDownload(DriverPackStore store, string root, DriverPack pack, Action completed) : DownloadJob
{
    public DriverPack Pack { get; } = pack ?? throw new ArgumentNullException(nameof(pack));

    public override string Key => "pilotes|" + Pack.Address;

    public override string Title => Pack.FullName;

    public override Task RunAsync(IProgress<DownloadProgress> progress, CancellationToken cancellationToken) => store.GetAsync(root, Pack, progress, cancellationToken);

    public override void Discard() => DriverPackStore.Discard(root, Pack);

    public override void Complete() => completed();
}
