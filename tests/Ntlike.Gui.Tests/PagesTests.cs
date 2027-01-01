using System.Windows;
using System.Windows.Controls;
using Ntlike.App;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Gui.Infrastructure;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests;

/// <summary>
/// Affiche chaque page dans la vraie fenêtre WPF : la compilation ne voit ni les liaisons des modèles et des colonnes, ni les
/// ressources manquantes. Si la variable <c>NTLIKE_GUI_SNAPSHOTS</c> désigne un dossier, les captures y sont enregistrées.
/// </summary>
public class PagesTests
{
    private static readonly Size Normal = new(1320, 860);

    private static readonly Size Minimum = new(1000, 620);

    private static string? SnapshotFolder => Environment.GetEnvironmentVariable("NTLIKE_GUI_SNAPSHOTS") is { Length: > 0 } folder ? folder : null;

    public static TheoryData<string> Scenarios => [.. GuiScenario.All.Select(s => s.Name)];

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void EveryPageLoadsWithoutError(string scenario)
    {
        var problems = WpfHost.Run(() => ShowAll(scenario, Normal, layout: false));

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Theory]
    [InlineData(GuiScenario.Empty)]
    [InlineData(GuiScenario.Image)]
    public void NothingIsCutOffAtTheMinimumSize(string scenario)
    {
        var problems = WpfHost.Run(() => ShowAll(scenario, Minimum, layout: true));

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>De deux scénarios du même nom, un seul serait essayé.</summary>
    [Fact]
    public void ScenarioNamesAreUnique() => Assert.Empty(GuiScenario.All.GroupBy(s => s.Name).Where(g => g.Count() > 1).Select(g => g.Key));

    [Fact]
    public void EveryPageHasAViewCreatedByTheLocator()
    {
        var missing = ServiceRegistration.DiscoverPageTypes().Where(t => ViewLocator.FindViewType(t) is null).Select(t => t.Name).ToList();

        Assert.True(missing.Count == 0, "Vues manquantes : " + string.Join(", ", missing));
    }

    /// <summary>Fermer la fenêtre termine l'application, avec ou sans nettoyage à faire (démontage des ISO…).</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(40)]
    public void ClosingTheMainWindow_RunsTheCleanupThenCloses(int cleanupMilliseconds)
    {
        var (closed, cleanups, errors) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get(GuiScenario.Empty), Normal);
            var runs = 0;
            if (cleanupMilliseconds > 0)
            {
                session.Host.Get<AppLifetime>().AddShutdownTask("test", async token =>
                {
                    runs++;
                    await Task.Delay(cleanupMilliseconds, token);
                });
            }

            var isClosed = session.Close();
            return (isClosed, runs, session.TakeExceptions());
        });

        Assert.Empty(errors);
        Assert.True(closed, "La fenêtre est restée ouverte.");
        Assert.Equal(cleanupMilliseconds > 0 ? 1 : 0, cleanups);
    }

    /// <summary>Garde-fou du test lui-même : une liaison fausse doit être signalée.</summary>
    [Fact]
    public void BindingErrorsAreDetected()
    {
        var errors = WpfHost.Run(() =>
        {
            using var listener = BindingErrorListener.Attach();
            var text = new TextBlock { DataContext = new object() };
            text.SetBinding(TextBlock.TextProperty, "CheminInexistant");
            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            return listener.TakeErrors();
        });

        Assert.Contains(errors, e => e.Contains("CheminInexistant", StringComparison.Ordinal));
    }

    /// <summary>Garde-fou : un contrôle coupé est signalé, un contrôle atteignable par défilement ne l'est pas.</summary>
    [Fact]
    public void CutOffControlsAreDetected()
    {
        var problems = WpfHost.Run(() =>
        {
            var root = new Canvas { Width = 400, Height = 300 };
            root.Children.Add(new Border { Width = 60, Height = 20, Child = new TextBlock { Text = "texte trop long pour son cadre" } });
            root.Children.Add(new Grid { Width = 200, Height = 50, Children = { new StackPanel { Children = { Spacer(), new Button { Content = "bouton masqué" } } } } });
            root.Children.Add(new ScrollViewer { Width = 200, Height = 50, Content = new StackPanel { Children = { Spacer(), new Button { Content = "bouton atteignable" } } } });
            var outside = new Button { Content = "bouton hors de la fenêtre" };
            Canvas.SetLeft(outside, 390);
            root.Children.Add(outside);

            var window = new Window { Content = root, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false };
            window.Show();
            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            var found = LayoutAudit.Inspect(root);
            window.Close();
            return found;
        });

        Assert.True(problems.Count == 3, string.Join(Environment.NewLine, problems));
        Assert.Contains(problems, p => p.Contains("texte trop long", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("bouton masqué", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("bouton hors de la fenêtre", StringComparison.Ordinal));

        static Border Spacer() => new() { Height = 120 };
    }

    private static List<string> ShowAll(string scenarioName, Size size, bool layout)
    {
        var problems = new List<string>();
        var scenario = GuiScenario.Get(scenarioName);
        using var session = new GuiSession(scenario, size);
        foreach (var report in session.Host.Main.VisiblePages.Where(scenario.Concerns).ToList().SelectMany(p => session.Show(p, layout: layout)))
        {
            problems.AddRange((layout ? report.LayoutProblems : report.Errors).Select(p => $"{report.Name} ({scenarioName}, {size.Width:0}x{size.Height:0}) : {p}"));
            if (SnapshotFolder is { } folder)
            {
                session.Capture(Path.Combine(folder, $"{report.Name}-{scenarioName}-{size.Width:0}x{size.Height:0}.png"));
            }
        }

        return problems;
    }
}
