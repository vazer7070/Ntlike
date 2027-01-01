using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests;

/// <summary>Les relevés de <see cref="GestureTests"/> voient les défauts qu'ils cherchent : chacun est planté dans une petite fenêtre.</summary>
public class GestureAuditTests
{
    [Fact]
    public void AMuteCommandAForgottenNotificationAndAFailureAreSeen()
    {
        var (problems, useless, never) = WpfHost.Run(() =>
        {
            var isPossible = false;
            var forgotten = new RelayCommand(() => { }, () => isPossible);
            var failures = new List<string>();
            var window = Open(new StackPanel
            {
                Children =
                {
                    new Button { Content = "Oublié", Command = forgotten },
                    new Button { Content = "Impossible", Command = new RelayCommand(() => { }, () => false) },
                    new Button { Content = "Muet", Command = new RelayCommand(() => { }) },
                    new Button { Content = "Échoue", Command = new RelayCommand(() => failures.Add("exception")) },
                },
            });
            isPossible = true;
            var audit = new ButtonAudit();
            audit.PressDialog(window, "essai", () => failures.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), () => failures);
            window.Close();
            return (audit.Problems, audit.WithoutEffect.Keys.ToList(), audit.NeverEnabled.ToList());
        });

        Assert.Contains(problems, p => p.Contains("Oublié", StringComparison.Ordinal) && p.Contains("reste gris", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("Échoue", StringComparison.Ordinal) && p.Contains("exception", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Contains("Impossible", StringComparison.Ordinal));
        Assert.Contains("Muet", Assert.Single(useless), StringComparison.Ordinal);
        Assert.Equal(2, never.Count);
    }

    [Theory]
    [InlineData("Text", true)]
    [InlineData("Order", false)]
    public void AVersionSortedAsATextIsSeen(string sortedBy, bool isDefect)
    {
        var problems = WpfHost.Run(() =>
        {
            var column = new DataGridTextColumn { Header = "Version", Binding = new Binding("Text"), SortMemberPath = sortedBy };
            var grid = new DataGrid { AutoGenerateColumns = false, ItemsSource = new[] { "10.0.26100.900", "10.0.26100.1742", "9.1" }.Select(t => new Row(t)).ToList() };
            grid.Columns.Add(column);
            var window = Open(grid);
            var audit = new SortAudit();
            audit.SortAll(window, "essai", "essai");
            window.Close();
            return audit.Problems;
        });

        Assert.Equal(isDefect, problems.Count > 0);
    }

    /// <summary>Une erreur qui vient après l'affichage est encore lue, comme un travail qui ne finit pas.</summary>
    [Fact]
    public void ALateBindingErrorAndAnUnfinishedLoadAreSeen()
    {
        var (late, unfinished) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get(GuiScenario.Empty), new Size(1320, 860)) { Patience = TimeSpan.FromMilliseconds(300) };
            var pages = session.Host.Main.VisiblePages.ToList();
            _ = new DispatcherTimer(TimeSpan.FromMilliseconds(70), DispatcherPriority.Normal, (sender, _) =>
            {
                ((DispatcherTimer)sender!).Stop();
                new TextBlock { DataContext = pages[0] }.SetBinding(TextBlock.TextProperty, "Absente");
            }, Dispatcher.CurrentDispatcher);

            // Un état que le reste des essais n'a pas pu attendre : sa largeur n'est qu'ici.
            session.Window.Width = 1319;
            var first = session.Show(pages[0]).First().Errors;
            using var work = session.Host.Main.Busy.Begin("Lecture");
            return (first, session.Show(pages[1]).First().Errors);
        });

        Assert.Contains(late, e => e.Contains("Absente", StringComparison.Ordinal));
        Assert.Contains(unfinished, e => e.Contains("toujours occupée", StringComparison.Ordinal));
    }

    private static Window Open(UIElement content)
    {
        var window = new Window { Content = content, Width = 400, Height = 300, ShowActivated = false, Left = 0, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual };
        window.Show();
        WpfHost.Pump(TimeSpan.FromMilliseconds(50));
        return window;
    }

    private sealed record Row(string Text)
    {
        public NaturalText? Order => NaturalText.Of(Text);
    }
}
