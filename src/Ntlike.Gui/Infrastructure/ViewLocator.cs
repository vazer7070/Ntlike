using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Controls;

namespace Ntlike.Gui.Infrastructure;

/// <summary>
/// Trouve la vue d'un ViewModel par convention de nommage :
/// <c>Ntlike.App.ViewModels.Pages.SourceViewModel</c> → <c>Ntlike.Gui.Views.SourceView</c>
/// (et plus généralement <c>…ViewModels[.Sous].XxxViewModel</c> → <c>Ntlike.Gui.Views[.Sous].XxxView</c>).
/// Le contenu est créé par <see cref="ContentPresenter"/> ; son DataContext est le ViewModel.
/// </summary>
public sealed class ViewLocator : DataTemplateSelector
{
    private static readonly ConcurrentDictionary<Type, DataTemplate> Cache = new();

    public override DataTemplate? SelectTemplate(object? item, DependencyObject container) =>
        item is null ? null : Cache.GetOrAdd(item.GetType(), CreateTemplate);

    /// <summary>Nom complet de la vue attendue pour un type de ViewModel.</summary>
    public static string? ViewTypeNameFor(Type viewModelType)
    {
        var fullName = viewModelType.FullName;
        if (fullName is null || !fullName.EndsWith("ViewModel", StringComparison.Ordinal))
        {
            return null;
        }

        const string marker = ".ViewModels.";
        var markerIndex = fullName.IndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return null;
        }

        var relative = fullName[(markerIndex + marker.Length)..];
        relative = relative[..^"ViewModel".Length] + "View";
        if (relative.StartsWith("Pages.", StringComparison.Ordinal))
        {
            relative = relative["Pages.".Length..];
        }

        return "Ntlike.Gui.Views." + relative;
    }

    public static Type? FindViewType(Type viewModelType)
    {
        var name = ViewTypeNameFor(viewModelType);
        return name is null ? null : typeof(ViewLocator).Assembly.GetType(name, throwOnError: false);
    }

    private static DataTemplate CreateTemplate(Type viewModelType)
    {
        var viewType = FindViewType(viewModelType);
        FrameworkElementFactory factory;
        if (viewType is not null && typeof(FrameworkElement).IsAssignableFrom(viewType))
        {
            factory = new FrameworkElementFactory(viewType);
        }
        else
        {
            factory = new FrameworkElementFactory(typeof(TextBlock));
            factory.SetValue(TextBlock.TextProperty, $"Vue introuvable pour {viewModelType.Name} (attendue : {ViewTypeNameFor(viewModelType) ?? "?"}).");
            factory.SetValue(FrameworkElement.MarginProperty, new Thickness(24));
        }

        var template = new DataTemplate(viewModelType) { VisualTree = factory };
        template.Seal();
        return template;
    }
}
