using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Ntlike.Gui.Infrastructure;

/// <summary>
/// Colonne affichée si la page est assez large (<c>ConverterParameter</c>) et si toutes les conditions suivantes sont vraies :
/// première valeur = largeur, les autres = booléens.
/// </summary>
public sealed class WideColumnConverter : IMultiValueConverter
{
    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(values);
        return values is [double width, ..] && width >= System.Convert.ToDouble(parameter, CultureInfo.InvariantCulture) && values.Skip(1).All(v => v is true)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        targetTypes.Select(_ => Binding.DoNothing).ToArray();
}

/// <summary>Niveau dans une arborescence → retrait à gauche (16 pixels par niveau).</summary>
[ValueConversion(typeof(int), typeof(Thickness))]
public sealed class LevelToMarginConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => new Thickness(value is int level ? level * 16 : 0, 0, 0, 0);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>
/// Grille à sélection multiple avec des cases à cocher : un clic sur la case d'une ligne sélectionnée ne défait pas la sélection,
/// à laquelle la page applique le choix.
/// </summary>
public static class GridCheckBoxes
{
    /// <summary>Vrai pour conserver la sélection (<c>infra:GridCheckBoxes.KeepSelection="True"</c>).</summary>
    public static readonly DependencyProperty KeepSelectionProperty = DependencyProperty.RegisterAttached(
        "KeepSelection", typeof(bool), typeof(GridCheckBoxes), new PropertyMetadata(false, OnKeepSelectionChanged));

    public static bool GetKeepSelection(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(KeepSelectionProperty);
    }

    public static void SetKeepSelection(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(KeepSelectionProperty, value);
    }

    private static void OnKeepSelectionChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not DataGrid grid)
        {
            return;
        }

        grid.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
        if (e.NewValue is true)
        {
            grid.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        }
    }

    private static void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid { SelectedItems.Count: > 1 } || Keyboard.Modifiers != ModifierKeys.None
            || Find<CheckBox>(e.OriginalSource as DependencyObject) is not { IsEnabled: true } box
            || Find<DataGridDetailsPresenter>(box) is not null
            || Find<DataGridRow>(box) is not { IsSelected: true })
        {
            return;
        }

        box.SetCurrentValue(ToggleButton.IsCheckedProperty, box.IsChecked != true);
        e.Handled = true;
    }

    private static T? Find<T>(DependencyObject? element)
        where T : DependencyObject
    {
        while (element is not null and not T)
        {
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }

        return element as T;
    }
}
