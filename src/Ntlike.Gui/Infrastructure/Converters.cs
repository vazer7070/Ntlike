using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Ntlike.App.Services;
using Ntlike.App.ViewModels;
using Ntlike.Core.Catalog;
using Ntlike.Core.Validation;

namespace Ntlike.Gui.Infrastructure;

/// <summary>Vrai → Visible, faux → Collapsed. <c>ConverterParameter=Invert</c> inverse le résultat.</summary>
[ValueConversion(typeof(bool), typeof(Visibility))]
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is true;
        if (ConverterHelpers.IsInvert(parameter))
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var visible = value is Visibility.Visible;
        return ConverterHelpers.IsInvert(parameter) ? !visible : visible;
    }
}

/// <summary>Inverse un booléen.</summary>
[ValueConversion(typeof(bool), typeof(bool))]
public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

/// <summary>
/// Null, chaîne vide ou collection vide → Collapsed ; sinon Visible. <c>ConverterParameter=Invert</c> inverse le résultat
/// (pratique pour afficher un message « aucun élément »).
/// </summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasValue = ConverterHelpers.HasValue(value);
        if (ConverterHelpers.IsInvert(parameter))
        {
            hasValue = !hasValue;
        }

        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Null → vrai (ex. barre de progression indéterminée quand la progression est inconnue).</summary>
public sealed class IsNullConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var isNull = !ConverterHelpers.HasValue(value);
        return ConverterHelpers.IsInvert(parameter) ? !isNull : isNull;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>
/// Liaison d'une énumération à des boutons radio : <c>IsChecked="{Binding Mode, Converter={StaticResource EnumToBool}, ConverterParameter=Fixed}"</c>.
/// </summary>
public sealed class EnumToBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not null && parameter is not null &&
        string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not true || parameter is null)
        {
            return Binding.DoNothing;
        }

        var enumType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        return enumType.IsEnum && Enum.TryParse(enumType, parameter.ToString(), ignoreCase: true, out var result)
            ? result!
            : Binding.DoNothing;
    }
}

/// <summary>Taille en octets → texte lisible (« 4,2 Go »).</summary>
public sealed class BytesToSizeConverter : IValueConverter
{
    private static readonly string[] Units = ["o", "Ko", "Mo", "Go", "To"];

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double? bytes = value switch
        {
            long l => l,
            ulong ul => ul,
            int i => i,
            double d => d,
            _ => null,
        };
        return bytes is null ? string.Empty : Format(bytes.Value);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;

    public static string Format(double bytes)
    {
        var unit = 0;
        while (Math.Abs(bytes) >= 1024 && unit < Units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }

        var format = unit == 0 ? "0" : "0.#";
        return bytes.ToString(format, CultureInfo.CurrentCulture) + " " + Units[unit];
    }
}

/// <summary>Niveau de risque → pinceau (vert, orange, rouge…).</summary>
public sealed class RiskToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value switch
        {
            RiskLevel.Safe => "SuccessBrush",
            RiskLevel.Caution => "InfoBrush",
            RiskLevel.Risky => "WarningBrush",
            RiskLevel.Dangerous => "DangerBrush",
            _ => "TextSecondaryBrush",
        };
        return ConverterHelpers.FindBrush(key);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Niveau de risque → libellé français.</summary>
public sealed class RiskToLabelConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        RiskLevel.Safe => "Sûr",
        RiskLevel.Caution => "Prudence",
        RiskLevel.Risky => "Risqué",
        RiskLevel.Dangerous => "Dangereux",
        _ => string.Empty,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Niveau de journal ou gravité de validation → pinceau (<c>Console</c> : teintes claires pour un fond sombre).</summary>
public sealed class SeverityToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var isConsole = parameter is string text && text.Equals("Console", StringComparison.OrdinalIgnoreCase);
        return ConverterHelpers.FindBrush(isConsole ? ConsoleKey(value) : Key(value));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;

    private static string Key(object? value) => value switch
    {
        LogLevel.Success => "SuccessBrush",
        LogLevel.Warning or IssueSeverity.Warning => "WarningBrush",
        LogLevel.Error or IssueSeverity.Error => "DangerBrush",
        LogLevel.Debug => "TextSecondaryBrush",
        IssueSeverity.Info => "InfoBrush",
        _ => "TextPrimaryBrush",
    };

    private static string ConsoleKey(object? value) => value switch
    {
        LogLevel.Success => "ConsoleSuccessBrush",
        LogLevel.Warning or IssueSeverity.Warning => "ConsoleWarningBrush",
        LogLevel.Error or IssueSeverity.Error => "ConsoleErrorBrush",
        LogLevel.Debug => "ConsoleMutedBrush",
        IssueSeverity.Info => "ConsoleInfoBrush",
        _ => "ConsoleTextBrush",
    };
}

/// <summary>Groupe de navigation → titre affiché dans la barre latérale.</summary>
public sealed class NavGroupTitleConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is NavGroup group ? NavGroupViewModel.TitleOf(group).ToUpper(culture) : value?.ToString() ?? string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Nombre → Visible si supérieur à zéro (<c>Invert</c> : Visible si zéro).</summary>
public sealed class CountToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var positive = value is int count && count > 0;
        if (ConverterHelpers.IsInvert(parameter))
        {
            positive = !positive;
        }

        return positive ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

internal static class ConverterHelpers
{
    public static bool IsInvert(object? parameter) =>
        parameter is string text && text.Equals("Invert", StringComparison.OrdinalIgnoreCase);

    public static bool HasValue(object? value) => value switch
    {
        null => false,
        string text => text.Length > 0,
        System.Collections.ICollection collection => collection.Count > 0,
        _ => true,
    };

    public static Brush FindBrush(string key) =>
        Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;
}
