using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Remarque sous une case ou une liste, qui n'ont pas de champ propre.</summary>
public sealed partial class IssueSlot : ObservableObject
{
    [ObservableProperty]
    private FieldIssue? _issue;
}

/// <summary>Répartit les problèmes du moteur entre les champs, d'après le chemin de la propriété.</summary>
internal sealed class IssueMap
{
    private readonly Dictionary<string, Action<FieldIssue?>> _fields = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string path, Action<FieldIssue?> show) => _fields.Add(path, show);

    /// <summary>Affiche sur chaque champ sa remarque la plus grave et renvoie les problèmes sans champ.</summary>
    public IReadOnlyList<ValidationIssue> Show(IReadOnlyList<ValidationIssue> issues)
    {
        foreach (var (path, show) in _fields)
        {
            show(FieldIssue.Worst(issues.Where(i => path.Equals(i.Path, StringComparison.OrdinalIgnoreCase)).Select(UnattendText.ToFieldIssue)));
        }

        return issues.Where(i => i.Path is null || !_fields.ContainsKey(i.Path)).ToList();
    }
}
