using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using Ntlike.Gui.Infrastructure;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests;

/// <summary>Nombres et dates des liaisons, en français quelle que soit la langue de Windows.</summary>
public class FrenchBindingsTests
{
    [Fact]
    public void BindingsWriteFrenchNumbers()
    {
        var (block, run, size) = WpfHost.Run(() =>
        {
            var text = new TextBlock { DataContext = 1234.5 };
            text.SetBinding(TextBlock.TextProperty, new Binding { StringFormat = "{0:0.0}" });
            var part = new Run { DataContext = 1234.5 };
            part.SetBinding(Run.TextProperty, new Binding { StringFormat = "{0:0.0}", Mode = BindingMode.OneWay });
            return (text.Text, part.Text, BytesToSizeConverter.Format(8_493_466));
        });

        Assert.Equal(("1234,5", "1234,5", "8,1 Mo"), (block, run, size));
    }
}
