using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Ntlike.Gui.Infrastructure;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests;

/// <summary>Un mot de passe tapé arrive au programme, quelle que soit la valeur liée au départ.</summary>
public class PasswordBoxTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ancien")]
    public void ATypedPasswordIsWritten(string? initial)
    {
        var (shown, written) = WpfHost.Run(() =>
        {
            var source = new ContentControl { Tag = initial };
            var box = new PasswordBox();
            box.SetBinding(PasswordBoxAssistant.BoundPasswordProperty, new Binding(nameof(FrameworkElement.Tag))
            {
                Source = source,
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
            });
            var before = box.Password;
            box.Password = "nouveau";
            return (before, source.Tag as string);
        });

        Assert.Equal(initial ?? string.Empty, shown);
        Assert.Equal("nouveau", written);
    }
}
