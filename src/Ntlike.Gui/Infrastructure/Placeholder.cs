using System.Windows;

namespace Ntlike.Gui.Infrastructure;

/// <summary>
/// Texte d'exemple affiché dans un <c>TextBox</c> ou une liste modifiable vide : <c>infra:Placeholder.Text="ex. PC-%SERIAL%"</c>.
/// Les modèles de <c>Themes/Inputs.xaml</c> l'affichent ; il ne remplace pas un libellé.
/// </summary>
public static class Placeholder
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(Placeholder), new FrameworkPropertyMetadata(null));

    public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);

    public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);
}
