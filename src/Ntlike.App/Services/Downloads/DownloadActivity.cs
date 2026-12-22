using System.ComponentModel;
using Ntlike.App.Services.Source;

namespace Ntlike.App.Services.Downloads;

/// <summary>Téléchargement en cours dans la barre d'état ; un clic ouvre la page « Télécharger ».</summary>
public sealed class DownloadActivity : IBackgroundActivity
{
    private readonly DownloadQueue _queue;
    private readonly IDownloadStatus _status;

    public DownloadActivity(DownloadQueue queue, IDownloadStatus status)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _status = status ?? throw new ArgumentNullException(nameof(status));
        status.PropertyChanged += (_, e) =>
        {
            // La barre d'état affiche déjà le pourcentage : le texte est le nom de l'image.
            var name = e.PropertyName == nameof(IDownloadStatus.Name) ? nameof(Text) : e.PropertyName;
            if (name is nameof(IsActive) or nameof(Percent) || e.PropertyName == nameof(IDownloadStatus.Name))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            }
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsActive => _status.IsActive;

    public string? Text => _status.Name;

    /// <summary>Arrondi vers le bas, comme sur la page.</summary>
    public double? Percent => _status.Percent is { } percent ? Math.Floor(percent) : null;

    public string PageTypeName => "DownloadViewModel";

    /// <summary>Retrouve, en pause, les téléchargements de la session précédente.</summary>
    public Task RestoreAsync() => _queue.RestoreAsync();
}
