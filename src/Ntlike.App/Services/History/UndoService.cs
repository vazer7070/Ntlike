using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.Core.Import;

namespace Ntlike.App.Services.History;

/// <summary>Modification annulée ou rétablie.</summary>
public sealed class PresetRestoredEventArgs(PresetEdit edit) : EventArgs
{
    public PresetEdit Edit { get; } = edit;
}

/// <summary>
/// Annule et rétablit les modifications du preset ouvert, sur toutes les pages : une page n'a rien à faire de plus que
/// <see cref="ProjectSession.MarkDirty()"/>. Tout ce que change une commande forme une seule modification.
/// </summary>
/// <remarks>Fil de l'interface seulement.</remarks>
public sealed partial class UndoService : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly IUiDispatcher _dispatcher;
    private readonly PresetUndo _undo;
    private object? _field;
    private string? _name;
    private bool _isPending;
    private bool _isRestoring;

    public UndoService(ProjectSession session, IUiDispatcher dispatcher)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _undo = new PresetUndo(session.Preset);
        session.PresetChanged += (_, e) => OnChanged(e.Name);
        session.PresetReplaced += (_, e) =>
        {
            if (e.IsOpened)
            {
                (_isPending, _name) = (false, null);
                _undo.Reset(_session.Preset);
                Notify();
            }
        };
        session.PropertyChanged += OnSessionPropertyChanged;
    }

    /// <summary>
    /// Champ de texte qui a le focus : sa saisie ne fait qu'une modification. L'interface le donne quand le focus change ; null
    /// ailleurs que dans un champ.
    /// </summary>
    public object? Field
    {
        get => _field;
        set
        {
            if (!ReferenceEquals(value, _field))
            {
                Commit();
                _undo.Seal();
                _field = value;
            }
        }
    }

    /// <summary>Texte du bouton, avec le nom de la modification à annuler ; null s'il n'y en a pas.</summary>
    public string? UndoText => _undo.Last is { } edit ? $"Annuler « {edit.Name} » (Ctrl+Z)" : null;

    /// <summary>Texte du bouton, avec le nom de la modification à rétablir ; null s'il n'y en a pas.</summary>
    public string? RedoText => _undo.Next is { } edit ? $"Rétablir « {edit.Name} » (Ctrl+Y)" : null;

    /// <summary>Une modification vient d'être annulée ou rétablie.</summary>
    public event EventHandler<PresetRestoredEventArgs>? Restored;

    private bool CanUndo => _undo.Last is not null || _isPending;

    private bool CanRedo => _undo.Next is not null;

    /// <summary>Annule la dernière modification, la saisie en cours comprise.</summary>
    [RelayCommand(CanExecute = nameof(CanUndo))]
    public void Undo()
    {
        Commit();
        if (_undo.Last is { } edit)
        {
            Restore(_undo.Undo()!, edit);
        }
    }

    /// <summary>Rétablit la dernière modification annulée.</summary>
    [RelayCommand(CanExecute = nameof(CanRedo))]
    public void Redo()
    {
        Commit();
        if (_undo.Next is { } edit)
        {
            Restore(_undo.Redo()!, edit);
        }
    }

    /// <summary>Note les changements faits jusqu'ici : les suivants formeront une autre modification.</summary>
    public void Seal()
    {
        Commit();
        _undo.Seal();
    }

    /// <summary>Note tout de suite ce que les pages viennent de changer.</summary>
    public void Commit()
    {
        if (!_isPending || _isRestoring)
        {
            return;
        }

        var name = _name;
        (_isPending, _name) = (false, null);
        if (!_undo.Record(_session.Preset, _field, name))
        {
            _undo.MarkUnsaved();
        }
        else if (_undo.IsSaved)
        {
            // La saisie est revenue au texte enregistré.
            SetDirty(false);
        }

        Notify();
    }

    private void OnChanged(string? name)
    {
        if (_isRestoring)
        {
            return;
        }

        _name = name ?? _name;
        if (!_isPending)
        {
            _isPending = true;
            _dispatcher.PostLater(Commit);
        }
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ProjectSession.IsDirty) && !_session.IsDirty && !_isRestoring)
        {
            // Enregistré, ou abandonné avant l'ouverture d'un autre preset.
            Commit();
            _undo.MarkSaved();
        }
    }

    private void Restore(Core.Presets.Preset preset, PresetEdit edit)
    {
        (preset.CreatedAt, preset.ModifiedAt) = (_session.Preset.CreatedAt, _session.Preset.ModifiedAt);
        _isRestoring = true;
        try
        {
            _session.ReplaceContent(preset, _dispatcher.PostLater);
        }
        finally
        {
            _isRestoring = false;
        }

        SetDirty(!_undo.IsSaved);
        Notify();
        Restored?.Invoke(this, new PresetRestoredEventArgs(edit));
    }

    private void SetDirty(bool value)
    {
        _isRestoring = true;
        _session.IsDirty = value;
        _isRestoring = false;
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(UndoText));
        OnPropertyChanged(nameof(RedoText));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }
}

