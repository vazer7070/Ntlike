using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Gui.Views.Unattend;

namespace Ntlike.Gui.Tests;

/// <summary>Listes déroulantes.</summary>
public class ComboBoxTests
{
    /// <summary>WPF change le choix d'une liste fermée quand la molette tourne et qu'elle a le focus, ce qui arrive après chaque choix.</summary>
    [Fact]
    public void WheelScrollsThePageAndKeepsTheChoice()
    {
        var (focused, choice, offset) = WpfHost.Run(() =>
        {
            var combo = new ComboBox { ItemsSource = new[] { "un", "deux", "trois" }, SelectedIndex = 1 };
            var page = new ScrollViewer { Content = new StackPanel { Children = { combo, new Border { Height = 2000 } } } };
            var window = new Window { Content = page, Width = 300, Height = 200, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
            window.Show();
            try
            {
                Keyboard.Focus(combo);

                // La page se place d'abord sur l'élément qui reçoit le focus.
                WpfHost.Pump(TimeSpan.FromMilliseconds(100));
                var hasFocus = combo.IsKeyboardFocusWithin;
                var preview = Wheel(UIElement.PreviewMouseWheelEvent);
                combo.RaiseEvent(preview);
                if (!preview.Handled)
                {
                    combo.RaiseEvent(Wheel(UIElement.MouseWheelEvent));
                }

                WpfHost.Pump(TimeSpan.FromMilliseconds(100));
                return (hasFocus, combo.SelectedIndex, page.VerticalOffset);
            }
            finally
            {
                window.Close();
            }
        });

        Assert.True(focused, "La liste n'a pas le focus.");
        Assert.Equal(1, choice);
        Assert.True(offset > 0, "La page n'a pas défilé.");

        static MouseWheelEventArgs Wheel(RoutedEvent routed) => new(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = routed };
    }

    /// <summary>Une liste modifiable vide son champ quand ses valeurs changent.</summary>
    [Fact]
    public void ChangedValuesKeepTheText()
    {
        var (before, written, shown, count) = WpfHost.Run(() =>
        {
            string? value = "bepo";
            var field = new SuggestedFieldViewModel(new TextFieldViewModel("Variante", () => value, TextFieldViewModel.Free(v => value = v), () => { }), [new("bepo", "Bépo"), new("oss", "Étendu")], _ => null);
            var view = new SuggestedFieldView { DataContext = field };
            var window = new Window { Content = view, Width = 300, Height = 200, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
            window.Show();
            try
            {
                WpfHost.Pump(TimeSpan.FromMilliseconds(100));
                var combo = LayoutAudit.VisibleElements(window).OfType<ComboBox>().Single();
                var text = combo.Text;
                field.Offer([new("fr", "Romand")]);
                WpfHost.Pump(TimeSpan.FromMilliseconds(100));
                return (text, value, combo.Text, combo.Items.Count);
            }
            finally
            {
                window.Close();
            }
        });

        Assert.Equal(("bepo", "bepo", "bepo", 1), (before, written, shown, count));
    }
}
