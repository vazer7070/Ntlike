using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace Ntlike.Gui.Tests.Journey;

/// <summary>La page « Télécharger » : la liste, une image, sa barre, sa préparation par DISM, puis le bouton qui l'emploie.</summary>
/// <param name="publisher">Serveur de cet ordinateur ; null : ceux de Microsoft.</param>
internal sealed class DownloadJourney(WindowJourney journey, WindowUser user, JourneyLog log, LocalPublisher? publisher, Size window)
{
    /// <param name="limit">Téléchargement et préparation compris.</param>
    public void Run(TimeSpan limit)
    {
        journey.Step("Liste des images", Choose);
        journey.Step("Téléchargement", () => Download(limit), "Liste des images");
        journey.Step("Image employée", Use, "Téléchargement");
        journey.Step("Fermeture", journey.Close);
    }

    private void Choose()
    {
        user.Resize(window);
        user.GoTo("Télécharger");
        user.Tab("Téléchargements");
        user.Pick("Système", "Windows 11");
        user.Wait("versions lues", () => !user.Has<ProgressBar>("Lecture des versions") && user.Value("Éditions").Length > 0, TimeSpan.FromMinutes(3));
        user.Pick("Langue", "Français (France)");
        user.Pick("Architecture", "x64");
        user.Pick("Éditions", "Famille, Professionnel, Éducation");
        log.Line(string.Join(" / ", new[] { "Système", "Version", "Langue", "Architecture", "Éditions" }.Select(user.Value)));
        user.Check("Ouvrir après le téléchargement", false);
    }

    private void Download(TimeSpan limit)
    {
        user.Click("Télécharger");
        user.Wait("téléchargement affiché", () => Bar() is not null || user.Buttons.Contains("Utiliser"), TimeSpan.FromMinutes(1));
        var clock = Stopwatch.StartNew();
        var values = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        var said = new List<string>();
        while (!user.Buttons.Contains("Utiliser"))
        {
            // Lus ensemble : l'état peut changer entre deux lectures.
            var (texts, bar) = user.Read(() => (user.Texts(), Bar()));
            var state = texts.FirstOrDefault(t => t is "En attente" or "Téléchargement" or "Vérification" or "Préparation" or "En pause" or "Échec" or "Terminé") ?? "aucun état";
            if (state == "Échec")
            {
                throw new UserException("téléchargement en échec : " + string.Join(" / ", Card(texts)));
            }

            var seen = values.TryGetValue(state, out var list) ? list : values[state] = [];
            if (bar is { Value: { } value })
            {
                if (seen.Count > 0 && value < seen[^1] - 0.01)
                {
                    log.Fail("barre d'avancement", $"{state} : recule de {seen[^1]:0.0} à {value:0.0} %");
                }

                if (seen.Count == 0 || value > seen[^1])
                {
                    seen.Add(value);
                    if (publisher is not null && state == "Téléchargement")
                    {
                        publisher.Seen = seen.Count;
                    }
                }
            }

            // Un relevé du texte au début de chaque état, puis à chaque quart.
            var quarter = $"{state} {(seen.Count == 0 ? 0 : (int)(seen[^1] / 25))}";
            if (!said.Contains(quarter))
            {
                said.Add(quarter);
                log.Line($"{clock.Elapsed.TotalSeconds:0} s : {string.Join(" / ", Card(texts))}");
            }

            if (clock.Elapsed > limit)
            {
                throw new UserException($"toujours pas prête après {limit.TotalMinutes:0} min : {string.Join(" / ", Card(texts))}");
            }

            Thread.Sleep(clock.Elapsed < TimeSpan.FromSeconds(60) ? 100 : 1000);
        }

        foreach (var (state, seen) in values)
        {
            log.Line($"{state} : {seen.Count} valeurs de la barre, de {(seen.Count == 0 ? 0 : seen[0]):0.0} à {(seen.Count == 0 ? 0 : seen[^1]):0.0} %");
        }

        log.Check("la barre avance", values.TryGetValue("Téléchargement", out var download) && download.Count > 1, $"{clock.Elapsed.TotalMinutes:0.0} min");
    }

    /// <summary>Barre du téléchargement, à part de celles qui montrent une lecture.</summary>
    private (string Name, double? Value)? Bar() => user.Bars().Where(b => b.Name.StartsWith("Windows", StringComparison.Ordinal)).Select(b => ((string, double?)?)b).FirstOrDefault();

    private static IEnumerable<string> Card(IReadOnlyList<string> texts) => texts.SkipWhile(t => t != "En cours").Skip(1).TakeWhile(t => t != "Images").Take(9);

    private void Use()
    {
        user.Click("Utiliser");
        user.Wait("page « Source »", () => user.PageTitle == "Source", TimeSpan.FromMinutes(1));
        user.Wait("éditions lues", () => user.AreEditionsRead, TimeSpan.FromMinutes(3));
        log.Line($"{user.Count("Éditions")} édition(s) : {string.Join(" ; ", user.Rows("Éditions", 4))}");
    }
}
