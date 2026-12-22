using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Serialization;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests;

public class TemporaryBrowsingTests
{
    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    private static void Pump(int ms = 60) => WpfHost.Pump(TimeSpan.FromMilliseconds(ms));

    [Theory]
    [InlineData("integration")]
    [InlineData("integration-manuel")]
    [InlineData("image")]
    [InlineData("vide")]
    public void BrowsingNeverChangesThePreset(string scenario)
    {
        var problems = WpfHost.Run(() =>
        {
            var found = new List<string>();
            using var session = new GuiSession(GuiScenario.Get(scenario), new Size(1320, 860));
            var main = session.Host.Main;
            var before = NtlikeJson.Serialize(session.Host.Session.Preset);
            var dirty = session.Host.Session.IsDirty;
            void Check(string where)
            {
                var after = NtlikeJson.Serialize(session.Host.Session.Preset);
                if (after != before || session.Host.Session.IsDirty != dirty)
                {
                    var a = before.Split('\n');
                    var b = after.Split('\n');
                    var at = Enumerable.Range(0, Math.Min(a.Length, b.Length)).FirstOrDefault(i => a[i] != b[i], -1);
                    found.Add($"{where} : dirty={session.Host.Session.IsDirty} {(at >= 0 ? a[at].Trim() + " -> " + b[at].Trim() : "")}");
                    before = after;
                    dirty = session.Host.Session.IsDirty;
                }
            }

            foreach (var page in main.Pages.Where(p => p is UpdatesViewModel or DriversViewModel or FeaturesViewModel or AdditionsViewModel).ToList())
            {
                main.SelectedPage = page;
                Pump(250);
                Check(page.GetType().Name + " ouverture");
                var window = Application.Current.Windows.OfType<MainWindow>().Last(w => w.IsVisible);
                var tabs = Find<TabControl>(window).First(t => t.IsVisible);
                for (var t = 0; t < tabs.Items.Count; t++)
                {
                    tabs.SelectedIndex = t;
                    Pump(200);
                    Check($"{page.GetType().Name} onglet {t + 1}");
                    foreach (var grid in Find<DataGrid>(window).Where(g => g.IsVisible && g.Items.Count > 0).ToList())
                    {
                        var order = Enumerable.Range(0, Math.Min(grid.Items.Count, 8)).ToList();
                        foreach (var i in order.Concat(order.AsEnumerable().Reverse()))
                        {
                            grid.SelectedIndex = i;
                            Pump();
                            Check($"{page.GetType().Name} onglet {t + 1} ligne {i + 1} ({grid.SelectedItem?.GetType().Name})");
                        }
                    }

                    foreach (var combo in Find<ComboBox>(window).Where(c => c.IsVisible && c.IsEnabled).ToList())
                    {
                        combo.IsDropDownOpen = true;
                        Pump();
                        combo.IsDropDownOpen = false;
                        Pump();
                        Check($"{page.GetType().Name} onglet {t + 1} liste");
                    }
                }
            }

            found.AddRange(session.TakeExceptions());
            return found;
        });

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }
}
