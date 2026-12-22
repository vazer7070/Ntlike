namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Élément d'une liste d'ajouts : ligne de la liste et panneau de détail.</summary>
public abstract class AdditionRowViewModel : InspectedViewModel
{
    protected AdditionRowViewModel(AdditionServices services)
        : base(services)
    {
    }

    /// <summary>Objet du preset.</summary>
    public abstract object Model { get; }

    /// <summary>Faux si le preset ne sait pas désactiver l'élément.</summary>
    public virtual bool CanDisable => true;

    public abstract bool IsEnabled { get; set; }

    /// <summary>Première colonne.</summary>
    public string Name => string.IsNullOrWhiteSpace(NameText) ? "Sans nom" : NameText.Trim();

    /// <summary>Deuxième colonne.</summary>
    public abstract string Kind { get; }

    /// <summary>Troisième colonne.</summary>
    public virtual string Extra => string.Empty;

    protected abstract string? NameText { get; }

    protected override bool ShowsIssues => IsEnabled;

    /// <summary>Copie de l'objet du preset.</summary>
    public abstract object CloneModel();

    /// <summary>Vrai si la ligne représente cet objet du preset.</summary>
    internal virtual bool Represents(object model) => ReferenceEquals(model, Model);

    internal bool Matches(string search) =>
        new[] { Name, Kind, Extra, SearchText }.Any(t => t is not null && t.Contains(search, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Texte supplémentaire trouvé par la recherche.</summary>
    protected virtual string? SearchText => null;

    protected override void Refresh()
    {
        base.Refresh();
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(Extra));
        OnPropertyChanged(nameof(IsEnabled));
    }
}
