using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Remove;
using Ntlike.Core.Components.Dependencies;

namespace Ntlike.App.ViewModels.Remove;

/// <summary>
/// Liens de la ligne choisie (« Nécessaire à », « Dépend de ») et ce que son retrait empêche de fonctionner, sous la liste des
/// pages « Composants » et « Services ».
/// </summary>
public sealed partial class DependencyPanelViewModel : ObservableObject
{
    private const int MaxTitle = 32;
    private const int MaxText = 100;

    /// <summary>L'avertissement partage sa ligne avec les boutons.</summary>
    private const int MaxWarning = 50;
    private const int MaxLines = 25;

    private readonly Action<IReadOnlyList<DependencyItem>> _remove;
    private readonly Action<IReadOnlyList<DependencyItem>> _keep;
    private readonly Action<IReadOnlyList<DependencyLink>> _cut;
    private IReadOnlyList<DependencyItem> _broken = [];
    private IReadOnlyList<DependencyItem> _causes = [];
    private IReadOnlyList<DependencyLink> _cuttable = [];

    /// <param name="remove">Retire aussi ces éléments.</param>
    /// <param name="keep">Annule le retrait de ces éléments.</param>
    /// <param name="cut">Retire ces dépendances entre services.</param>
    internal DependencyPanelViewModel(Action<IReadOnlyList<DependencyItem>> remove, Action<IReadOnlyList<DependencyItem>> keep, Action<IReadOnlyList<DependencyLink>> cut)
    {
        _cut = cut;
        _remove = remove;
        _keep = keep;
    }

    /// <summary>Ce qui a besoin de la ligne choisie, ou null.</summary>
    [ObservableProperty]
    private string? _requiredBy;

    [ObservableProperty]
    private string? _requiredByDetail;

    /// <summary>Ce dont la ligne choisie a besoin, ou null.</summary>
    [ObservableProperty]
    private string? _dependsOn;

    [ObservableProperty]
    private string? _dependsOnDetail;

    /// <summary>« Ne fonctionnera plus : … », ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning), nameof(CanRemoveToo))]
    private string? _warning;

    [ObservableProperty]
    private string? _warningDetail;

    public bool HasWarning => Warning is not null;

    /// <summary>Faux si seule une fonction de Windows est touchée : elle ne se retire pas.</summary>
    public bool CanRemoveToo => _broken.Count > 0;

    /// <summary>Vrai si un service attend un autre service qui part ou qui est désactivé.</summary>
    public bool CanCut => _cuttable.Count > 0;

    /// <summary>Les services démarrent sans celui qui part.</summary>
    [RelayCommand]
    private void Cut() => _cut(_cuttable);

    /// <summary>Retire aussi ce qui ne fonctionnera plus.</summary>
    [RelayCommand]
    private void RemoveToo() => _remove(_broken);

    /// <summary>Annule le retrait qui en est la cause.</summary>
    [RelayCommand]
    private void Keep() => _keep(_causes);

    /// <param name="subject">Éléments des lignes choisies.</param>
    /// <param name="showsLinks">Vrai pour une ligne seule : ses liens sont montrés.</param>
    internal void Show(DependencyGraph graph, IReadOnlyList<DependencyItem> subject, RemovalOutcome outcome, bool showsLinks)
    {
        var own = subject.ToHashSet();
        var requiredBy = showsLinks ? graph.RequiredBy(subject).Where(l => !own.Contains(l.Item)).Select(l => l.Item).Distinct().ToList() : [];
        RequiredBy = Join(requiredBy.Select(Short));
        RequiredByDetail = Lines(requiredBy);

        // Plusieurs besoins pour un lien : un seul suffit. Le programme ou le dossier de l'élément lui-même n'est pas montré.
        var needs = showsLinks ? graph.DependsOn(subject).Where(l => l.Needs.All(n => n.Kind != DependencyKind.File)).Select(l => l.Needs.Where(n => !own.Contains(n)).ToList()).Where(n => n.Count > 0).ToList() : [];
        DependsOn = Join(needs.Select(n => string.Join(" ou ", n.Where(i => i.IsPresent || !graph.HasImage).DefaultIfEmpty(n[0]).Take(2).Select(Short))));
        DependsOnDetail = Lines(needs.SelectMany(n => n).Distinct().ToList());

        var broken = graph.Broken(outcome.IsRemoved, subject, outcome.IsCut);
        _broken = broken.Select(b => b.Item).Where(outcome.CanRemove).ToList();
        _causes = broken.Select(b => b.Cause).Distinct().ToList();
        Warning = broken.Count == 0 ? null : (broken.Count == 1 ? "Ne fonctionnera plus : " : "Ne fonctionneront plus : ") + Join(broken.Select(b => Short(b.Item)), MaxWarning);
        WarningDetail = Lines(broken.Select(b => b.Item).ToList());
        var unable = broken.Select(b => b.Item).ToHashSet();
        _cuttable = graph.RequiredBy(_causes).Where(l => ServiceDependencies.IsBetweenServices(l) && unable.Contains(l.Item) && !outcome.IsCut(l)).ToList();
        OnPropertyChanged(nameof(CanRemoveToo));
        OnPropertyChanged(nameof(CanCut));
    }

    /// <summary>Nom affiché, ou nom technique s'il est plus court qu'un long titre.</summary>
    private static string Short(DependencyItem item) => item.Title is { Length: > 0 } title && (title.Length <= MaxTitle || item.Kind == DependencyKind.Function) ? title
        : item.Kind is DependencyKind.File or DependencyKind.Task ? item.Name.TrimEnd('\\')[(item.Name.TrimEnd('\\').LastIndexOf('\\') + 1)..]
        : item.Name.Split('~', '_')[0] is { Length: > 0 } name ? name : item.Name;

    /// <summary>« A, B, C et 12 autres » ; null si la liste est vide.</summary>
    private static string? Join(IEnumerable<string> names, int width = MaxText)
    {
        var list = names.Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (list.Count == 0)
        {
            return null;
        }

        var shown = 1;
        while (shown < list.Count && list.Take(shown + 1).Sum(n => n.Length + 2) <= width)
        {
            shown++;
        }

        var rest = list.Count - shown;
        return string.Join(", ", list.Take(shown)) + (rest == 0 ? string.Empty : rest == 1 ? " et 1 autre" : $" et {rest} autres");
    }

    private static string? Lines(IReadOnlyList<DependencyItem> items) => items.Count == 0 ? null
        : string.Join(Environment.NewLine, items.Take(MaxLines).Select(i => i.ToString()))
            + (items.Count > MaxLines ? $"{Environment.NewLine}… {items.Count - MaxLines} autres" : string.Empty);
}
