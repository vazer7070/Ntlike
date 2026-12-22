using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Components;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Remove;

/// <summary>Liste de motifs du preset éditée par <see cref="PatternListViewModel"/>.</summary>
/// <param name="Label">Libellé (« Application »).</param>
/// <param name="PropertyPath">Propriété du preset (ex. <c>components.removeAppx</c>).</param>
/// <param name="List">Accès à la liste, relu à chaque opération.</param>
/// <param name="Placeholder">Exemple de motif.</param>
/// <param name="Count">Nombre d'éléments de l'image désignés par un motif sans <c>!</c> ; null sans image.</param>
public sealed record PatternSource(string Label, string PropertyPath, Func<List<string>> List, string Placeholder, Func<string, CancellationToken, Task<int?>> Count)
{
    /// <summary>Saisie prête à être écrite (ex. chemin rendu relatif) ; par défaut, espaces et guillemets de bord retirés.</summary>
    public Func<string, string>? Normalize { get; init; }

    public override string ToString() => Label;
}

/// <summary>Motif d'une liste du preset.</summary>
public sealed partial class PatternRow(PatternSource source, string pattern) : ObservableObject
{
    public PatternSource Source { get; } = source;

    public string List => Source.Label;

    public string Pattern { get; } = pattern;

    /// <summary>Éléments de l'image désignés ; null sans image ou pendant le calcul.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoMatch))]
    private int? _count;

    [ObservableProperty]
    private ValidationIssue? _issue;

    public bool HasNoMatch => Count == 0;
}

/// <summary>Motifs du preset, toutes listes confondues : saisie libre, nombre d'éléments trouvés, retrait.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Remove.PatternListView</c>.</remarks>
public sealed partial class PatternListViewModel : ObservableObject
{
    private readonly PresetSectionValidator _validator;
    private readonly Action _changed;
    private readonly LatestTask _counting = new();
    private bool _isStale = true;

    /// <param name="changed">Appelé après chaque modification.</param>
    public PatternListViewModel(IReadOnlyList<PatternSource> sources, PresetSectionValidator validator, Action changed)
    {
        ArgumentNullException.ThrowIfNull(sources);
        Sources = sources;
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        _source = sources[0];
    }

    public IReadOnlyList<PatternSource> Sources { get; }

    public bool HasSeveralSources => Sources.Count > 1;

    /// <summary>Texte de la liste vide.</summary>
    public string EmptyText { get; init; } = "Aucun motif";

    public ObservableCollection<PatternRow> Rows { get; } = [];

    /// <summary>Liste qui reçoit la saisie.</summary>
    [ObservableProperty]
    private PatternSource _source;

    /// <summary>Saisie : un motif, ou plusieurs séparés par « ; ».</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private string _text = string.Empty;

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    private IReadOnlyList<PatternRow> _selection = [];

    [ObservableProperty]
    private bool _hasCounts;

    /// <summary>Liste affichée : elle n'est relue, validée et comptée qu'à ce moment.</summary>
    [ObservableProperty]
    private bool _isVisible;

    public int Count => Rows.Count;

    /// <summary>Fin du calcul en cours.</summary>
    internal Task Completion => _counting.Completion;

    /// <summary>Relit les listes du preset, leurs problèmes et le nombre d'éléments désignés.</summary>
    public void Refresh()
    {
        _isStale = true;
        if (!IsVisible)
        {
            _counting.Cancel();
            return;
        }

        _isStale = false;
        var current = Sources.SelectMany(s => s.List().Select(p => (Source: s, Pattern: p))).ToList();
        if (!current.SequenceEqual(Rows.Select(r => (r.Source, r.Pattern))))
        {
            Rows.Clear();
            foreach (var (source, pattern) in current)
            {
                Rows.Add(new PatternRow(source, pattern));
            }

            OnPropertyChanged(nameof(Count));
        }

        var allIssues = Sources.Select(s => s.PropertyPath[..(s.PropertyPath.IndexOf('.', StringComparison.Ordinal) + 1)]).Distinct(StringComparer.Ordinal)
            .SelectMany(_validator.Validate).ToLookup(i => i.Path!, StringComparer.Ordinal);
        foreach (var source in Sources)
        {
            var index = 0;
            foreach (var row in Rows.Where(r => ReferenceEquals(r.Source, source)))
            {
                row.Issue = allIssues[$"{source.PropertyPath}[{index++}]"].MaxBy(i => i.Severity);
            }
        }

        _ = _counting.Start(CountAsync);
    }

    internal void Cancel() => _counting.Cancel();

    partial void OnIsVisibleChanged(bool value)
    {
        if (value && _isStale)
        {
            Refresh();
        }
    }

    private bool CanAdd() => !string.IsNullOrWhiteSpace(Text);

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        var list = Source.List();
        var before = list.Count;
        RemovalListEditor.AddMissing(list, StringListEditorViewModel.SplitLines(Text).Select(Clean).Where(p => RemovalPatterns.Bare(p).Length > 0));
        Text = string.Empty;
        if (list.Count != before)
        {
            _changed();
        }
    }

    private bool CanRemove(PatternRow? row) => row is not null || Selection.Count > 0;

    /// <summary>Retire un motif, ou la sélection.</summary>
    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove(PatternRow? row)
    {
        foreach (var item in row is null ? Selection.ToList() : [row])
        {
            item.Source.List().Remove(item.Pattern);
        }

        Selection = [];
        _changed();
    }

    private string Clean(string value)
    {
        var text = value.Trim().Trim('"').Trim();
        if (Source.Normalize is not { } normalize)
        {
            return text;
        }

        return RemovalPatterns.IsKeep(text) ? RemovalPatterns.ToKeep(normalize(RemovalPatterns.Bare(text))) : normalize(text);
    }

    private async Task CountAsync(CancellationToken cancellationToken)
    {
        var known = false;
        foreach (var row in Rows.ToList())
        {
            var count = await row.Source.Count(RemovalPatterns.Bare(row.Pattern), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            row.Count = count;
            known |= count is not null;
        }

        HasCounts = known;
    }
}
