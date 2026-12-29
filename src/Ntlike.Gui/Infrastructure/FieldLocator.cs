using System.Windows;
using System.Windows.Automation;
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
    /// <summary>Plus long, c'est une phrase et non un libellé.</summary>
    private const int MaxLabel = 80;

    /// <returns>Faux si aucun champ visible ne porte ce libellé.</returns>
    public static bool Show(FrameworkElement root, string label)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        root.UpdateLayout();
        if (Reveal(root, label, Same) || Open(root, label, Same, []))
        {
            return true;
        }

        // « Appliquer même session ouverte » : la page dit « Appliquer même si une session est ouverte ».
        return Words(label).Count > 1 && (Reveal(root, label, IsLonger) || Open(root, label, IsLonger, []));
    }

    /// <summary>Le contenu d'un onglet ou d'une section fermée n'existe qu'une fois montré : ils sont ouverts un à un.</summary>
    private static bool Open(FrameworkElement root, string label, Func<string?, string, bool> same, HashSet<DependencyObject> tried)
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
                if (Reveal(root, label, same) || Open(root, label, same, tried))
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
            if (Reveal(root, label, same) || Open(root, label, same, tried))
            {
                return true;
            }

            section.IsExpanded = false;
        }

        return false;
    }

    private static bool Reveal(FrameworkElement root, string label, Func<string?, string, bool> same)
    {
        var found = Descendants(root).OfType<FrameworkElement>().FirstOrDefault(e => e.IsVisible && IsLabel(e, label, same)) ?? FindInSection(root, label, same);
        if (found is null)
        {
            return false;
        }

        found.BringIntoView();
        if (found is not Control)
        {
            found.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }
        else if (!found.Focus())
        {
            found.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }

        // Le champ peut être sous son libellé.
        (Keyboard.FocusedElement as FrameworkElement)?.BringIntoView();
        return true;
    }

    /// <summary>« Disque : format » : le champ « Format » qui suit le titre « Disque ».</summary>
    private static FrameworkElement? FindInSection(FrameworkElement root, string label, Func<string?, string, bool> same)
    {
        if (label.Split(" : ", 2) is not [var section, var name])
        {
            return null;
        }

        var isInside = false;
        foreach (var element in Descendants(root).OfType<FrameworkElement>().Where(e => e.IsVisible))
        {
            if (isInside && IsLabel(element, name, same))
            {
                return element;
            }

            // L'en-tête d'un onglet ou d'une section fermés ne dit rien de ce qui est affiché.
            isInside |= element is TextBlock title && title.Text.Contains(section, StringComparison.CurrentCultureIgnoreCase)
                && Ancestor<TabItem>(title) is not { IsSelected: false } && Ancestor<Expander>(title) is not { IsExpanded: false };
        }

        return null;
    }

    private static T? Ancestor<T>(DependencyObject element)
        where T : DependencyObject
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is T found)
            {
                return found;
            }
        }

        return null;
    }

    private static bool IsLabel(FrameworkElement element, string label, Func<string?, string, bool> same) => element switch
    {
        TextBlock text => same(text.Text, label),
        CheckBox { Content: string text } => same(text, label),
        RadioButton { Content: string text } => same(text, label),
        Control and not Button => same(AutomationProperties.GetName(element), label),
        _ => false,
    };

    private static bool Same(string? text, string label) => text is not null && string.Equals(Plain(text), Plain(label), StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Le texte de la page a tous les mots du libellé, et quelques autres.</summary>
    private static bool IsLonger(string? text, string label)
    {
        if (text is null || text.Length > MaxLabel)
        {
            return false;
        }

        var words = Words(text);
        return Words(label).All(w => words.Contains(w, StringComparer.CurrentCultureIgnoreCase));
    }

    private static List<string> Words(string text) => text.Split([' ', ':', '\'', '’', ',', '(', ')', '.'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2).ToList();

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
