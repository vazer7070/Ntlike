using System.Globalization;
using System.Windows.Data;
using Ntlike.App.Services.Source;
using Ntlike.Core.Validation;

namespace Ntlike.Gui.Infrastructure;

/// <summary>Gravité d'une remarque → icône (Segoe Fluent Icons).</summary>
public sealed class SeverityToGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        IssueSeverity.Error => "\uEA39",
        IssueSeverity.Warning => "\uE7BA",
        _ => "\uE946",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>État d'un outil → icône.</summary>
public sealed class ToolAvailabilityToGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        ToolAvailability.Available => "\uE73E",
        ToolAvailability.Optional => "\uE946",
        ToolAvailability.Missing => "\uEA39",
        _ => "\uE9CE",
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>État d'un outil → pinceau de son icône.</summary>
public sealed class ToolAvailabilityToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => ConverterHelpers.FindBrush(value switch
    {
        ToolAvailability.Available => "SuccessBrush",
        ToolAvailability.Optional => "InfoBrush",
        ToolAvailability.Missing => "DangerBrush",
        _ => "TextSecondaryBrush",
    });

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
