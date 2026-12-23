using System.ComponentModel;
using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>
/// Base des pages « Bureau », « Réseau et sécurité » et « Support » : listes d'ajouts relues avec le preset et examinées tant que la
/// page est visible.
/// </summary>
public abstract class AdditionPageViewModel : PageViewModel
{
    protected AdditionPageViewModel(ProjectSession session)
        : base(session)
    {
        session.PresetReplaced += (_, _) => Reload();
        session.PropertyChanged += OnSessionPropertyChanged;
    }

    protected bool IsActive { get; private set; }

    protected abstract IReadOnlyList<AdditionListViewModel> Lists { get; }

    /// <summary>Éléments seuls de la page, hors des listes.</summary>
    protected virtual IReadOnlyList<InspectedViewModel> Singles => [];

    /// <summary>Délai avant l'examen pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan EditDelay
    {
        get => _editDelay;
        set
        {
            _editDelay = value;
            foreach (var list in Lists)
            {
                list.EditDelay = value;
            }
        }
    }

    private TimeSpan _editDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin des examens en cours.</summary>
    internal virtual Task Inspection => Task.WhenAll(Lists.Select(l => l.Inspection).Concat(Singles.Select(s => s.Inspection)));

    public override Task OnActivatedAsync()
    {
        IsActive = true;
        Reload();
        return Inspection;
    }

    public override void OnDeactivated()
    {
        IsActive = false;
        foreach (var list in Lists)
        {
            list.CancelInspection();
        }

        foreach (var single in Singles)
        {
            single.CancelInspection();
        }
    }

    /// <summary>À relier aux éléments de <see cref="Singles"/>.</summary>
    protected void Attach(InspectedViewModel single)
    {
        ArgumentNullException.ThrowIfNull(single);
        single.Edited = () =>
        {
            OnChanged();
            _ = single.InspectAsync(EditDelay);
        };
    }

    /// <summary>Relit le preset.</summary>
    protected virtual void Load()
    {
        foreach (var list in Lists)
        {
            list.Load();
        }
    }

    /// <summary>Le preset a été modifié par cette page.</summary>
    protected virtual void OnChanged() => Session.MarkDirty();

    /// <summary>Un élément de cette liste a changé : les autres sont examinés aussi, leurs remarques peuvent en dépendre (noms en double).</summary>
    protected void OnChanged(AdditionListViewModel list)
    {
        ArgumentNullException.ThrowIfNull(list);
        OnChanged();
        if (IsActive)
        {
            list.InspectAll(EditDelay);
        }
    }

    /// <summary>Le support, l'édition ou l'image montée a changé.</summary>
    protected virtual void OnSessionChanged()
    {
        foreach (var list in Lists)
        {
            list.OnSessionChanged();
        }

        foreach (var single in Singles)
        {
            single.OnSessionChanged();
        }
    }

    private void Reload()
    {
        Load();
        InspectAll();
    }

    private void InspectAll()
    {
        if (!IsActive)
        {
            return;
        }

        foreach (var list in Lists)
        {
            list.InspectAll();
        }

        foreach (var single in Singles)
        {
            _ = single.InspectAsync(TimeSpan.Zero);
        }
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProjectSession.PresetPath) or nameof(ProjectSession.SourcePath) or nameof(ProjectSession.MediaRoot) or nameof(ProjectSession.SelectedEdition) or nameof(ProjectSession.Mounted))
        {
            OnSessionChanged();
            InspectAll();
        }
    }
}
