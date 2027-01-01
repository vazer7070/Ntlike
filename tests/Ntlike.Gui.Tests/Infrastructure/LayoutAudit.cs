using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>
/// Repère les textes et les contrôles coupés ou inaccessibles, défauts que WPF ne signale jamais. Un élément que l'utilisateur
/// peut atteindre en faisant défiler son conteneur n'est pas un défaut.
/// </summary>
internal static class LayoutAudit
{
    private const double Tolerance = 1.0;

    /// <summary>Problèmes de mise en page des éléments visibles de <paramref name="root"/>.</summary>
    public static IReadOnlyList<string> Inspect(FrameworkElement root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var problems = new List<string>();
        Visit(root);
        return problems.Distinct(StringComparer.Ordinal).ToList();

        void Visit(DependencyObject node)
        {
            if (node is UIElement { IsVisible: false })
            {
                return;
            }

            if (node is FrameworkElement element && IsInteresting(element) && FindCut(element, root) is { } problem)
            {
                // Le contenu d'un contrôle coupé l'est aussi : un seul signalement suffit.
                problems.Add(problem);
                return;
            }

            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                Visit(VisualTreeHelper.GetChild(node, i));
            }
        }
    }

    /// <summary>Descendants visuels affichés, l'élément lui-même compris.</summary>
    public static IEnumerable<FrameworkElement> VisibleElements(DependencyObject root)
    {
        // Une pile plutôt qu'un appel par niveau : les parcours de la fenêtre lisent cet arbre des dizaines de milliers de fois.
        var waiting = new Stack<DependencyObject>();
        waiting.Push(root);
        while (waiting.TryPop(out var node))
        {
            if (node is UIElement { IsVisible: false })
            {
                continue;
            }

            if (node is FrameworkElement element)
            {
                yield return element;
            }

            for (var i = VisualTreeHelper.GetChildrenCount(node) - 1; i >= 0; i--)
            {
                waiting.Push(VisualTreeHelper.GetChild(node, i));
            }
        }
    }

    private static bool IsInteresting(FrameworkElement element) => element switch
    {
        // Une cellule de tableau étroite est recadrée par sa colonne, que l'utilisateur peut élargir.
        _ when FindAncestor<DataGridCell>(element) is not null || FindAncestor<DataGridColumnHeader>(element) is not null => false,
        TextBlock text => text.TextTrimming == TextTrimming.None && !string.IsNullOrWhiteSpace(text.Text),
        // Fin d'une ligne de titres, sans contenu : WPF la laisse dépasser quand une barre de défilement réduit le tableau.
        DataGridColumnHeader { Name: "PART_FillerColumnHeader" } => false,
        ScrollBar or Thumb or RepeatButton => false,
        ButtonBase or TextBoxBase or PasswordBox or Selector => true,
        _ => false,
    };

    /// <summary>Remonte les ancêtres en vérifiant que chacun montre l'élément en entier.</summary>
    private static string? FindCut(FrameworkElement element, FrameworkElement root)
    {
        var bounds = new Rect(element.RenderSize);
        if (LayoutInformation.GetLayoutClip(element) is { } ownClip && !Contains(ownClip.Bounds, bounds))
        {
            return Report(element, bounds, ownClip.Bounds, element);
        }

        Visual current = element;
        while (current != root && VisualTreeHelper.GetParent(current) is Visual parent)
        {
            bounds = current.TransformToAncestor(parent).TransformBounds(bounds);
            if (parent is ScrollContentPresenter { TemplatedParent: ScrollViewer scroll } viewport)
            {
                bounds = ClampScrollable(bounds, viewport.RenderSize, scroll);
                if (!Contains(new Rect(viewport.RenderSize), bounds))
                {
                    return Report(element, bounds, new Rect(viewport.RenderSize), viewport);
                }
            }
            else if (parent is FrameworkElement container
                && LayoutInformation.GetLayoutClip(container) is { } clip
                && !Contains(clip.Bounds, bounds))
            {
                return Report(element, bounds, clip.Bounds, container);
            }

            current = parent;
        }

        var window = new Rect(root.RenderSize);
        return Contains(window, bounds) ? null : Report(element, bounds, window, root);
    }

    /// <summary>Dans les directions où le conteneur défile, seule la partie visible du conteneur compte pour la suite.</summary>
    private static Rect ClampScrollable(Rect bounds, Size viewport, ScrollViewer scroll)
    {
        if (scroll.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled)
        {
            bounds = new Rect(0, bounds.Y, Math.Min(bounds.Width, viewport.Width), bounds.Height);
        }

        return scroll.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled
            ? new Rect(bounds.X, 0, bounds.Width, Math.Min(bounds.Height, viewport.Height))
            : bounds;
    }

    private static bool Contains(Rect outer, Rect inner) =>
        !outer.IsEmpty
        && inner.Left >= outer.Left - Tolerance
        && inner.Top >= outer.Top - Tolerance
        && inner.Right <= outer.Right + Tolerance
        && inner.Bottom <= outer.Bottom + Tolerance;

    private static T? FindAncestor<T>(DependencyObject element)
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

    private static string Report(FrameworkElement element, Rect bounds, Rect visible, FrameworkElement container)
    {
        var shown = Rect.Intersect(bounds, visible);
        var size = shown.IsEmpty ? "invisible" : $"{shown.Width:0} × {shown.Height:0} visible sur {bounds.Width:0} × {bounds.Height:0}";
        var origin = container == element ? "par la place disponible" : $"par {Name(container)}";
        return $"{Name(element)} « {Shorten(Text(element))} » coupé {origin} ({size})";
    }

    private static string Name(FrameworkElement element) =>
        element.Name.Length > 0 ? $"{element.GetType().Name} {element.Name}" : element.GetType().Name;

    private static string? Text(FrameworkElement element) => element switch
    {
        TextBlock block => block.Text,
        ContentControl { Content: string content } => content,
        _ => VisibleElements(element).OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => t.Length > 0),
    };

    private static string Shorten(string? text) =>
        text is null ? string.Empty : text.Length <= 60 ? text : text[..60] + "…";
}
