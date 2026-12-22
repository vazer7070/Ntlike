using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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

/// <summary>
/// Part d'une dimension (<c>ConverterParameter=0.25</c>), pour limiter la hauteur d'une liste selon la taille de la fenêtre :
/// <c>MaxHeight="{Binding ActualHeight, ElementName=Root, Converter={StaticResource Fraction}, ConverterParameter=0.25}"</c>.
/// </summary>
[ValueConversion(typeof(double), typeof(double))]
public sealed class FractionConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double size && size > 0 ? size * System.Convert.ToDouble(parameter, CultureInfo.InvariantCulture) : double.PositiveInfinity;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Gravité (<see cref="IssueSeverity"/> ou <see cref="LogLevel"/>) → glyphe, pour ne pas s'en remettre à la seule couleur.</summary>
[ValueConversion(typeof(object), typeof(string))]
public sealed class CheckResultToGlyphConverter : IValueConverter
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
/// Remplace les espaces des signes doubles français (« », :, ;, ?, !) par des espaces insécables, pour qu'un message ne soit pas
/// coupé avant un signe dans une colonne étroite. Affichage seulement.
/// </summary>
[ValueConversion(typeof(string), typeof(string))]
public sealed class FrenchSpacingConverter : IValueConverter
{
    private const char NoBreakSpace = '\u00A0';

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string text)
        {
            return value;
        }

        var characters = text.ToCharArray();
        for (var i = 0; i < characters.Length; i++)
        {
            if (characters[i] == ' '
                && ((i > 0 && characters[i - 1] == '«') || (i + 1 < characters.Length && characters[i + 1] is '»' or ':' or ';' or '?' or '!')))
            {
                characters[i] = NoBreakSpace;
            }
        }

        return new string(characters);
    }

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

/// <summary>Garde visible l'élément sélectionné d'une liste, y compris quand la sélection vient de la page (élément ajouté, déplacé).</summary>
public static class SelectionScroll
{
    /// <summary>Vrai pour faire défiler la liste jusqu'à l'élément sélectionné (<c>infra:SelectionScroll.IsEnabled="True"</c>).</summary>
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SelectionScroll), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsEnabledProperty);
    }

    public static void SetIsEnabled(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsEnabledProperty, value);
    }

    private static void OnIsEnabledChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not Selector selector)
        {
            return;
        }

        selector.SelectionChanged -= OnSelectionChanged;
        selector.Loaded -= OnLoaded;
        if (e.NewValue is true)
        {
            selector.SelectionChanged += OnSelectionChanged;
            selector.Loaded += OnLoaded;
        }
    }

    private static void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // L'événement remonte aussi des listes contenues dans la grille (listes déroulantes des cellules).
        if (ReferenceEquals(sender, e.OriginalSource))
        {
            ScrollToSelection(sender);
        }
    }

    /// <summary>La sélection a pu changer avant l'affichage de la liste, par exemple dans un onglet encore fermé.</summary>
    private static void OnLoaded(object sender, RoutedEventArgs e) => ScrollToSelection(sender);

    private static void ScrollToSelection(object sender)
    {
        switch (sender)
        {
            case DataGrid { SelectedItem: { } item } grid:
                grid.ScrollIntoView(item);
                break;
            case ListBox { SelectedItem: { } item } list:
                list.ScrollIntoView(item);
                break;
        }
    }
}
