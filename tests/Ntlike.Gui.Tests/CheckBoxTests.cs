using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests;

/// <summary>Modèles de la case à cocher et du bouton radio.</summary>
public class CheckBoxTests
{
    [Theory]
    [InlineData("Box", 13)]
    [InlineData("Box", 16)]
    [InlineData("Box", 24)]
    [InlineData("Circle", 13)]
    [InlineData("Circle", 24)]
    public void GlyphIsCentredOnTheFirstLine(string glyph, double fontSize)
    {
        var (one, two) = WpfHost.Run(() => (Offset(glyph, fontSize, 1), Offset(glyph, fontSize, 2)));

        Assert.InRange(one, -1, 1);
        Assert.InRange(two, -1.5, 1.5);
    }

    /// <summary>Écart vertical entre le centre du glyphe et celui de la première ligne.</summary>
    private static double Offset(string glyph, double fontSize, int lines)
    {
        var text = new TextBlock { Text = string.Join('\n', Enumerable.Repeat("Texte", lines)) };
        ToggleButton button = glyph == "Box" ? new CheckBox() : new RadioButton();
        button.Content = text;
        button.FontSize = fontSize;
        var window = new Window { Content = button, Width = 300, Height = 200, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None };
        window.Show();
        try
        {
            window.UpdateLayout();
            var mark = (FrameworkElement)button.Template.FindName(glyph, button);
            var centre = mark.TranslatePoint(new Point(0, mark.ActualHeight / 2), button).Y;
            return centre - text.TranslatePoint(new Point(0, text.ActualHeight / lines / 2), button).Y;
        }
        finally
        {
            window.Close();
        }
    }
}
