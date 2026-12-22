using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Ntlike.Gui.Infrastructure;

/// <summary>Rang dans une liste, à partir de 1 (<c>ItemsControl.AlternationIndex</c> commence à 0).</summary>
public sealed class OneBasedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int index ? (index + 1).ToString(culture) : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Fichiers et dossiers déposés depuis l'Explorateur.</summary>
internal static class FileDrop
{
    /// <summary>À appeler pendant le survol : curseur « copier » pour des fichiers, « interdit » sinon.</summary>
    public static void Accept(DragEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>Chemins déposés.</summary>
    public static IReadOnlyList<string> Take(DragEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.Handled = true;
        return e.Data.GetData(DataFormats.FileDrop) as string[] ?? [];
    }
}
