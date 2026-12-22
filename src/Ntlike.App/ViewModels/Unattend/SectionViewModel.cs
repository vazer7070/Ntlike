using System.Globalization;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>
/// Groupe de réglages d'une page (un onglet) : chaque propriété lit et écrit le preset actuel, sans en garder de référence.
/// </summary>
public abstract class SectionViewModel : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly Action _changed;
    private readonly SecretStore _secrets;
    private readonly IssueMap _issues = new();
    private readonly List<Action> _reload = [];
    private FieldIssue? _attention;

    /// <param name="changed">Appelé après chaque modification du preset.</param>
    protected SectionViewModel(ProjectSession session, SecretStore secrets, Action changed)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    protected ProjectSession Session => _session;

    protected UnattendOptions Options => _session.Preset.Unattend;

    protected DomainJoinOptions Domain => _session.Preset.Domain;

    /// <summary>Relit le preset.</summary>
    public virtual void Load()
    {
        _reload.ForEach(r => r());

        // Nom vide : toutes les propriétés ont pu changer.
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Affiche les remarques de la section et renvoie celles qui ne la concernent pas.</summary>
    public virtual IReadOnlyList<ValidationIssue> ShowIssues(IReadOnlyList<ValidationIssue> issues) => _issues.Show(issues);

    /// <summary>Remarque la plus grave de l'onglet, visible sans l'ouvrir.</summary>
    public FieldIssue? Attention
    {
        get => _attention;
        internal set => SetProperty(ref _attention, value);
    }

    /// <summary>À appeler après chaque modification du preset.</summary>
    protected virtual void OnEdited() => _changed();

    /// <summary>Écrit une propriété du preset si sa valeur change.</summary>
    protected bool Write<T>(T current, T value, Action<T> set, [CallerMemberName] string? property = null)
    {
        ArgumentNullException.ThrowIfNull(set);
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return false;
        }

        set(value);
        OnPropertyChanged(property);
        OnEdited();
        return true;
    }

    /// <summary>Champ relié à une propriété et à ses remarques.</summary>
    protected TextFieldViewModel Bind(string path, TextFieldViewModel field)
    {
        ArgumentNullException.ThrowIfNull(field);
        _issues.Add(path, field.SetChecked);
        _reload.Add(field.Reload);
        return field;
    }

    /// <summary>Champ de texte facultatif.</summary>
    protected TextFieldViewModel Text(string path, string label, Func<string?> read, Action<string?> write, string? toolTip = null) =>
        Bind(path, new TextFieldViewModel(label, read, TextFieldViewModel.Free(write), OnEdited) { ToolTip = toolTip });

    /// <summary>Nombre entier.</summary>
    protected TextFieldViewModel Number(string path, string label, Func<int> read, Action<int> write, int minimum = 0, string? toolTip = null) =>
        Bind(path, new TextFieldViewModel(label, () => read().ToString(CultureInfo.InvariantCulture), TextFieldViewModel.Number(write, minimum), OnEdited) { ToolTip = toolTip });

    protected SecretFieldViewModel Secret(string path, string label, Func<SecretValue?> read, Action<SecretValue?> write)
    {
        var field = new SecretFieldViewModel(label, _secrets, read, write, OnEdited);
        _issues.Add(path, issue => field.Issue = issue);
        _reload.Add(field.Reload);
        return field;
    }

    protected IssueSlot Slot(params string[] paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var slot = new IssueSlot();
        var found = new FieldIssue?[paths.Length];
        for (var i = 0; i < paths.Length; i++)
        {
            var index = i;
            _issues.Add(paths[i], issue =>
            {
                found[index] = issue;
                slot.Issue = FieldIssue.Worst(found);
            });
        }

        return slot;
    }

    protected void OnReload(Action reload) => _reload.Add(reload);
}
