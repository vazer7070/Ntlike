using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Gui.Views.PostSetup;

namespace Ntlike.Gui.Tests;

/// <summary>Glisser dans la liste ordonnée des logiciels, avec de vraies lignes.</summary>
public class PostSetupListTests
{
    [Fact]
    public void DraggingMovesTheItemAcrossPhases()
    {
        var (down, phase, up, selected) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get("postinstallation"), new Size(1320, 860));
            var page = session.Host.Main.Pages.OfType<SoftwareViewModel>().Single();
            session.Host.Main.SelectedPage = page;
            WpfHost.Pump(TimeSpan.FromMilliseconds(200));
            var view = Find<StagedListView>(Application.Current.Windows.OfType<Window>().Last())!;
            var item = page.List.Items[0];
            page.List.Selected = item;

            // Sous la dernière ligne : l'élément devient le dernier de la dernière phase.
            view.DragTo(item, view.ActualHeight);
            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            var names = Names(page);
            var movedTo = ((SoftwareItem)item.Model).Phase;
            view.DragTo(item, 0);
            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            return (names, movedTo, Names(page), page.List.Selected == item);
        });

        Assert.Equal("ERP Contoso", down[^1]);
        Assert.Equal(PostSetupPhase.FirstLogon, phase);
        Assert.Equal("ERP Contoso", up[0]);
        Assert.True(selected);
    }

    private static string[] Names(SoftwareViewModel page) => page.List.Items.Select(i => i.Name).ToArray();

    private static T? Find<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if ((child as T ?? Find<T>(child)) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
