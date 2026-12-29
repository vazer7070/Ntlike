using System.Globalization;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Source;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services.Exchange;

/// <summary>
/// Garde régulièrement une copie du preset modifié, et la propose après un arrêt brutal. Note aussi, dans l'historique du
/// preset, la version que chaque construction emploie.
/// </summary>
public sealed class AutosaveService : IDisposable
{
    /// <summary>Intervalle entre deux copies.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);

    private readonly ProjectSession _session;
    private readonly PresetAutosave _autosave;
    private readonly PresetDocumentService _presets;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private readonly ActivityLog _log;
    private readonly PresetHistory _history;
    private Timer? _timer;
    private string? _last;
    private bool _failed;

    public AutosaveService(
        ProjectSession session, PresetAutosave autosave, PresetDocumentService presets, IDialogService dialogs, IUiDispatcher dispatcher, AppLifetime lifetime, ActivityLog log,
        PlanRunService runs, PresetHistory history)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _autosave = autosave ?? throw new ArgumentNullException(nameof(autosave));
        _presets = presets ?? throw new ArgumentNullException(nameof(presets));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _log = log ?? throw new ArgumentNullException(nameof(log));

        _history = history ?? throw new ArgumentNullException(nameof(history));
        ArgumentNullException.ThrowIfNull(runs);
        runs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlanRunService.Current) && runs.Current is { Options.WhatIf: false, Plan: { Identity: { } build, PresetFile: { } file } })
            {
                Try(() => _history.Record(file, _session.Preset, build), "Version de la construction non notée");
            }
        };

        // Fermeture normale : l'utilisateur a déjà enregistré ou abandonné ses modifications.
        lifetime.AddShutdownTask("Copie de travail", _ =>
        {
            Dispose();
            Try(_autosave.Clear);
            return Task.CompletedTask;
        });
    }

    /// <summary>Propose le travail perdu, le plus récent d'abord, puis commence à garder celui-ci.</summary>
    public void Start()
    {
        Try(OfferLost);
        _timer ??= new Timer(_ => _dispatcher.Post(Tick), null, Interval, Interval);
    }

    /// <summary>Garde le preset s'il a changé depuis la dernière copie ; un preset enregistré n'en a plus besoin.</summary>
    public void Tick()
    {
        if (!_session.IsDirty)
        {
            if (_last is not null)
            {
                _last = null;
                Try(_autosave.Clear);
            }

            return;
        }

        var text = PresetSerializer.Save(_session.Preset);
        if (text != _last)
        {
            _last = text;
            Try(() => _autosave.Save(_session.Preset, _session.PresetPath));
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void OfferLost()
    {
        foreach (var lost in _autosave.FindLost())
        {
            var date = lost.Date.LocalDateTime.ToString("d MMMM 'à' HH:mm", CultureInfo.GetCultureInfo("fr-FR"));
            var accepted = _dialogs.Confirm("Travail non enregistré", $"Reprendre « {lost.Preset.Name} », modifié le {date} ?");
            if (accepted && !_presets.ConfirmDiscard())
            {
                return;
            }

            PresetAutosave.Forget(lost);
            if (accepted)
            {
                _presets.Recover(lost.Preset, lost.PresetPath);
                _log.Success($"Travail repris : {lost.Preset.Name}");
                Tick();
                return;
            }
        }
    }

    private void Try(Action action, string failure = "Copie de travail impossible")
    {
        try
        {
            action();
            _failed = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!_failed)
            {
                _log.Warning($"{failure} : {ex.Message}");
            }

            _failed = true;
        }
    }
}
