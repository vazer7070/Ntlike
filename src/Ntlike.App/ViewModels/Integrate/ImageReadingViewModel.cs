using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Imaging;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>
/// Lecture du contenu de l'image montée pour une page (pilotes, fonctionnalités, capacités) : bandeau d'état, relecture,
/// annulation et explication des échecs. La page reste utilisable sans image.
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.ImageReadingView</c>.</remarks>
public sealed partial class ImageReadingViewModel : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly string _what;
    private readonly Func<DismImageRef, bool, CancellationToken, Task> _read;
    private readonly Action _clear;
    private readonly LatestTask _loading = new();

    /// <param name="what">Contenu lu, avec son article contracté (« des pilotes »).</param>
    /// <param name="notMountedText">Ce que la page permet sans image montée.</param>
    /// <param name="read">Lit le contenu par <see cref="ProjectSession.Contents"/> et l'affiche (image, relecture forcée, annulation).</param>
    /// <param name="clear">Affiche la page sans le contenu d'une image.</param>
    public ImageReadingViewModel(
        ProjectSession session,
        IMessenger messenger,
        BusyService busy,
        ActivityLog log,
        string what,
        string notMountedText,
        Func<DismImageRef, bool, CancellationToken, Task> read,
        Action clear)
    {
        _session = session;
        _busy = busy;
        _log = log;
        _what = what;
        _read = read;
        _clear = clear;
        Status = new ImageStatusViewModel(session, messenger) { NotMountedText = notMountedText };
    }

    public ImageStatusViewModel Status { get; }

    [ObservableProperty]
    private bool _isLoading;

    /// <summary>Le contenu de l'image montée est affiché.</summary>
    [ObservableProperty]
    private bool _hasImage;

    /// <summary>Lecture impossible : explication, ou null.</summary>
    [ObservableProperty]
    private string? _error;

    public string LoadingText => $"Lecture {_what} de l'image montée…";

    /// <summary>Fin de la lecture en cours.</summary>
    internal Task Completion => _loading.Completion;

    /// <summary>Lit l'image montée (résultat conservé par la session), ou efface la liste si aucune n'est montée.</summary>
    internal Task LoadAsync(bool refresh = false) => _loading.Start(async cancellationToken =>
    {
        Error = null;
        if (_session.Mounted is not { } mounted)
        {
            IsLoading = false;
            Clear();
            return;
        }

        IsLoading = true;
        using var operation = _busy.Begin(LoadingText);
        try
        {
            await _read(mounted.ImageRef, refresh, cancellationToken);
            HasImage = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            Clear();
            Error = $"Lecture {_what} de l'image impossible. {(ex is DismException { Explanation: { } explanation } ? explanation : ex.Message)}";
            _log.Warning(Error);
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    });

    internal void Cancel()
    {
        _loading.Cancel();
        IsLoading = false;
    }

    /// <summary>Relit l'image (sans utiliser le résultat conservé).</summary>
    [RelayCommand]
    private Task RefreshAsync() => LoadAsync(refresh: true);

    private void Clear()
    {
        HasImage = false;
        _clear();
    }
}
