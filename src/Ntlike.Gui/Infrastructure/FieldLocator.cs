using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Ntlike.Gui.Infrastructure;

/// <summary>
/// Trouve un champ d'une page d'après son libellé, ouvre l'onglet et la section où il est, le fait défiler et lui donne le focus. Une
/// page n'a rien à déclarer.
/// </summary>
public static class FieldLocator
{
    /// <returns>Faux si aucun champ visible ne porte ce libellé.</returns>
    public static bool Show(FrameworkElement root, string label)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        root.UpdateLayout();
        return Reveal(root, label) || Open(root, label, []);
    }

    /// <summary>Le contenu d'un onglet ou d'une section fermée n'existe qu'une fois montré : ils sont ouverts un à un.</summary>
    private static bool Open(FrameworkElement root, string label, HashSet<DependencyObject> tried)
    {
        foreach (var tabs in Descendants(root).OfType<TabControl>().Where(t => t.IsVisible && tried.Add(t)).ToList())
        {
            var selected = tabs.SelectedIndex;
            for (var i = 0; i < tabs.Items.Count; i++)
            {
                if (tabs.ItemContainerGenerator.ContainerFromIndex(i) is not TabItem { IsVisible: true, IsEnabled: true })
                {
                    continue;
                }

                tabs.SelectedIndex = i;
                root.UpdateLayout();
                if (Reveal(root, label) || Open(root, label, tried))
                {
                    return true;
                }
            }

            tabs.SelectedIndex = selected;
            root.UpdateLayout();
        }

        foreach (var section in Descendants(root).OfType<Expander>().Where(e => e is { IsVisible: true, IsExpanded: false } && tried.Add(e)).ToList())
        {
            section.IsExpanded = true;
            root.UpdateLayout();
            if (Reveal(root, label) || Open(root, label, tried))
            {
                return true;
            }

            section.IsExpanded = false;
        }

        return false;
    }

    private static bool Reveal(FrameworkElement root, string label)
    {
        var found = Descendants(root).OfType<FrameworkElement>().FirstOrDefault(e => e.IsVisible && IsLabel(e, label));
        if (found is null)
        {
            return false;
        }

        found.BringIntoView();
        if (found is ButtonBase { IsEnabled: true })
        {
            found.Focus();
        }
        else
        {
            found.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }

        // Le champ peut être sous son libellé.
        (Keyboard.FocusedElement as FrameworkElement)?.BringIntoView();
        return true;
    }

    private static bool IsLabel(FrameworkElement element, string label) => element switch
    {
        TextBlock text => Same(text.Text, label),
        CheckBox { Content: string text } => Same(text, label),
        RadioButton { Content: string text } => Same(text, label),
        _ => false,
    };

    private static bool Same(string? text, string label) => text is not null && string.Equals(Plain(text), Plain(label), StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Sans unité ni ponctuation finale : « Mémoire (Mo) », « Délai : ».</summary>
    private static string Plain(string text)
    {
        var end = text.EndsWith(')') ? text.LastIndexOf(" (", StringComparison.Ordinal) : -1;
        return (end > 0 ? text[..end] : text).TrimEnd(' ', ':', '\u00A0');
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var inner in Descendants(child))
            {
                yield return inner;
            }
        }
    }
}
