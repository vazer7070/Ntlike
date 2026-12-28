using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Source;
using Ntlike.Core.Downloads;
using Ntlike.Core.Unattend;

namespace Ntlike.App.Services.Downloads;

/// <summary>État d'un téléchargement de la file.</summary>
public enum DownloadItemState
{
    Waiting,
    Downloading,
    Verifying,
    Preparing,
    Paused,
    Failed,
    Done,
}

/// <summary>Téléchargement affiché dans la file.</summary>
public sealed partial class DownloadItem : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(CanPause))]
    [NotifyPropertyChangedFor(nameof(CanResume))]
    [NotifyPropertyChangedFor(nameof(HasFailed))]
    [NotifyPropertyChangedFor(nameof(ResumeText))]
    private DownloadItemState _state;

    /// <summary>Pourcentage de l'étape (0 à 100) ; null s'il est inconnu.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText))]
    [NotifyPropertyChangedFor(nameof(IsPercentUnknown))]
    private double? _percent;

    /// <summary>Quantité, débit et temps restant (ex. « 2,9 Go sur 6,6 Go · 52 Mo/s · reste 1 min »).</summary>
    [ObservableProperty]
    private string? _progressText;

    /// <summary>Erreur ou événement, en une phrase.</summary>
    [ObservableProperty]
    private string? _message;

    public DownloadItem(ImageLibrary library, LibraryItem item, DownloadItemState state)
    {
        ArgumentNullException.ThrowIfNull(item);
        Library = library ?? throw new ArgumentNullException(nameof(library));
        Entry = item.Entry ?? throw new ArgumentException("Image sans description.", nameof(item));
        Title = item.Entry is { Image: null, Linux: null } ? item.Entry.Name + item.Entry.Extension : item.Title;
        Details = DownloadLabels.Details(item.Entry);
        _state = state;
        if (item is { State: LibraryState.Incomplete, Size: > 0 })
        {
            _percent = Entry.Size is > 0 ? 100d * item.Size / Entry.Size : null;
            _progressText = DownloadText.Amount(item.Size, Entry.Size);
        }
        else
        {
            _percent = 0;
        }
    }

    /// <summary>Téléchargement qui n'est pas une image de la bibliothèque.</summary>
    public DownloadItem(DownloadJob job, DownloadItemState state = DownloadItemState.Waiting)
    {
        Job = job ?? throw new ArgumentNullException(nameof(job));
        Entry = new LibraryEntry { Name = job.Key };
        Title = job.Title;
        Details = job.Details;
        _state = state;
        _percent = 0;
    }

    /// <summary>Téléchargement qui n'est pas une image de la bibliothèque ; null pour une image.</summary>
    public DownloadJob? Job { get; }

    /// <summary>Bibliothèque du téléchargement : le dossier des images peut changer entre-temps. Null pour un <see cref="Job"/>.</summary>
    internal ImageLibrary? Library { get; }

    /// <summary>Le serveur n'identifie pas la version du fichier : seule une empreinte permettrait la reprise.</summary>
    internal bool NeedsChecksum { get; set; }

    /// <summary>Description enregistrée dans la bibliothèque.</summary>
    public LibraryEntry Entry { get; }

    /// <summary>Nom (ex. « Windows 11 25H2 »).</summary>
    public string Title { get; }

    /// <summary>Éditions, langue, architecture et build.</summary>
    public string? Details { get; }

    /// <summary>État en un mot ou deux.</summary>
    public string StateText => State switch
    {
        DownloadItemState.Waiting => "En attente",
        DownloadItemState.Downloading => "Téléchargement",
        DownloadItemState.Verifying => "Vérification",
        DownloadItemState.Preparing => "Préparation",
        DownloadItemState.Paused => "En pause",
        DownloadItemState.Failed => "Échec",
        _ => "Terminé",
    };

    public string PercentText => Percent is { } percent ? $"{Math.Floor(percent):0} %" : string.Empty;

    public bool IsPercentUnknown => IsRunning && Percent is null;

    public bool IsRunning => State is DownloadItemState.Downloading or DownloadItemState.Verifying or DownloadItemState.Preparing;

    /// <summary>Une préparation ne se met pas en pause : DISM recommence du début.</summary>
    public bool CanPause => State is DownloadItemState.Waiting or DownloadItemState.Downloading or DownloadItemState.Verifying;

    public bool CanResume => State is DownloadItemState.Paused or DownloadItemState.Failed;

    public bool HasFailed => State == DownloadItemState.Failed;

    public string ResumeText => HasFailed ? "Réessayer" : "Reprendre";

    /// <summary>Reporte l'avancement d'une étape.</summary>
    public void Report(DownloadProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        State = progress.Stage switch
        {
            DownloadStage.Verify => DownloadItemState.Verifying,
            DownloadStage.Prepare => DownloadItemState.Preparing,
            _ => DownloadItemState.Downloading,
        };
        Percent = progress.Percent;
        ProgressText = progress.Stage == DownloadStage.Prepare
            ? null
            : string.Join(" · ", new[]
            {
                DownloadText.Amount(progress.Bytes, progress.Total),
                progress.BytesPerSecond is { } rate ? DownloadText.Rate(rate) : null,
                progress.Remaining is { } remaining ? "reste " + DownloadText.Duration(remaining) : null,
            }.Where(t => t is not null));
        if (progress.Notice is not null || progress.BytesPerSecond is not null || progress.Stage == DownloadStage.Prepare)
        {
            Message = progress.Notice;
        }
    }
}

/// <summary>Textes communs aux téléchargements et à la bibliothèque.</summary>
internal static class DownloadLabels
{
    /// <summary>Ce qui distingue une image, sur une ligne ; null pour une adresse personnelle ou un fichier copié à la main.</summary>
    public static string? Details(LibraryEntry? entry) => entry?.Linux is { } file
        ? string.Join(" · ", new[] { file.Edition, file.Architecture, file.FileName }.Where(t => !string.IsNullOrEmpty(t)))
        : Details(entry?.Image);

    /// <summary>Éditions, langue, architecture et build sur une ligne ; null pour une adresse personnelle.</summary>
    private static string? Details(DownloadableImage? image) => image is null
        ? null
        : string.Join(" · ", new[] { image.EditionText, Language(image.Language), SourceDiagnostics.ArchitectureText(image.Architecture), image.Build }.Where(t => !string.IsNullOrEmpty(t)));

    public static string Language(string tag) => LocaleCatalog.Find(tag)?.Name ?? tag;
}
