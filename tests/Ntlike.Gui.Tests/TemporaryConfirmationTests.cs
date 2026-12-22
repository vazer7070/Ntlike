using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests;

public class TemporaryConfirmationTests
{
    private static readonly MethodInfo Click = typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    private static void Pump() => WpfHost.Pump(TimeSpan.FromMilliseconds(150));

    private static T Open<T>(GuiSession session, int tab) where T : PageViewModel
    {
        var page = session.Host.Main.Pages.OfType<T>().Single();
        session.Host.Main.SelectedPage = page;
        Pump();
        Find<TabControl>(Application.Current.Windows[^1]).First().SelectedIndex = tab;
        Pump();
        return page;
    }

    private static CheckBox Box(string content) => Find<CheckBox>(Application.Current.Windows[^1]).Single(c => c.IsVisible && c.Content is string text && text.Contains(content, StringComparison.Ordinal));

    [Theory]
    [InlineData("reset")]
    [InlineData("unsigned")]
    [InlineData("payload")]
    public void CheckBoxReturnsWhenRefused(string which)
    {
        var (afterRefusal, afterAcceptance, model) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get(GuiScenario.Empty), new Size(1320, 860));
            CheckBox box;
            Func<bool> read;
            if (which == "reset")
            {
                var page = Open<UpdatesViewModel>(session, 2);
                page.StartComponentCleanup = true;
                Pump();
                box = Box("/ResetBase");
                read = () => page.ResetBase;
            }
            else if (which == "unsigned")
            {
                var page = Open<DriversViewModel>(session, 2);
                box = Box("/ForceUnsigned");
                read = () => page.ForceUnsigned;
            }
            else
            {
                var page = Open<FeaturesViewModel>(session, 1);
                box = Box("/Remove");
                read = () => page.RemoveFeaturePayload;
            }

            session.Host.Dialogs.ConfirmAnswer = false;
            Click.Invoke(box, null);
            Pump();
            var refused = (box.IsChecked, read(), session.Host.Dialogs.Messages.Count(m => m.Kind == "confirm"));
            session.Host.Dialogs.ConfirmAnswer = true;
            Click.Invoke(box, null);
            Pump();
            return (refused, (box.IsChecked, read()), session.Host.Dialogs.Messages.Count(m => m.Kind == "confirm"));
        });

        Assert.Equal((false, false, 1), ((bool, bool, int))(afterRefusal.Item1 ?? true, afterRefusal.Item2, afterRefusal.Item3));
        Assert.Equal((true, true), ((bool, bool))(afterAcceptance.Item1 ?? false, afterAcceptance.Item2));
        Assert.Equal(2, model);
    }

    [Fact]
    public void RadioButtonReturnsWhenRefused()
    {
        var lines = WpfHost.Run(() =>
        {
            var log = new List<string>();
            using var session = new GuiSession(GuiScenario.Get(GuiScenario.Empty), new Size(1320, 860));
            var page = Open<FeaturesViewModel>(session, 0);
            var risky = page.Features.First(f => f.CanDisable && f.Risk >= Ntlike.Core.Catalog.RiskLevel.Risky && f.Choice == FeatureChoice.Unchanged);
            page.SearchText = risky.TechnicalName;
            Pump();
            Pump();
            var grid = Find<DataGrid>(Application.Current.Windows[^1]).First(g => g.IsVisible);
            grid.ScrollIntoView(risky);
            Pump();
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(risky);
            var buttons = Find<RadioButton>(row).ToList();
            string State() => string.Join(",", buttons.Select(b => b.IsChecked)) + "|" + risky.Choice;
            log.Add("depart " + State());
            session.Host.Dialogs.ConfirmAnswer = false;
            Click.Invoke(buttons[2], null);
            Pump();
            log.Add("refuse " + State() + " confirmations=" + session.Host.Dialogs.Messages.Count);
            session.Host.Dialogs.ConfirmAnswer = true;
            Click.Invoke(buttons[2], null);
            Pump();
            log.Add("accepte " + State() + " confirmations=" + session.Host.Dialogs.Messages.Count);
            Click.Invoke(buttons[1], null);
            Pump();
            log.Add("activer " + State());
            Click.Invoke(buttons[0], null);
            Pump();
            log.Add("inchangee " + State());
            return log;
        });

        Assert.Equal(
            [
                "depart True,False,False|Unchanged",
                "refuse True,False,False|Unchanged confirmations=1",
                "accepte False,False,True|Disable confirmations=2",
                "activer False,True,False|Enable",
                "inchangee True,False,False|Unchanged",
            ],
            lines);
    }
}
