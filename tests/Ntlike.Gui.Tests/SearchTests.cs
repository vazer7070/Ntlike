using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ntlike.App.Services.Finish;
using Ntlike.Core.Import;
using Ntlike.Core.Tests.Import;
using Ntlike.Gui.Infrastructure;
using Ntlike.Gui.Tests.Infrastructure;
using Xunit.Abstractions;

namespace Ntlike.Gui.Tests;

/// <summary>Recherche dans la vraie fenêtre : la page montre le champ trouvé.</summary>
public class SearchTests(ITestOutputHelper output)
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

    /// <summary>Les réglages d'un élément de liste ne se voient qu'une fois l'élément choisi : le preset rempli en a partout.</summary>
    [Fact]
    public void MostSettings_AreShown()
    {
        var scenario = new GuiScenario("recherche", static (host, dism) =>
        {
            host.Session.LoadPreset(PresetFiller.Full(), null);
            SampleImage.Mount(host, dism);
        });
        var (shown, lost) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(scenario, Size);
            var root = (FrameworkElement)session.Window.FindName("PageContent");
            var (found, missing) = (new List<string>(), new List<string>());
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
                    (FieldLocator.Show(root, setting.Label) ? found : missing).Add($"{page.Key} {setting.Path} « {setting.Label} »");
                }
            }

            return (found, missing);
        });

        output.WriteLine($"{shown.Count} montrés, {lost.Count} non trouvés :{Environment.NewLine}{string.Join(Environment.NewLine, lost)}");
        Assert.True(shown.Count > 3 * lost.Count, $"{shown.Count} montrés, {lost.Count} non trouvés.");
    }
}
