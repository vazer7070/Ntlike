using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.Core.Import;

namespace Ntlike.App.ViewModels.Exchange;

/// <summary>Contenu d'une fenêtre d'import, de comparaison, d'historique ou de copie.</summary>
public abstract class ExchangeWindowViewModel : ObservableObject
{
    public abstract string Title { get; }

    /// <summary>Fichier, dossier ou ordinateur montré ; null si le titre suffit.</summary>
    public virtual string? Source => null;

    /// <summary>L'utilisateur a validé.</summary>
    public bool IsAccepted { get; private set; }

    /// <summary>La fenêtre doit se fermer.</summary>
    public event EventHandler? CloseRequested;

    protected void Accept()
    {
        IsAccepted = true;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Réglage nommé sans répéter sa partie : <c>unattend.timeZone</c> donne <c>timeZone</c>, un élément de liste son nom.</summary>
    internal static string NameOf(PresetPart part, string path, string? item)
    {
        var name = path.StartsWith(part.Id + ".", StringComparison.Ordinal) ? path[(part.Id.Length + 1)..] : path;
        if (item is null)
        {
            return name;
        }

        var bracket = name.IndexOf('[', StringComparison.Ordinal);
        var rest = bracket < 0 ? string.Empty : name[(name.LastIndexOf(']') + 1)..];
        return $"{(bracket < 0 ? name : name[..bracket])} : {item}{rest}";
    }
}

/// <summary>Réglage qui diffère entre deux presets.</summary>
public sealed class DifferenceRow(PresetDifference difference)
{
    public string Name { get; } = ExchangeWindowViewModel.NameOf(difference.Part, difference.Path, difference.Item);

    public string Path => difference.Path;

    public string Before { get; } = difference.Kind == PresetDifferenceKind.Reordered ? "autre ordre" : difference.Before ?? string.Empty;

    public string After => difference.After ?? string.Empty;
}

/// <summary>Partie d'un preset et ses différences.</summary>
public sealed class DifferencePart(PresetPart part, IReadOnlyList<DifferenceRow> rows)
{
    public string Title => part.Title;

    public IReadOnlyList<DifferenceRow> Rows { get; } = rows;

    public int Count => Rows.Count;

    public static List<DifferencePart> From(IEnumerable<PresetDifference> differences) =>
        differences.GroupBy(d => d.Part).Select(g => new DifferencePart(g.Key, g.Select(d => new DifferenceRow(d)).ToList())).ToList();
}

/// <summary>Différences entre deux presets, partie par partie.</summary>
public sealed partial class DifferencesViewModel : ObservableObject
{
    /// <summary>Titre de la colonne de gauche.</summary>
    [ObservableProperty]
    private string _beforeTitle = "Avant";

    /// <summary>Titre de la colonne de droite.</summary>
    [ObservableProperty]
    private string _afterTitle = "Après";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private IReadOnlyList<DifferencePart> _parts = [];

    [ObservableProperty]
    private DifferencePart? _selectedPart;

    public bool IsEmpty => Parts.Count == 0;

    public void Show(IEnumerable<PresetDifference> differences)
    {
        var title = SelectedPart?.Title;
        Parts = DifferencePart.From(differences);
        SelectedPart = Parts.FirstOrDefault(p => p.Title == title) ?? Parts.FirstOrDefault();
    }
}
