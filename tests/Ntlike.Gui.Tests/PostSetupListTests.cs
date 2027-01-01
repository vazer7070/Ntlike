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

    [Fact]
    public void SearchedItemsAreEditedTogether()
    {
        var (title, selected, visible, enabled, choices) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get("postinstallation"), new Size(1320, 860));
            var page = session.Host.Main.Pages.OfType<SoftwareViewModel>().Single();
            session.Host.Main.SelectedPage = page;
            WpfHost.Pump(TimeSpan.FromMilliseconds(200));
            var window = Application.Current.Windows.OfType<Window>().Last();
            var rows = Find<ListBox>(Find<StagedListView>(window)!)!;

            page.List.Search = "e";
            var shown = page.List.Items.Count(i => i.IsMatch);
            page.List.Search = "exe";
            rows.SelectAll();
            WpfHost.Pump(TimeSpan.FromMilliseconds(100));
            var one = page.List.Selection.Count;
            page.List.Search = string.Empty;
            rows.SelectAll();
            WpfHost.Pump(TimeSpan.FromMilliseconds(100));
            var batch = Assert.IsType<BatchEditViewModel>(page.List.Detail);
            var box = Find<BatchEditView>(window);
            Assert.NotNull(box);

            // Le parcours ne choisit qu'une ligne : les contrôles de la saisie groupée sont actionnés ici.
            var audit = new ChoiceAudit();
            audit.TryAll(box, "Software", "saisie groupée");
            batch.Enabled = false;
            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            return (batch.Title, one, shown, page.List.Items.Count(i => i.Enabled), audit);
        });

        Assert.Equal("5 éléments", title);
        Assert.Equal(1, selected);
        Assert.True(visible > 1);
        Assert.Equal(0, enabled);
        Assert.Empty(choices.Problems);
        Assert.Equal((1, 2), (choices.Kinds[nameof(ComboBox)], choices.Kinds[nameof(CheckBox)]));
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
