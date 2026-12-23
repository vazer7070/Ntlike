using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.Core.Linux.Images;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Lecture de l'image pour une page : système montré, s'il y en a plusieurs, échec, annulation. La page sert aussi sans image.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxImageReadingView</c>.</remarks>
public sealed partial class LinuxImageReadingViewModel : ObservableObject
{
    private readonly LinuxContents _contents;
    private readonly ActivityLog _log;
    private readonly Func<CancellationToken, Task> _read;
    private readonly Action _clear;
    private readonly LatestTask _loading = new();
    private bool _isActive;
    private object? _shown;

    /// <param name="read">Lit <see cref="LinuxContents.Target"/> et le montre ; sans image, montre la page sans elle.</param>
    /// <param name="clear">Montre la page sans image, après un échec.</param>
    public LinuxImageReadingViewModel(LinuxContents contents, ActivityLog log, Func<CancellationToken, Task> read, Action clear)
    {
        _contents = contents ?? throw new ArgumentNullException(nameof(contents));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _clear = clear ?? throw new ArgumentNullException(nameof(clear));
        contents.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LinuxContents.Targets))
            {
                OnPropertyChanged(nameof(Targets));
                OnPropertyChanged(nameof(HasChoice));
            }

            OnPropertyChanged(nameof(Target));
            Update();
        };
        contents.Invalidated += (_, _) =>
        {
            _shown = null;
            Update();
        };
    }

    public IReadOnlyList<LinuxTarget> Targets => _contents.Targets;

    public LinuxTarget? Target
    {
        get => _contents.Target;
        set
        {
            // La liste propose null pendant qu'elle se reconstruit.
            if (value is not null)
            {
                _contents.Target = value;
            }
        }
    }

    /// <summary>L'image contient plusieurs systèmes.</summary>
    public bool HasChoice => Targets.Count > 1;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _error;

    internal Task Completion => _loading.Completion;

    /// <summary>La page devient visible.</summary>
    public Task ActivateAsync()
    {
        _isActive = true;
        Update();
        return Completion;
    }

    public void Deactivate()
    {
        _isActive = false;
        if (IsBusy)
        {
            _loading.Cancel();
            IsBusy = false;
            _shown = null;
        }
    }

    private void Update()
    {
        // L'image et le système montrés ; « sans image » est aussi un état montré.
        object wanted = _contents.Target?.Id ?? string.Empty;
        if (_isActive && !wanted.Equals(_shown))
        {
            _shown = wanted;
            _ = _loading.Start(ReadAsync);
        }
    }

    private async Task ReadAsync(CancellationToken cancellationToken)
    {
        Error = null;
        IsBusy = _contents.Target is not null;
        try
        {
            await _read(cancellationToken);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            _clear();
            Error = $"Lecture de l'image impossible : {ex.Message}";
            _log.Warning(Error);
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    }
}
