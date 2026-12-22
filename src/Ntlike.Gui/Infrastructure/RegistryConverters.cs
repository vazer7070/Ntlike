using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Ntlike.App.Services;
using Ntlike.Core.Validation;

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

/// <summary>Gravité (<see cref="IssueSeverity"/> ou <see cref="LogLevel"/>) → glyphe, pour ne pas s'en remettre à la seule couleur.</summary>
[ValueConversion(typeof(object), typeof(string))]
public sealed class SeverityToGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        IssueSeverity.Error or LogLevel.Error => "\uE783",
        IssueSeverity.Warning or LogLevel.Warning => "\uE7BA",
        LogLevel.Success => "\uE73E",
        LogLevel.Debug => "\uE895",
        _ => "\uE946",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>
/// Empêche la molette de changer la valeur d'une liste déroulante fermée (WPF le fait dès qu'elle a le focus) : le défilement
/// est transmis au conteneur. Sans cela, faire défiler la page après un choix modifie ce choix en silence.
/// </summary>
public static class ComboBoxWheel
{
    /// <summary>Vrai pour transmettre la molette au conteneur (<c>infra:ComboBoxWheel.PassThrough="True"</c>).</summary>
    public static readonly DependencyProperty PassThroughProperty = DependencyProperty.RegisterAttached(
        "PassThrough", typeof(bool), typeof(ComboBoxWheel), new PropertyMetadata(false, OnPassThroughChanged));

    public static bool GetPassThrough(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(PassThroughProperty);
    }

    public static void SetPassThrough(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(PassThroughProperty, value);
    }

    private static void OnPassThroughChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not ComboBox combo)
        {
            return;
        }

        combo.PreviewMouseWheel -= OnPreviewMouseWheel;
        if (e.NewValue is true)
        {
            combo.PreviewMouseWheel += OnPreviewMouseWheel;
        }
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ComboBox { IsDropDownOpen: false } combo || VisualTreeHelper.GetParent(combo) is not UIElement parent)
        {
            return;
        }

        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = combo });
    }
}
