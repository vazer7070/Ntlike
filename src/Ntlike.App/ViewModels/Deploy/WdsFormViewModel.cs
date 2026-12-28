using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>
/// Partie d'une page de déploiement liée à une section du preset : chaque modification y est écrite aussitôt, et les remarques du
/// moteur vont au champ concerné ou, pour une case ou une liste, à <see cref="Issues"/>.
/// </summary>
public abstract class WdsFormViewModel : ObservableObject
{
    private readonly Dictionary<string, TextFieldViewModel> _fields = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _others = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="session">Projet ouvert.</param>
    /// <param name="others">Propriétés sans champ de texte (chemins relatifs à la section) dont les remarques vont à <see cref="Issues"/>.</param>
    protected WdsFormViewModel(ProjectSession session, params IEnumerable<string> others)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        _others.UnionWith(others);
    }

    /// <summary>Le preset a changé.</summary>
    public event EventHandler? Changed;

    /// <summary>Remarques sans champ de texte.</summary>
    public ObservableCollection<ValidationIssue> Issues { get; } = [];

    protected ProjectSession Session { get; }

    /// <summary>Relit le preset.</summary>
    public virtual void Reload()
    {
        foreach (var field in _fields.Values)
        {
            field.Reload();
        }

        OnPropertyChanged(string.Empty);
    }

    /// <summary>Affiche les remarques de cette partie.</summary>
    /// <param name="issues">Remarques de la section, par chemin relatif.</param>
    /// <param name="takeAll">Prend aussi celles qu'aucune partie ne reconnaît.</param>
    /// <returns>Remarques des autres parties.</returns>
    internal IReadOnlyList<(string Path, ValidationIssue Issue)> TakeIssues(IReadOnlyList<(string Path, ValidationIssue Issue)> issues, bool takeAll = false)
    {
        foreach (var (path, field) in _fields)
        {
            field.SetChecked(FieldIssue.Worst(issues.Where(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase)).Select(i => FieldIssue.From(i.Issue))));
        }

        Issues.Clear();
        foreach (var (_, issue) in issues.Where(i => !_fields.ContainsKey(i.Path) && (takeAll || _others.Contains(i.Path))))
        {
            Issues.Add(issue);
        }

        return takeAll ? [] : issues.Where(i => !_fields.ContainsKey(i.Path) && !_others.Contains(i.Path)).ToList();
    }

    /// <summary>Champ de texte libre ; vide, la propriété vaut null.</summary>
    /// <param name="browse">Bouton « Parcourir… », facultatif.</param>
    protected TextFieldViewModel Text(string label, string path, Func<string?> read, Action<string?> write, string? placeholder = null, IRelayCommand? browse = null) =>
        Add(path, new TextFieldViewModel(label, read, TextFieldViewModel.Free(write), OnChanged)
        {
            Placeholder = placeholder,
            ActionText = browse is null ? null : "Parcourir…",
            ActionCommand = browse,
        });

    protected TextFieldViewModel Number(string label, string path, Func<int> read, Action<int> write, int minimum = 0) =>
        Add(path, new TextFieldViewModel(label, () => read().ToString(CultureInfo.InvariantCulture), TextFieldViewModel.Number(write, minimum), OnChanged));

    /// <summary>Nombre facultatif ; vide, la propriété vaut null.</summary>
    protected TextFieldViewModel OptionalNumber(string label, string path, Func<int?> read, Action<int?> write, string placeholder) => Add(path, new TextFieldViewModel(
        label,
        () => read()?.ToString(CultureInfo.InvariantCulture),
        text =>
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                write(null);
                return null;
            }

            if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                return "Nombre entier attendu.";
            }

            write(number);
            return null;
        },
        OnChanged)
    {
        Placeholder = placeholder,
    });

    /// <summary>Écrit une case ou une liste déroulante.</summary>
    protected void Set<T>(T current, T value, Action<T> write, [CallerMemberName] string? property = null)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return;
        }

        write(value);
        OnPropertyChanged(property);
        OnChanged();
    }

    protected void OnChanged()
    {
        Session.MarkDirty();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Relie un champ à la propriété dont il reçoit les remarques.</summary>
    protected TextFieldViewModel Add(string path, TextFieldViewModel field)
    {
        _fields.Add(path, field);
        return field;
    }
}
