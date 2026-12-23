using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Linux.Packages;

/// <summary>Base des onglets « Snaps » et « Flatpak » : ce que l'image contient, à cocher, et les noms ou motifs écrits à la main.</summary>
public abstract partial class LinuxBundleListViewModel : ObservableObject
{
    private readonly LinuxLines _lines;
    private readonly string _emptyText;

    protected LinuxBundleListViewModel(LinuxPackageChoices choices, string removedTitle, string emptyText)
    {
        Choices = choices ?? throw new ArgumentNullException(nameof(choices));
        _emptyText = emptyText;
        _lines = new LinuxLines(choices, removedTitle, emptyText, o => ListOf(o));
        choices.Loaded += (_, _) =>
        {
            Rows.ReplaceAll(choices.Inventory is { } inventory ? Read(inventory) : []);
            Reload();
        };
        choices.OptionsChanged += (_, _) => Reload();
        choices.PropertyChanged += (_, _) => OnPropertyChanged(nameof(EmptyText));
    }

    public string EmptyText => Choices.Inventory is null ? Choices.EmptyText : _emptyText;

    public BulkCollection<LinuxBundleRow> Rows { get; } = [];

    /// <summary>Lignes sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleSelectionCommand))]
    private IReadOnlyList<LinuxBundleRow> _selection = [];

    /// <summary>« 3 retirés — 540 Mo ».</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    public StringListEditorViewModel Removed => _lines.Editor;

    protected LinuxPackageChoices Choices { get; }

    private List<string> Lines => ListOf(Choices.Session.Preset.Linux);

    private bool HasSelection => Selection.Count > 0;

    protected abstract List<string> ListOf(Core.Linux.LinuxOptions options);

    protected abstract IEnumerable<LinuxBundleRow> Read(LinuxPackageInventory inventory);

    /// <summary>Motifs venus des groupes à retirer.</summary>
    protected abstract IReadOnlyList<string> GroupLines { get; }

    /// <summary>Appelé avant qu'une ligne soit gardée.</summary>
    protected virtual void BeforeRestore()
    {
    }

    protected virtual void Reload()
    {
        _lines.Reload(Choices);
        var (removed, kept, groups) = (Patterns(Lines.Where(l => l is not ['!', ..])), Patterns(Lines.Where(l => l is ['!', ..]).Select(l => l[1..])), Patterns(GroupLines));
        foreach (var row in Rows)
        {
            var isKept = kept.Exists(p => p.Matches(row.Id));
            var isAsked = removed.Exists(p => p.Matches(row.Id));
            var isGroup = groups.Exists(p => p.Matches(row.Id));
            row.Show(!isKept && (isAsked || isGroup), isKept ? "Gardé" : isAsked ? "Retiré" : isGroup ? "Par un groupe" : string.Empty);
        }

        var gone = Rows.Where(r => r.IsRemoved).ToList();
        Summary = gone.Count == 0 ? string.Empty : $"{gone.Count} {(gone.Count > 1 ? "retirés" : "retiré")} — {FrenchFormat.Size(gone.Sum(r => r.Size))}";
    }

    protected LinuxBundleRow Row(string id, string name, string detail, long size) => new(id, name, detail, size, Choose);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleSelection() => Write(Selection, !Selection.All(r => r.IsRemoved));

    private void Choose(LinuxBundleRow row, bool isRemoved) => Write(Selection.Contains(row) ? Selection : [row], isRemoved);

    private void Write(IReadOnlyList<LinuxBundleRow> rows, bool isRemoved)
    {
        var names = rows.Select(r => r.Id).ToList();
        if (isRemoved)
        {
            Lines.RemoveAll(l => l is ['!', ..] && names.Exists(new LinuxPackagePattern(l).Matches));
        }
        else
        {
            BeforeRestore();
        }

        Lines.RemoveAll(l => names.Contains(l.Trim().TrimStart('!'), StringComparer.Ordinal));
        var chosen = Patterns(Lines.Where(l => l is not ['!', ..]).Concat(GroupLines));
        Lines.AddRange(names.Where(n => chosen.Exists(p => p.Matches(n)) != isRemoved).Select(n => isRemoved ? n : "!" + n).ToList());
        Choices.Changed();
    }

    private static List<LinuxPackagePattern> Patterns(IEnumerable<string> lines) => lines.Select(l => new LinuxPackagePattern(l.Trim())).ToList();
}
