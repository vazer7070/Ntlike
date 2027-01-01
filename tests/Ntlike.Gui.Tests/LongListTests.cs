using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Remove;
using Ntlike.Core.Imaging;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests;

/// <summary>Longue liste : les lignes affichées sont réutilisées pendant le défilement, et ne doivent rien garder de la précédente.</summary>
public class LongListTests
{
    private const int Count = 1000;

    [Fact]
    public void TicksAndDetailsStayOnTheirRow_AfterScrollingAndFiltering()
    {
        var (atOpening, atEnd, afterScroll, filtered, afterFilter, removed) = WpfHost.Run(() =>
        {
            var image = GuiScenario.Get(GuiScenario.Image);
            using var session = new GuiSession(image with
            {
                Prepare = (host, dism) =>
                {
                    dism.Appx.AddRange(Enumerable.Range(0, Count).Select(i => new AppxPackageInfo
                    {
                        DisplayName = $"Atelier.Application{i:000}",
                        Version = "1.0.0.0",
                        Architecture = "neutral",
                        ResourceId = "~",
                        PackageName = $"Atelier.Application{i:000}_1.0.0.0_neutral_~_h8k2v0r9zq1mc",
                        Regions = "all",
                    }));
                    image.Prepare(host, dism);
                },
            }, new Size(1320, 860));
            var page = session.Host.Main.Pages.OfType<ComponentsViewModel>().Single();
            session.GoTo(page, 0);
            page.SearchText = "Atelier.Application";
            session.Wait(page);
            WpfHost.Pump(TimeSpan.FromMilliseconds(300));
            var grid = LayoutAudit.VisibleElements(session.Window).OfType<DataGrid>().First(g => g.Items.Count >= Count);
            Row(3).Tick();
            Row(7).Tick();
            Row(5).Open();
            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            var first = State();
            grid.ScrollIntoView(grid.Items[^1]);
            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            var last = State();
            grid.ScrollIntoView(grid.Items[0]);
            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            var back = State();
            page.SearchText = "Application99";
            WpfHost.Pump(TimeSpan.FromMilliseconds(400));
            var few = State();
            page.SearchText = "Atelier.Application";
            WpfHost.Pump(TimeSpan.FromMilliseconds(400));
            grid.ScrollIntoView(grid.Items[0]);
            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            return (first, last, back, few, State(), session.Host.Session.Preset.Components.RemoveAppx.Where(a => a.StartsWith("Atelier", StringComparison.Ordinal)).ToList());

            RowGestures Row(int index) => new((DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(index));

            // Lignes cochées, puis lignes ouvertes, telles que l'écran les montre.
            string State()
            {
                var rows = LayoutAudit.VisibleElements(grid).OfType<DataGridRow>().ToList();
                return "cochées : " + string.Join(", ", rows.Where(r => new RowGestures(r).Check.IsChecked == true).Select(r => ((ComponentRow)r.Item).Name))
                    + " ; ouvertes : " + string.Join(", ", rows.Where(r => new RowGestures(r).Chevron.IsChecked == true || r.DetailsVisibility == Visibility.Visible).Select(r => ((ComponentRow)r.Item).Name));
            }
        });

        Assert.Equal("cochées : Atelier.Application003, Atelier.Application007 ; ouvertes : Atelier.Application005", atOpening);
        Assert.Equal("cochées :  ; ouvertes : ", atEnd);
        Assert.Equal(atOpening, afterScroll);
        Assert.Equal("cochées :  ; ouvertes : ", filtered);
        Assert.Equal(atOpening, afterFilter);
        Assert.Equal(2, removed.Count);
    }

    /// <summary>Le journal ouvert montre chaque nouvelle ligne, qu'elles arrivent une par une ou ensemble.</summary>
    [Fact]
    public void TheOpenLogFollowsItsLastLine()
    {
        var (problems, shown) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get(GuiScenario.Log), new Size(1320, 860));
            var log = session.Host.Main.Log;
            var last = new List<string>();
            foreach (var count in new[] { 1, 1, 50, 1 })
            {
                for (var i = 0; i < count; i++)
                {
                    log.Info($"Ligne {log.Entries.Count}");
                }

                WpfHost.Pump(TimeSpan.FromMilliseconds(50));
                var list = LayoutAudit.VisibleElements(session.Window).OfType<ListBox>().Single(l => l.Name == "LogList");
                last.Add(LayoutAudit.VisibleElements(list).OfType<TextBlock>().Last().Text);
            }

            return (session.TakeProblems(), last);
        });

        Assert.Empty(problems);
        Assert.Equal(["Ligne 3", "Ligne 4", "Ligne 54", "Ligne 55"], shown);
    }

    /// <summary>Contrôles d'une ligne, actionnés comme par un clic.</summary>
    private sealed record RowGestures(DataGridRow Row)
    {
        public CheckBox Check => LayoutAudit.VisibleElements(Row).OfType<CheckBox>().First();

        public ToggleButton Chevron => LayoutAudit.VisibleElements(Row).OfType<ToggleButton>().First(t => AutomationProperties.GetName(t) == "Détail");

        public void Tick() => Click(Check);

        public void Open() => Click(Chevron);

        private static void Click(ToggleButton button) =>
            ((System.Windows.Automation.Provider.IToggleProvider)System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(button)
                .GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle)).Toggle();
    }
}
