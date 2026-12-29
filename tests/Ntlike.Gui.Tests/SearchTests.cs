using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ntlike.App.Services.Finish;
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
