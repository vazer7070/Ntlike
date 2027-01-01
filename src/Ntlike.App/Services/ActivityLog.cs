using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ntlike.App.Services;

public enum LogLevel
{
    Debug,
    Info,
    Success,
    Warning,
    Error,
}

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message)
{
    public string TimeText => Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
}

/// <summary>Journal d'activité affiché dans la console de l'interface (thread-safe via le répartiteur).</summary>
public sealed class ActivityLog
{
    private const int MaxEntries = 5000;
    private readonly IUiDispatcher _dispatcher;

    public ActivityLog(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public ObservableCollection<LogEntry> Entries { get; } = new();

    public event EventHandler<LogEntry>? EntryAdded;

    public void Add(LogLevel level, string message)
    {
        var entry = new LogEntry(DateTime.Now, level, message);
        _dispatcher.Post(() =>
        {
            Entries.Add(entry);
            while (Entries.Count > MaxEntries)
            {
                Entries.RemoveAt(0);
            }

            EntryAdded?.Invoke(this, entry);
        });
    }

    public void Info(string message) => Add(LogLevel.Info, message);

    public void Success(string message) => Add(LogLevel.Success, message);

    public void Warning(string message) => Add(LogLevel.Warning, message);

    public void Error(string message) => Add(LogLevel.Error, message);

    public void Clear() => _dispatcher.Post(Entries.Clear);

    public string ToText() => string.Join(Environment.NewLine, Entries.Select(e => $"{e.TimeText} [{e.Level}] {e.Message}"));
}

/// <summary>État d'occupation global (barre d'état, désactivation des commandes).</summary>
public sealed partial class BusyService : ObservableObject
{
    private readonly IUiDispatcher _dispatcher;
    private int _depth;
    private int _readings;
    private CancellationTokenSource? _cancellation;

    [ObservableProperty]
    private bool _isBusy;

    /// <summary>L'opération en cours peut être annulée.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _canCancel;

    [ObservableProperty]
    private string? _message;

    /// <summary>Progression 0–100, ou null si indéterminée.</summary>
    [ObservableProperty]
    private double? _progress;

    public BusyService(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    /// <summary>Une opération serait interrompue par la fermeture de la fenêtre ; la lecture d'une page, elle, s'abandonne.</summary>
    public bool IsWorking => _depth > _readings;

    /// <summary>Démarre une opération ; disposer le résultat la termine.</summary>
    /// <param name="isReading">Lecture de l'image par une page.</param>
    public IDisposable Begin(string message, bool isReading = false)
    {
        _dispatcher.Post(() =>
        {
            _depth++;
            _readings += isReading ? 1 : 0;
            IsBusy = true;
            Message = message;
            Progress = null;
        });
        return new Scope(this, isReading);
    }

    /// <summary>Démarre une opération que l'utilisateur peut annuler depuis la barre d'état.</summary>
    public IDisposable Begin(string message, CancellationTokenSource cancellation)
    {
        ArgumentNullException.ThrowIfNull(cancellation);
        var scope = Begin(message);
        _dispatcher.Post(() =>
        {
            _cancellation = cancellation;
            CanCancel = true;
        });
        return scope;
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        CanCancel = false;
        _cancellation?.Cancel();
    }

    public void Report(double? percent, string? message = null) => _dispatcher.Post(() =>
    {
        Progress = percent;
        if (message is not null)
        {
            Message = message;
        }
    });

    private void End(bool isReading) => _dispatcher.Post(() =>
    {
        _depth = Math.Max(0, _depth - 1);
        _readings -= isReading ? 1 : 0;
        if (_depth == 0)
        {
            IsBusy = false;
            Message = null;
            Progress = null;
            CanCancel = false;
            _cancellation = null;
        }
    });

    private sealed class Scope(BusyService owner, bool isReading) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.End(isReading);
            }
        }
    }
}
