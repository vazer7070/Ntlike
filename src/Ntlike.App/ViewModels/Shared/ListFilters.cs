namespace Ntlike.App.ViewModels.Shared;

/// <summary>Les trois filtres que toutes les longues listes ont, avec les mêmes mots et en dernier.</summary>
public static class ListFilters
{
    /// <param name="own">Filtres propres à la liste.</param>
    /// <param name="modified">Ce que le preset change, même si l'image est déjà ainsi.</param>
    /// <param name="favorites">Lignes à étoile.</param>
    /// <param name="different">Ce que la construction changera vraiment : le preset demande autre chose que ce que l'image contient.</param>
    /// <param name="isFeminine">Accord avec le nom des lignes.</param>
    public static IReadOnlyList<Choice<T>> With<T>(IEnumerable<Choice<T>> own, T modified, T favorites, T different, bool isFeminine = false) =>
    [
        .. own,
        new(modified, isFeminine ? "Modifiées" : "Modifiés"),
        new(favorites, isFeminine ? "Favorites" : "Favoris"),
        new(different, isFeminine ? "Différentes de l'image" : "Différents de l'image"),
    ];
}
