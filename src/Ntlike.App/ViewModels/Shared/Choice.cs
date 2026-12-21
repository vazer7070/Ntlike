namespace Ntlike.App.ViewModels.Shared;

/// <summary>
/// Option d'une liste déroulante : valeur et libellé français. Utilisation XAML :
/// <c>ItemsSource="{Binding Modes}" DisplayMemberPath="Label" SelectedValuePath="Value" SelectedValue="{Binding Mode}"</c>.
/// </summary>
public sealed record Choice<T>(T Value, string Label, string? Description = null)
{
    public override string ToString() => Label;
}

/// <summary>Construction de listes de <see cref="Choice{T}"/>.</summary>
public static class Choices
{
    /// <summary>Toutes les valeurs d'une énumération, avec leurs libellés.</summary>
    /// <param name="label">Libellé français de chaque valeur (repli : nom de la valeur).</param>
    /// <param name="exclude">Valeurs à ne pas proposer (ex. combinaisons de drapeaux).</param>
    public static IReadOnlyList<Choice<T>> ForEnum<T>(Func<T, string?> label, params T[] exclude)
        where T : struct, Enum =>
        Enum.GetValues<T>()
            .Where(v => !exclude.Contains(v))
            .Select(v => new Choice<T>(v, label(v) ?? v.ToString()))
            .ToList();
}
