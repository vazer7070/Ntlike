using System.Windows;
using System.Windows.Controls;

namespace Ntlike.Gui.Views.Integrate;

/// <summary>
/// Empile ses enfants dans une page qui défile. L'enfant marqué <c>FillPanel.Fill="True"</c> (la liste) occupe le reste de la
/// zone visible, sans descendre sous son <c>MinHeight</c> : c'est alors la page qui défile, et rien n'est coupé.
/// </summary>
/// <remarks>
/// Une grille ne sait pas le faire dans un <see cref="ScrollViewer"/>, qui propose une hauteur infinie : la liste y perdrait sa
/// hauteur bornée, donc sa virtualisation.
/// <code>
/// &lt;ScrollViewer x:Name="Scroll"&gt;
///   &lt;integrate:FillPanel ViewportHeight="{Binding ViewportHeight, ElementName=Scroll}"&gt;
/// </code>
/// </remarks>
public sealed class FillPanel : Panel
{
    public static readonly DependencyProperty ViewportHeightProperty =
        DependencyProperty.Register(
            nameof(ViewportHeight),
            typeof(double),
            typeof(FillPanel),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty FillProperty =
        DependencyProperty.RegisterAttached(
            "Fill",
            typeof(bool),
            typeof(FillPanel),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    /// <summary>Hauteur visible du conteneur qui défile.</summary>
    public double ViewportHeight
    {
        get => (double)GetValue(ViewportHeightProperty);
        set => SetValue(ViewportHeightProperty, value);
    }

    public static bool GetFill(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(FillProperty);
    }

    public static void SetFill(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(FillProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = 0d;
        var height = 0d;
        foreach (UIElement child in InternalChildren)
        {
            if (!IsFilling(child))
            {
                Measure(child, double.PositiveInfinity);
            }
        }

        var remaining = ViewportHeight - height;
        foreach (UIElement child in InternalChildren)
        {
            if (IsFilling(child))
            {
                var minimum = child is FrameworkElement element ? element.MinHeight + element.Margin.Top + element.Margin.Bottom : 0;
                Measure(child, Math.Max(minimum, remaining));
            }
        }

        // La liste reçoit toute la hauteur restante, même si elle demande moins.
        return new Size(width, Math.Max(height, ViewportHeight));

        void Measure(UIElement child, double availableHeight)
        {
            child.Measure(new Size(availableSize.Width, availableHeight));
            width = Math.Max(width, child.DesiredSize.Width);
            height += child.DesiredSize.Height;
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var fixedHeight = InternalChildren.Cast<UIElement>().Where(c => !IsFilling(c)).Sum(c => c.DesiredSize.Height);
        var top = 0d;
        foreach (UIElement child in InternalChildren)
        {
            var height = IsFilling(child) ? Math.Max(child.DesiredSize.Height, finalSize.Height - fixedHeight) : child.DesiredSize.Height;
            child.Arrange(new Rect(0, top, finalSize.Width, height));
            top += height;
        }

        return finalSize;
    }

    /// <summary>Une liste masquée ne réserve pas de place : les enfants suivants remontent.</summary>
    private static bool IsFilling(UIElement child) => GetFill(child) && child.Visibility != Visibility.Collapsed;
}
