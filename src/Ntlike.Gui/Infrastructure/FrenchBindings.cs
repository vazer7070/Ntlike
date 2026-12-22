using System.Windows;
using System.Windows.Documents;
using System.Windows.Markup;
using Ntlike.Core.Utilities;

namespace Ntlike.Gui.Infrastructure;

/// <summary>Nombres et dates des liaisons en français : WPF les écrit sinon en anglais (<c>en-US</c>), quelle que soit la langue de Windows.</summary>
public static class FrenchBindings
{
    private static bool _applied;

    /// <summary>À appeler une fois, avant le premier contrôle.</summary>
    public static void Apply()
    {
        if (_applied)
        {
            return;
        }

        _applied = true;
        var language = XmlLanguage.GetLanguage(FrenchFormat.Culture.IetfLanguageTag);
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(language));
        FrameworkContentElement.LanguageProperty.OverrideMetadata(typeof(TextElement), new FrameworkPropertyMetadata(language));
    }
}
