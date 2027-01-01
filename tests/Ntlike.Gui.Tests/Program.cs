using System.Globalization;
using System.Text;
using System.Windows;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Gui.Tests.Journey;

namespace Ntlike.Gui.Tests;

/// <summary>
/// Mode « captures » : affiche les pages dans la vraie fenêtre, enregistre des PNG et un rapport.
/// <c>Ntlike.Gui.Tests.exe --snapshots DOSSIER [--pages A,B] [--scenarios vide,image] [--sizes 1320x860,1000x620]</c>
/// Sans <c>--pages</c> : les pages que chaque scénario change.
/// Mode « réel » : le programme entier sur cet ordinateur, conduit par <see cref="RealJourney"/>.
/// <c>--real --image ISO --work DOSSIER --report DOSSIER --facts FICHIER [--quick] [--part parcours|telechargement|coupure|abandon] [--esd FICHIER]</c>
/// </summary>
internal static class Program
{
    private const string DefaultSizes = "1320x860,1000x620";

    private static int Main(string[] args)
    {
        if (args.Contains("--real"))
        {
            return RealJourney.Run(
                Option(args, "--image"),
                Path.GetFullPath(Option(args, "--work") ?? "essai-fenetre"),
                Path.GetFullPath(Option(args, "--report") ?? "rapport-fenetre"),
                Option(args, "--facts"),
                args.Contains("--quick"),
                Option(args, "--part") ?? "parcours",
                Option(args, "--esd"));
        }

        var folder = Option(args, "--snapshots");
        if (folder is null)
        {
            Console.Error.WriteLine("Usage : --snapshots DOSSIER [--pages SourceViewModel,ApplyViewModel] [--scenarios "
                + string.Join(",", GuiScenario.All.Select(s => s.Name)) + "] [--sizes " + DefaultSizes + "]");
            return 2;
        }

        Directory.CreateDirectory(folder);
        var report = new StringBuilder();
        var failures = 0;
        try
        {
            GuiSession.IsPatient = true;
            var pages = List(Option(args, "--pages"));
            var scenarios = List(Option(args, "--scenarios") ?? $"{GuiScenario.Empty},{GuiScenario.Image}").Select(GuiScenario.Get).ToList();
            foreach (var size in List(Option(args, "--sizes") ?? DefaultSizes).Select(ParseSize))
            {
                foreach (var scenario in scenarios)
                {
                    failures += WpfHost.Run(() => Capture(folder, scenario, size, pages, report));
                }
            }
        }
        catch (Exception exception)
        {
            failures++;
            report.AppendLine("ÉCHEC : " + exception);
        }

        report.AppendLine(failures == 0 ? "Aucune erreur." : $"{failures} capture(s) en erreur.");
        File.WriteAllText(Path.Combine(folder, "rapport.txt"), report.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return failures == 0 ? 0 : 1;
    }

    private static int Capture(string folder, GuiScenario scenario, Size size, IReadOnlyList<string> pages, StringBuilder report)
    {
        var failures = 0;
        using var session = new GuiSession(scenario, size);
        foreach (var page in session.Host.Main.VisiblePages.ToList())
        {
            if (pages.Count == 0 ? !scenario.Concerns(page) : !pages.Any(p => p.Equals(page.GetType().Name, StringComparison.OrdinalIgnoreCase)
                || p.Equals(GuiSession.ShortName(page), StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            foreach (var result in session.Show(page, layout: true))
            {
                var file = $"{result.Name}-{scenario}-{size.Width:0}x{size.Height:0}";
                session.Capture(Path.Combine(folder, file + ".png"));
                var hasWhole = session.Capture(Path.Combine(folder, file + "-entiere.png"), wholePage: true);

                report.AppendLine($"[{(result.Errors.Count == 0 ? "OK" : "ERREUR")}] {file}.png{(hasWhole ? $" (page entière : {file}-entiere.png)" : string.Empty)}");
                foreach (var error in result.Errors)
                {
                    report.AppendLine("    erreur : " + error);
                }

                foreach (var problem in result.LayoutProblems)
                {
                    report.AppendLine("    mise en page : " + problem);
                }

                failures += result.Errors.Count > 0 ? 1 : 0;
            }
        }

        return failures;
    }

    private static string? Option(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static IReadOnlyList<string> List(string? value) =>
        value?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    private static Size ParseSize(string text)
    {
        var parts = text.Split('x');
        return new Size(double.Parse(parts[0], CultureInfo.InvariantCulture), double.Parse(parts[1], CultureInfo.InvariantCulture));
    }
}
