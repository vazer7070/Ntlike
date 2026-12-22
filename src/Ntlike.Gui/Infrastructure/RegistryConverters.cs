using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Ntlike.Gui.Infrastructure;

/// <summary>
/// Largeur disponible → visibilité, pour adapter une page à la taille de la fenêtre : <c>ConverterParameter=900</c> n'affiche
/// l'élément qu'à partir de 900 pixels, <c>ConverterParameter=-900</c> seulement en dessous.
/// </summary>
[ValueConversion(typeof(double), typeof(Visibility))]
public sealed class WidthToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var width = value is double actual ? actual : 0;
        var limit = System.Convert.ToDouble(parameter, CultureInfo.InvariantCulture);
        var isWide = width >= Math.Abs(limit);
        return isWide == (limit >= 0) ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
