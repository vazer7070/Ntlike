using System.Windows;
using System.Windows.Controls;

namespace Ntlike.Gui.Views.Linux.Install;

/// <summary>Range ses éléments sur une ligne, chacun avec une part de la largeur : <see cref="WeightProperty"/>.</summary>
public sealed class ProportionPanel : Panel
{
    /// <summary>Largeur gardée à chaque élément : son titre reste lisible.</summary>
    private const double MinimumWidth = 46;

    /// <summary>Part relative de la largeur.</summary>
    public static readonly DependencyProperty WeightProperty = DependencyProperty.RegisterAttached(
        "Weight", typeof(double), typeof(ProportionPanel), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static double GetWeight(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (double)element.GetValue(WeightProperty);
    }

    public static void SetWeight(DependencyObject element, double value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(WeightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = 0d;
        var width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        foreach (var (child, size) in Shares(width))
        {
            child.Measure(new Size(size, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var left = 0d;
        foreach (var (child, size) in Shares(finalSize.Width))
        {
            child.Arrange(new Rect(left, 0, size, finalSize.Height));
            left += size;
        }

        return finalSize;
    }

    private IEnumerable<(UIElement Child, double Size)> Shares(double width)
    {
        var children = InternalChildren.Cast<UIElement>().ToList();
        var total = Math.Max(children.Sum(GetWeight), 1);
        var least = Math.Min(MinimumWidth, width / Math.Max(children.Count, 1));
        var shared = width - (least * children.Count);
        return children.Select(c => (c, least + (shared * GetWeight(c) / total)));
    }
}
