using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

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

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _message;

    /// <summary>Progression 0–100, ou null si indéterminée.</summary>
    [ObservableProperty]
    private double? _progress;

    public BusyService(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    /// <summary>Démarre une opération ; disposer le résultat la termine.</summary>
    public IDisposable Begin(string message)
    {
        _dispatcher.Post(() =>
        {
            _depth++;
            IsBusy = true;
            Message = message;
            Progress = null;
        });
        return new Scope(this);
    }

    public void Report(double? percent, string? message = null) => _dispatcher.Post(() =>
    {
        Progress = percent;
        if (message is not null)
        {
            Message = message;
        }
    });

    private void End() => _dispatcher.Post(() =>
    {
        _depth = Math.Max(0, _depth - 1);
        if (_depth == 0)
        {
            IsBusy = false;
            Message = null;
            Progress = null;
        }
    });

    private sealed class Scope(BusyService owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.End();
            }
        }
    }
}
