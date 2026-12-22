using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Ntlike.Core.Deployment.Pxe;

namespace Ntlike.Gui.Infrastructure;

/// <summary>Texte vide → visible : valeur par défaut montrée dans un champ sans saisie.</summary>
[ValueConversion(typeof(string), typeof(Visibility))]
public sealed class FogEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.IsNullOrEmpty(value as string) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Résultat d'une vérification du démarrage réseau → glyphe.</summary>
[ValueConversion(typeof(PxeCheckStatus), typeof(string))]
public sealed class PxeStatusToGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        PxeCheckStatus.Error => "\uEA39",
        PxeCheckStatus.Warning => "\uE7BA",
        _ => "\uE73E",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Résultat d'une vérification du démarrage réseau → couleur du thème.</summary>
[ValueConversion(typeof(PxeCheckStatus), typeof(System.Windows.Media.Brush))]
public sealed class PxeStatusToBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Application.Current?.TryFindResource(value switch
    {
        PxeCheckStatus.Error => "DangerBrush",
        PxeCheckStatus.Warning => "WarningBrush",
        _ => "SuccessBrush",
    });

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
