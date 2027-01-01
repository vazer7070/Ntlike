using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ntlike.App.Services.Finish;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Import;
using Ntlike.Gui.Infrastructure;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests;

/// <summary>Recherche dans la vraie fenêtre : la page montre le champ trouvé.</summary>
public class SearchTests
{
    private static readonly Size Size = new(1320, 860);

    [Fact]
    public void AFoundSetting_HasTheFocus()
    {
        var (expected, page, focused) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get(GuiScenario.Empty), Size);
            var search = session.Host.Main.Search;
            search.Text = "organisation";
            while (!search.Searching.IsCompleted)
            {
                WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            }

            var name = search.Selected?.PageTypeName;
            search.OpenCommand.Execute(null);
            WpfHost.Pump(TimeSpan.FromMilliseconds(300));
            return (name, session.Host.Main.SelectedPage?.GetType().Name, FocusManager.GetFocusedElement(session.Window));
        });

        Assert.Equal(expected, page);
        Assert.IsType<TextBox>(focused);
    }

    /// <summary>Le champ de recherche se conduit au clavier, et un résultat s'ouvre d'un clic.</summary>
    [Fact]
    public void TheResultsFollowTheKeysAndTheClick()
    {
        var (ranks, isClosed, byKey, byClick) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get(GuiScenario.Empty), Size);
            var search = session.Host.Main.Search;
            var box = WindowWalk.FieldsOf(session.Window).Single(b => b.Name == "SearchBox");
            Find();
            var moves = new List<int> { Rank() };
            foreach (var key in new[] { Key.Down, Key.Down, Key.Up })
            {
                KeyAudit.Play(box, key, ModifierKeys.None);
                moves.Add(Rank());
            }

            KeyAudit.Play(box, Key.Escape, ModifierKeys.None);
            WpfHost.Pump(TimeSpan.FromMilliseconds(20));
            var closed = !search.IsOpen;

            Find();
            KeyAudit.Play(box, Key.Down, ModifierKeys.None);
            var opened = Opened(() => KeyAudit.Play(box, Key.Enter, ModifierKeys.None));

            Find();
            search.Selected = search.Results.Last(r => r.PageTypeName != session.Host.Main.SelectedPage?.GetType().Name);
            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            var list = LayoutAudit.VisibleElements(session.Window).OfType<ListBox>().Single(l => l.Name == "SearchList");
            var row = LayoutAudit.VisibleElements(list.ItemContainerGenerator.ContainerFromItem(search.Selected)).OfType<TextBlock>().First();

            // L'appui fermerait les résultats : la vraie souris, elle, est ailleurs. C'est au relâchement que la page s'ouvre.
            return (moves, closed, opened, Opened(() => row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent })));

            int Rank() => search.Selected is { } selected ? search.Results.ToList().IndexOf(selected) : -1;

            void Find()
            {
                WindowWalk.Type(box, "nom");
                WpfHost.PumpWhile(() => !search.Searching.IsCompleted || search.Results.Count < 3, TimeSpan.FromSeconds(5));
                WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            }

            (string? Expected, string? Shown) Opened(Action open)
            {
                var expected = search.Selected?.PageTypeName;
                open();
                WpfHost.Pump(TimeSpan.FromMilliseconds(100));
                return (expected, session.Host.Main.SelectedPage?.GetType().Name);
            }
        });

        Assert.Equal([0, 1, 2, 1], ranks);
        Assert.True(isClosed, "Échap laisse les résultats ouverts.");
        Assert.Equal(byKey.Expected, byKey.Shown);
        Assert.NotNull(byClick.Expected);
        Assert.Equal(byClick.Expected, byClick.Shown);
    }

    /// <summary>Espace coche les deux paquets choisis dans les résultats, puis les décoche.</summary>
    [Fact]
    public void SpaceTicksTheChosenPackages()
    {
        var (shown, ticked, cleared) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get("recherche-ouverte"), Size);
            var page = session.Host.Main.Pages.OfType<LinuxPackagesViewModel>().Single();
            session.Host.Main.SelectedPage = page;
            var search = page.Additions.Search;
            WpfHost.PumpWhile(() => !search.IsOpen || search.Source.IsReading, TimeSpan.FromSeconds(10));
            search.SearchText = "libexemple";
            WpfHost.PumpWhile(() => search.Rows.Count < 100, TimeSpan.FromSeconds(10));
            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            var list = LayoutAudit.VisibleElements(session.Window).OfType<DataGrid>().Single(g => ReferenceEquals(g.ItemsSource, search.Rows));
            var rows = search.Rows.Skip(3).Take(2).ToList();
            rows.ForEach(r => list.SelectedItems.Add(r));
            return (search.Rows.Count, Press(), Press());

            List<bool> Press()
            {
                KeyAudit.Play(list, Key.Space, ModifierKeys.None);
                WpfHost.Pump(TimeSpan.FromMilliseconds(20));
                return rows.ConvertAll(r => r.IsChecked);
            }
        });

        Assert.True(shown >= 100, $"{shown} paquets");
        Assert.Equal([true, true], ticked);
        Assert.Equal([false, false], cleared);
    }

    /// <summary>
    /// Les réglages d'un élément de liste ne se voient qu'une fois l'élément choisi, et d'autres selon un choix : le preset rempli n'en
    /// montre qu'un cas.
    /// </summary>
    [Fact]
    public void MostSettings_AreShown()
    {
        var (all, shown) = (new HashSet<string>(), new HashSet<string>());
        foreach (var system in Enum.GetValues<PresetSystem>())
        {
            var scenario = new GuiScenario("recherche", (host, dism) =>
            {
                var preset = PresetFiller.Full();
                preset.System = system;
                host.Session.LoadPreset(preset, null);
                if (system == PresetSystem.Windows)
                {
                    SampleImage.Mount(host, dism);
                }
            });
            WpfHost.Run(() =>
            {
                using var session = new GuiSession(scenario, Size);
                var root = (FrameworkElement)session.Window.FindName("PageContent");
                foreach (var page in PresetNames.Settings.GroupBy(s => IssuePages.FromPath(s.Path)?.PageTypeName).Where(g => g.Key is not null))
                {
                    if (session.Host.Main.VisiblePages.FirstOrDefault(p => p.GetType().Name == page.Key) is not { } viewModel)
                    {
                        continue;
                    }

                    session.Host.Main.SelectedPage = viewModel;
                    WpfHost.Pump(TimeSpan.FromMilliseconds(200));
                    foreach (var setting in page)
                    {
                        var name = $"{page.Key} {setting.Path} « {setting.Label} »";
                        all.Add(name);
                        if (FieldLocator.Show(root, setting.Label))
                        {
                            shown.Add(name);
                        }
                    }
                }

                return true;
            });
        }

        // 987 sur 1 221 mesurés ; les autres ouvrent leur page.
        Assert.True(shown.Count * 100 > all.Count * 78, $"{shown.Count} montrés sur {all.Count}.{Environment.NewLine}{string.Join(Environment.NewLine, all.Except(shown))}");
    }
}
