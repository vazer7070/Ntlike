using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Ntlike.Gui.Tests.Journey;

/// <summary>
/// Le parcours : une image ouverte, lue, modifiée, construite, arrêtée. Le même sur une vraie image et sur l'image simulée des tests ;
/// une méthode par étape, le contrôle après l'action.
/// </summary>
internal sealed class WindowJourney(WindowUser user, JourneyLog log, PlannedDialogs dialogs, Heartbeat heart, UserPlan plan, ImageFacts facts, IJourneyMachine machine)
{
    public const string Opened = "L'ISO s'ouvre", Mounted = "L'édition se monte", Changed = "Modifications", Built = "Construction";

    private const string Output = "Sortie de l'exécution";

    /// <summary>Pages que le parcours n'ouvre pas : elles lisent aussitôt une liste sur internet.</summary>
    private static readonly string[] Online = ["Télécharger"];

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>« 1 erreur », « 3 erreurs » : ce que la page « Appliquer » dit d'un plan qui en a.</summary>
    private static readonly Regex ErrorCount = new(@"^[\d\s]+erreurs?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly List<Freeze> _freezes = [];
    private readonly List<Freeze> _stepFreezes = [];

    /// <summary>Nom de l'édition dans la fenêtre.</summary>
    private string _edition = string.Empty;

    /// <summary>Avancements vus pendant la construction ; un essai ordinaire les attend avant de la laisser finir.</summary>
    public int Moves { get; private set; }

    /// <summary>Fois où la sortie des commandes s'est allongée.</summary>
    public int Growths { get; private set; }

    /// <summary>D'autres pages ont été ouvertes pendant la construction.</summary>
    public bool HasVisited { get; private set; }

    /// <summary>Toutes les étapes. Une image par étape et par page va dans <see cref="UserPlan.Pictures"/>.</summary>
    /// <param name="builds">Faux : aucune construction.</param>
    /// <param name="leaves">Quitte une page pendant que DISM lit l'image ; un échec empêcherait de la démonter, donc de construire.</param>
    public void Run(bool builds, bool leaves)
    {
        Step(Opened, Open);
        Step(Mounted, Mount, Opened);
        Step("Pages de contenu", Read, Mounted);
        if (plan.Pictures is not null)
        {
            // Les tests ordinaires montrent déjà chaque page : PagesTests.
            Step("Toutes les pages", Tour, Mounted);
        }

        Step("Recherche", Search, Mounted);
        Step(Changed, Change, Mounted);
        Step("Preset", KeepPreset, Changed);
        Step("Vérification du plan", Check, Changed);
        if (leaves)
        {
            Step("Page quittée pendant sa lecture", Leave, Mounted);
        }

        if (builds)
        {
            Step(Built, Build, Changed);
            Step("Résultat", ShowResult, Built);
            Step("Construction arrêtée", Stop, Built);
        }

        Step("Fermeture", leaves ? CloseWhileReading : Close);
    }

    /// <summary>Une étape, puis ce qui s'est passé pendant ce temps : erreurs, boîtes oubliées, ralentissements.</summary>
    public void Step(string name, Action run, params string[] needs) => log.Part(name, () =>
    {
        try
        {
            run();
            // Une boîte s'ouvre parfois un instant après le clic.
            if (dialogs.IsWaiting)
            {
                user.IsTrueWithin(() => !dialogs.IsWaiting);
            }

            foreach (var title in dialogs.TakeUnused())
            {
                log.Fail("question jamais posée", title);
            }
        }
        finally
        {
            // Après un échec, une réponse restée là servirait à une autre étape.
            dialogs.TakeUnused();
            Look();
            if (_stepFreezes.Count > 0)
            {
                log.Line($"attentes : {_stepFreezes.Count}, dont {string.Join(" ; ", _stepFreezes.OrderByDescending(f => f.Length).Take(4).Select(f => $"{f.Length.TotalMilliseconds:0} ms ({f.Where})"))}");
                _stepFreezes.Clear();
            }
        }
    }, needs);

    /// <summary>Contrôles du même genre : une ligne s'ils sont tous vrais, une par contrôle faux.</summary>
    private void CheckAll(string what, IEnumerable<(string Name, bool IsTrue)> checks)
    {
        var all = checks.ToList();
        foreach (var (name, _) in all.Where(c => !c.IsTrue))
        {
            log.Check(what, false, name);
        }

        if (all.TrueForAll(c => c.IsTrue))
        {
            log.Check(what, true, string.Join(", ", all.Select(c => Short(c.Name, 60))));
        }
    }

    // ----- a. Image -----

    private void Open()
    {
        log.Line(user.Resize(plan.Window));
        Go("Source");
        user.Wait("éditions lues", () => user.AreEditionsRead, plan.OpenTime);
        var row = user.Rows("Éditions", 1)[0];
        log.Line(row);
        var size = (facts.Size / (double)(1L << 30)).ToString("0.#", French) + " Go";
        CheckAll("ligne de l'édition", new[] { facts.Name, facts.EditionId, facts.Build, size }.Select(v => (v, row.Contains(v, StringComparison.CurrentCultureIgnoreCase))));
        // Un nom faux ne cache pas la suite.
        _edition = row.Contains(facts.Name, StringComparison.CurrentCultureIgnoreCase) ? facts.Name : row.Split(" | ")[1];
    }

    // ----- b. Contenu -----

    private void Mount()
    {
        user.Choose("Éditions", _edition);
        if (user.Count("Éditions") > 1)
        {
            user.CheckOnly("Éditions", _edition, "Traiter");
        }

        user.Click($"Monter « {_edition} »");
        var steps = new List<double>();
        user.Wait("image montée", () =>
        {
            if (user.Bars().Select(b => b.Value).FirstOrDefault() is { } value && (steps.Count == 0 || value > steps[^1]))
            {
                steps.Add(value);
            }

            return user.Has<Button>("Démonter");
        }, plan.MountTime);
        log.Line($"montée, {steps.Count} valeurs de la barre");
    }

    /// <summary>Le nombre de lignes de chaque page et quelques noms, comparés à ce que disent DISM et le registre.</summary>
    private void Read()
    {
        Go("Composants");
        List("applications", "Type de composant", "Applications", "Composants", facts.Apps);
        List("capacités", "Type de composant", "Capacités", "Composants", facts.Capabilities);
        List("paquets", "Type de composant", "Paquets", "Composants", facts.Packages, isExact: false);
        Go("Fonctionnalités");
        List("fonctionnalités", null, null, "Fonctionnalités", facts.Features);
        Go("Services");
        List("services", null, null, "Services", facts.Services);
        Go("Tâches planifiées");
        user.Wait("tâches lues", () => user.Has<Button>("Tout développer"), plan.ReadTime);
        user.Click("Tout développer");
        List("tâches et dossiers", null, null, "Tâches planifiées", facts.Tasks, [.. ShownFolders(facts.Tasks)]);
        Go("Mises à jour");
        log.Line("mises à jour : " + string.Join(" / ", user.Texts().Take(8)));
        Go("Pilotes");
        user.Tab("Pilotes tiers");
        List("pilotes tiers", null, null, "Pilotes de l'image", facts.Drivers, search: false);
        user.Tab("Fournis avec Windows");
        user.Wait("pilotes de Windows", () => user.Count("Pilotes de l'image") > 0, plan.ReadTime);
        log.Line("pilotes de Windows : " + string.Join(" / ", user.Texts().Where(t => t.Contains(" pilotes", StringComparison.Ordinal)).Take(2)));
        Go("Langues");
        user.Wait("langues", () => user.Has<ItemsControl>("Langues") && user.Count("Langues") > 0, plan.ReadTime);
        user.WaitForRest(plan.ReadTime);
        var languages = string.Join(" / ", user.Rows("Langues", 5));
        log.Check("langue de l'image", facts.Languages.All(l => languages.Contains(l, StringComparison.OrdinalIgnoreCase)), languages);
    }

    /// <summary>Une liste : son nombre de lignes, puis deux de ses noms cherchés dans la page.</summary>
    /// <param name="folders">Dossiers que la liste montre en plus.</param>
    private void List(string what, string? selector, string? kind, string list, IReadOnlyList<string> expected, IReadOnlyList<string>? folders = null, bool isExact = true, bool search = true)
    {
        if (selector is not null)
        {
            user.Choose(selector, kind!);
        }

        // Une liste pas encore lue est vide, ce qui peut être le nombre attendu.
        user.WaitForRest(plan.ReadTime);
        var wanted = expected.Count + (folders?.Count ?? 0);
        var isRead = user.IsTrueWithin(() => user.Has<ItemsControl>(list) && (isExact ? user.Count(list) == wanted : user.Count(list) > 0));
        var shown = user.Has<ItemsControl>(list) ? user.Count(list) : 0;
        log.Check(what, isRead, isExact ? $"{shown} lignes, {wanted} d'après DISM et le registre" : $"{shown} lignes, {wanted} d'après DISM");
        if (!isRead)
        {
            var names = user.Identities(list);
            log.Evidence($"« {list} »",
            [
                "absents de la page : " + Differing([.. expected, .. folders ?? []], names),
                "seulement dans la page : " + Differing(names, [.. expected, .. folders ?? []]),
                .. user.Rows(list, 4),
                string.Join(" / ", user.Texts().Take(12)),
            ]);
            return;
        }

        if (shown == 0)
        {
            return;
        }

        log.Line(string.Join(" ; ", user.Rows(list, 3).Select(r => Short(r))));
        if (!search)
        {
            return;
        }

        var found = new List<(string, bool)>();
        foreach (var name in Samples(expected))
        {
            // Une tâche se cherche par son nom, le reste par son identité ; la version d'un paquet n'est pas affichée partout.
            var text = name.Contains('\\', StringComparison.Ordinal) ? name[(name.LastIndexOf('\\') + 1)..] : name.Split('~')[0];
            user.Type("Rechercher", text);

            // Moins de lignes qu'avant : la page peut montrer un autre nom que celui de DISM, mais elle a filtré.
            var isFound = user.IsTrueWithin(() => user.Count(list) > 0 && (user.Count(list) < shown || user.Rows(list, 5).Any(r => r.Contains(text, StringComparison.CurrentCultureIgnoreCase))));
            found.Add((isFound ? user.Rows(list, 5).OrderByDescending(r => r.Contains(text, StringComparison.CurrentCultureIgnoreCase)).First() : text, isFound));
            user.Type("Rechercher", string.Empty);
            found.Add(($"{shown} lignes sans recherche", user.IsTrueWithin(() => user.Count(list) == shown)));
        }

        CheckAll($"{what}, cherchés dans la page", found.DistinctBy(f => f.Item1));
    }

    /// <summary>Deux noms de la liste ; un seul dans les tests ordinaires.</summary>
    private IEnumerable<string> Samples(IReadOnlyList<string> names) =>
        names.Count == 0 ? [] : new[] { names[names.Count / 3], names[names.Count * 4 / 5] }.Distinct().Take(plan.Pictures is null ? 1 : 2);

    private static string Differing(IEnumerable<string> names, IEnumerable<string> others)
    {
        var found = names.Except(others, StringComparer.OrdinalIgnoreCase).ToList();
        return found.Count == 0 ? "aucun" : $"{found.Count} ({string.Join(" ; ", found.Take(12))})";
    }

    /// <summary>Dossiers montrés par la page : celui qui n'en contient qu'un autre est réuni à lui.</summary>
    private static IEnumerable<string> ShownFolders(IReadOnlyList<string> tasks)
    {
        var folders = tasks.SelectMany(Folders).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var contents = tasks.Concat(folders).ToLookup(p => p[..p.LastIndexOf('\\')], StringComparer.OrdinalIgnoreCase);
        return folders.Where(f => contents[f].Skip(1).Any() || !folders.Contains(contents[f].First()));
    }

    private static IEnumerable<string> Folders(string task)
    {
        for (var i = task.LastIndexOf('\\'); i > 0; i = task.LastIndexOf('\\', i - 1))
        {
            yield return task[..i];
        }
    }

    /// <summary>Chaque page, ouverte une fois : son temps d'affichage et son image.</summary>
    private void Tour()
    {
        var pages = user.Items("Navigation").Except(Online).ToList();
        var times = new List<string>();
        foreach (var page in pages)
        {
            var time = Go(page);

            // Quitter une page pendant sa lecture est essayé à part : Leave.
            try
            {
                user.WaitForRest(plan.ReadTime);
            }
            catch (UserException exception)
            {
                log.Fail("page qui ne finit pas de lire", exception.Message);
            }

            Take("page-" + page);
            times.Add($"{page} {time.TotalMilliseconds:0}");
        }

        foreach (var line in times.Chunk(9))
        {
            log.Line("ms : " + string.Join(", ", line));
        }
    }

    /// <summary>Une lecture demandée, puis une autre page aussitôt : l'image se lit encore, et se démontera.</summary>
    private void Leave()
    {
        Go("Fonctionnalités");
        user.WaitForRest(plan.ReadTime);
        user.Click("Actualiser");
        var isReading = user.IsTrueWithin(() => user.Bars().Any(b => b.Value is null), TimeSpan.FromSeconds(5));
        Thread.Sleep(plan.LeaveAfter);
        Go("Accueil");
        user.WaitForRest(plan.ReadTime);
        Go("Fonctionnalités");
        user.WaitForRest(plan.ReadTime);
        var count = user.Count("Fonctionnalités");
        log.Check("fonctionnalités relues ensuite", count == facts.Features.Count, $"{count} lignes, {facts.Features.Count} d'après DISM ; {(isReading ? "lecture en cours au départ" : "lecture finie avant le départ")}");
    }

    // ----- c. Recherche -----

    private void Search()
    {
        Go("Accueil");
        const string box = "Rechercher dans toutes les pages";
        var isTyped = user.Shortcut('F');
        log.Check("Ctrl+F", !isTyped || user.IsTrueWithin(() => user.FocusedField == box), isTyped ? $"clavier dans « {user.FocusedField} »" : "la frappe n'arrive pas à la fenêtre : champ choisi directement");
        var app = plan.Apps[0];
        user.Type(box, app, inWindow: true);
        user.Wait("résultats", () => user.Has<ListBox>("Résultats", inWindow: true), TimeSpan.FromMinutes(1));
        log.Line(string.Join(" ; ", user.Rows("Résultats", 3, inWindow: true)));
        user.Press(box, Key.Enter, inWindow: true);
        user.Wait("page du composant", () => user.PageTitle == "Composants");

        // Une fenêtre étroite cache la colonne de l'identité : la ligne reste alors seule, sous son nom traduit.
        user.Wait("composant montré", () => user.Has<ItemsControl>("Composants") && (user.Count("Composants") == 1 || user.Rows("Composants", 5).Any(r => r.Contains(app, StringComparison.OrdinalIgnoreCase))));
        log.Check("la page cherche ce composant", user.Value("Rechercher") == app, user.Value("Rechercher"));
        log.Line(Short(user.Rows("Composants", 1)[0]));
        user.Type("Rechercher", string.Empty);
    }

    // ----- d. Modifications -----

    private void Change()
    {
        Go("Composants");
        CheckComponent("Applications", plan.Apps[0]);
        CheckComponent("Applications", plan.Apps[1]);
        CheckComponent("Capacités", plan.Capability);
        Noted("application et capacité");

        Go("Fonctionnalités");
        var feature = Only("Fonctionnalités", plan.Feature);
        user.CheckRow("Fonctionnalités", feature, column: "Désactiver");
        Noted("fonctionnalité");
        user.Type("Rechercher", string.Empty);

        Go("Services");
        var service = Only("Services", plan.Service);
        user.PickInRow("Services", service, "Démarrage", "Désactivé");
        Noted("service");
        user.Type("Rechercher", string.Empty);

        Go("Réglages");
        var tweak = Only("Réglages", plan.Tweak);
        user.CheckRow("Réglages", tweak, column: "Appliquer");
        Noted("réglage");
        user.Type("Rechercher", string.Empty);

        Go("Fichier de réponses");
        user.Check("Créer le fichier de réponses");
        user.Tab("Général");
        user.Pick("Nom de l'ordinateur", "Nom fixe");
        user.Type("Nom", plan.ComputerName);
        user.Tab("Comptes");
        user.Click("Ajouter un compte");
        user.Type("Nom", plan.Account);
        user.Type("Mot de passe", plan.Password);
        Noted("compte");

        Go("Pilotes");
        user.Tab("À ajouter");
        dialogs.Expect("Ajouter un dossier de pilotes", plan.DriverFolder);
        user.Click("Dossier…");
        user.Wait("dossier de pilotes ajouté", () => user.Count("Sources de pilotes") == 1);
        log.Line(user.Rows("Sources de pilotes", 1)[0]);

        Go("Fichiers");
        user.Tab("À copier");
        dialogs.Expect("Fichiers à copier", plan.File);
        user.Click("Fichiers…");
        user.Wait("fichier ajouté", () => user.Count("Fichiers à copier") == 1);
        user.Type("Destination", plan.FileDestination);
        log.Line(user.Rows("Fichiers à copier", 1)[0]);

        Go("Sortie");
        user.Pick("Compression", "Rapide (WIM)");
        user.Check("Créer une ISO");
        user.Type("Fichier ISO", plan.Iso);

        Undo();
    }

    private void CheckComponent(string kind, string identity)
    {
        user.Choose("Type de composant", kind);
        user.CheckRow("Composants", Only("Composants", identity));
        user.Type("Rechercher", string.Empty);
    }

    /// <summary>Cherche une identité dans la page et rend la ligne qui reste.</summary>
    private string Only(string list, string identity)
    {
        user.Type("Rechercher", identity);
        user.Wait($"« {identity} » dans « {list} »", () => user.Count(list) == 1 || user.Rows(list, 5).Any(r => r.Contains(identity, StringComparison.CurrentCultureIgnoreCase)), plan.ReadTime);
        return user.Rows(list, 5).Any(r => r.Contains(identity, StringComparison.CurrentCultureIgnoreCase)) ? identity : WindowUser.OnlyRow;
    }

    /// <summary>Une troisième application cochée, puis Ctrl+Z : elle seule revient.</summary>
    private void Undo()
    {
        Go("Composants");
        user.Choose("Type de composant", "Applications");
        var row = Only("Composants", plan.Apps[2]);
        log.Line($"{Short(user.Rows("Composants", 1)[0])} : {(user.IsRowChecked("Composants", row) == true ? "déjà coché" : "pas coché")}");
        user.CheckRow("Composants", row);
        Noted("troisième application");
        var isTyped = user.Shortcut('Z');
        if (!isTyped)
        {
            user.Click("Annuler la modification", inWindow: true);
        }

        log.Check(isTyped ? "Ctrl+Z" : "bouton « Annuler la modification » (la frappe n'arrive pas à la fenêtre)",
            user.IsTrueWithin(() => user.IsRowChecked("Composants", row) == false), "la dernière case est décochée");
        ConfirmChecked(plan.Apps[1]);
    }

    /// <summary>Ce que le bouton d'annulation dit de la dernière modification.</summary>
    private void Noted(string what) => log.Line($"{what} : {user.Help("Annuler la modification")}");

    private void ConfirmChecked(string app)
    {
        user.Choose("Type de composant", "Applications");
        log.Check($"{app} reste à retirer", user.IsRowChecked("Composants", Only("Composants", app)) == true);
        user.Type("Rechercher", string.Empty);
    }

    // ----- Preset -----

    /// <summary>Enregistré, fermé, rouvert puis enregistré ailleurs : les deux fichiers disent la même chose.</summary>
    private void KeepPreset()
    {
        dialogs.Expect("Enregistrer le preset", plan.Preset);
        user.Click("Enregistrer sous…", inWindow: true);
        user.Wait("preset enregistré", () => machine.FileExists(plan.Preset));
        var first = machine.ReadText(plan.Preset);
        // Une capacité est gardée sans sa version.
        CheckAll("dans le preset", plan.Apps.Take(2).Concat([plan.Capability, plan.Feature, plan.Service, plan.ComputerName, plan.Account, Path.GetFileName(plan.DriverFolder), Path.GetFileName(plan.File)])
            .Select(wanted => wanted.Split('~')[0]).Select(wanted => (wanted, first.Contains(wanted, StringComparison.OrdinalIgnoreCase))));

        log.Check("preset : application annulée absente", !first.Contains(plan.Apps[2], StringComparison.OrdinalIgnoreCase));
        var password = JsonNode.Parse(first)?["unattend"]?["localAccounts"]?[0]?["password"];
        log.Check("preset : mot de passe chiffré", (string?)password?["storage"] == "protected" && !first.Contains(plan.Password, StringComparison.Ordinal), $"conservation : {password?["storage"]?.ToJsonString() ?? "rien d'enregistré"}");

        user.Click("Nouveau", inWindow: true);
        Go("Composants");
        user.Choose("Type de composant", "Applications");
        log.Check("preset fermé : rien à retirer", user.IsRowChecked("Composants", Only("Composants", plan.Apps[0])) == false);
        user.Type("Rechercher", string.Empty);

        dialogs.Expect("Ouvrir un preset", plan.Preset);
        user.Click("Ouvrir", inWindow: true);
        var row = Only("Composants", plan.Apps[0]);
        user.Wait("preset rouvert", () => user.IsRowChecked("Composants", row) == true);
        user.Type("Rechercher", string.Empty);

        var again = plan.Preset.Replace(".ntlike.json", "-2.ntlike.json", StringComparison.Ordinal);
        dialogs.Expect("Enregistrer le preset", again);
        user.Click("Enregistrer sous…", inWindow: true);
        user.Wait("preset enregistré de nouveau", () => machine.FileExists(again));
        var difference = Differences(first, machine.ReadText(again));
        log.Check("preset rouvert puis enregistré : le même", difference.Count == 0, difference.Count == 0 ? $"{first.Length} caractères" : string.Join(" ; ", difference.Take(5)));

        // La suite se fait sur le premier fichier.
        dialogs.Expect("Ouvrir un preset", plan.Preset);
        user.Click("Ouvrir", inWindow: true);
    }

    private static List<string> Differences(string first, string second)
    {
        static JsonNode Parse(string text)
        {
            var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
            node.AsObject().Remove("modifiedAt");
            return node;
        }

        var (a, b) = (Parse(first), Parse(second));
        return JsonNode.DeepEquals(a, b)
            ? []
            : a.AsObject().Select(p => p.Key).Union(b.AsObject().Select(p => p.Key)).Where(k => !JsonNode.DeepEquals(a[k], b[k])).Select(k => $"{k} : {Short(a[k]?.ToJsonString() ?? "rien")} / {Short(b[k]?.ToJsonString() ?? "rien")}").ToList();
    }

    // ----- e. Construction -----

    private void Check()
    {
        Go("Appliquer");
        WaitForPlan();
        var texts = user.Texts();
        log.Line(string.Join(" / ", texts.Take(14).Select(t => Short(t))));
        user.Tab("Plan");
        user.Wait("étapes du plan", () => user.Has<ListBox>("Étapes du plan") && user.Count("Étapes du plan") > 0);
        log.Line($"{user.Count("Étapes du plan")} lignes de plan : {string.Join(" ; ", user.Rows("Étapes du plan", 40).Select(r => Short(r, 60)))}");
        user.Tab("Vérification");
    }

    private void WaitForPlan()
    {
        // L'onglet « Exécution » montrerait les étapes et la sortie de la construction d'avant.
        user.Tab("Vérification");
        user.Wait("plan vérifié", () => !user.Texts().Contains("Vérification…") && user.Buttons.Contains("Appliquer"), plan.ReadTime);
        var texts = user.Texts();
        var bad = texts.Where(t => ErrorCount.IsMatch(t) || t is "Exécution impossible" or "Aucune source" || t.StartsWith("Le plan n'a pas", StringComparison.Ordinal)).ToList();
        if (!log.Check("plan sans erreur", bad.Count == 0, string.Join(" / ", bad.Count == 0 ? texts.Where(t => t == "Prêt" || t.Contains("avertissement", StringComparison.Ordinal) || t.Contains(" étapes", StringComparison.Ordinal)).Take(2) : bad)))
        {
            log.Evidence("page « Appliquer »", texts.Take(40).Chunk(5).Select(c => string.Join(" / ", c)));
        }
    }

    private void Build()
    {
        Go("Appliquer");
        WaitForPlan();
        user.Click("Appliquer");
        user.Wait("construction en route", IsRunning, TimeSpan.FromMinutes(3));
        user.Check("Sortie des commandes");
        Watch(plan.BuildTime, visit: true);
        Go("Appliquer");
        var state = State();
        var isBuilt = log.Check("fin de la construction", state == "Exécution réussie", state);
        ShowSteps(perLine: isBuilt ? 3 : 1);
        log.Check("ISO construite", machine.FileExists(plan.Iso), plan.Iso);
        ConfirmNothingLeft();
    }

    private bool IsRunning() => user.Progress("Progression de l'exécution") is not null;

    /// <summary>Attend la fin en lisant l'avancement ; au milieu, d'autres pages doivent s'ouvrir et répondre.</summary>
    private void Watch(TimeSpan limit, bool visit)
    {
        var clock = Stopwatch.StartNew();
        var (last, moves, backs) = (-1.0, 0, 0);
        var (lines, growths) = (0, 0);
        while (user.Progress("Progression de l'exécution") is { } value)
        {
            if (value < last - 0.01)
            {
                backs++;
                log.Fail("progression", $"recule de {last:0.0} à {value:0.0} %");
            }
            else if (value > last + 0.01)
            {
                Moves = ++moves;
            }

            last = value;
            if (user.Read(() => user.Has<ListBox>(Output) ? user.Count(Output) : 0) is var count && count > lines)
            {
                (lines, growths) = (count, growths + 1);
                Growths = growths;
            }

            if (visit && clock.Elapsed > plan.StopAfter)
            {
                visit = false;
                VisitWhileRunning();
            }

            if (clock.Elapsed > limit)
            {
                throw new UserException($"construction toujours en cours après {limit.TotalMinutes:0} min, à {last:0} % : {string.Join(" / ", user.Texts().Take(10))}");
            }

            Thread.Sleep(clock.Elapsed < TimeSpan.FromSeconds(30) ? 100 : 1000);
        }

        log.Check("la progression avance", moves > 1 && backs == 0, $"{moves} valeurs, {clock.Elapsed.TotalMinutes:0.0} min");
        log.Check("la sortie des commandes avance", growths > 1, $"{lines} lignes, vues en {growths} fois");
        log.Check("autres pages ouvertes pendant la construction", !visit, visit ? "construction finie avant" : null);
    }

    private void VisitWhileRunning()
    {
        log.Line("pendant la construction : " + string.Join(" / ", user.Texts().Where(t => t.Length > 2).Take(8)));
        Take("construction");
        var times = new[] { "Composants", "Services", "Réglages" }.Select(p => $"{p} {Go(p).TotalMilliseconds:0} ms").ToList();
        user.Wait("réglages", () => user.Count("Réglages") > 0);
        var all = user.Count("Réglages");
        user.Type("Rechercher", "télémétrie");
        var isFiltered = user.IsTrueWithin(() => user.Count("Réglages") is > 0 and var rows && rows < all);
        user.Type("Rechercher", string.Empty);
        log.Check("une page répond pendant la construction", isFiltered && user.IsTrueWithin(() => user.Count("Réglages") == all), string.Join(", ", times));
        Go("Appliquer");
        HasVisited = true;
    }

    /// <summary>Titre de l'exécution finie, sans sa durée.</summary>
    private string State()
    {
        string[] ends = ["Exécution réussie", "Exécution terminée avec des erreurs", "Exécution annulée", "Échec de l'exécution"];
        var texts = user.Texts();
        return ends.FirstOrDefault(e => texts.Any(t => t.StartsWith(e, StringComparison.Ordinal))) ?? "rien : " + string.Join(" / ", texts.Take(10));
    }

    /// <param name="last">Dernières lignes montrées.</param>
    /// <param name="perLine">Étapes par ligne : plusieurs quand tout va bien, une seule pour comprendre un échec.</param>
    private void ShowSteps(int last = 60, int perLine = 1)
    {
        if (user.Has<ItemsControl>("Étapes de l'exécution"))
        {
            // Avec une durée, un détail ou une erreur : les autres n'ont rien duré, ou n'ont pas eu lieu.
            log.Evidence("étapes", user.Rows("Étapes de l'exécution", 60).Where(r => r.Contains(" | ", StringComparison.Ordinal)).TakeLast(last)
                .Select(r => Short(r, perLine == 1 ? 150 : 80)).Chunk(perLine).Select(c => string.Join(" ; ", c)));
        }
    }

    // ----- f. Résultat -----

    private void ShowResult()
    {
        log.Line(string.Join(" / ", user.Texts().Take(12).Select(t => Short(t))));
        user.Click("Rapport");
        var file = machine.Opened.LastOrDefault();
        if (!log.Check("rapport ouvert", file is not null && machine.FileExists(file), file ?? "rien n'a été ouvert"))
        {
            return;
        }

        var report = machine.ReadText(file!);
        var preset = (string?)JsonNode.Parse(machine.ReadText(plan.Preset))?["name"] ?? "sans nom";
        log.Check("le rapport nomme le preset", report.Contains(preset, StringComparison.Ordinal), $"« {preset} », {report.Length} caractères");
        log.Check("aucun mot de passe dans le rapport", !report.Contains(plan.Password, StringComparison.Ordinal));
        user.Tab("Historique");
        log.Check("construction dans l'historique", user.Count("Exécutions terminées") == 1, Short(user.Rows("Exécutions terminées", 1).FirstOrDefault() ?? "vide"));
    }

    /// <summary>Images montées par une construction : la fenêtre garde ouverte, en lecture seule, celle que ses pages montrent.</summary>
    private List<string> BuildMounts() => machine.MountedImages().Where(m => !Path.GetFileName(m.TrimEnd('\\')).StartsWith("Browse", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Rien de monté, aucun programme de construction : DISM finit parfois un instant après sa réponse.</summary>
    /// <param name="isClosed">Fenêtre fermée : l'image que ses pages montraient est démontée aussi.</param>
    public void ConfirmNothingLeft(bool isClosed = false)
    {
        var limit = Stopwatch.StartNew();
        IReadOnlyList<string> mounted, tools;
        while (true)
        {
            (mounted, tools) = (isClosed ? machine.MountedImages() : BuildMounts(), machine.RunningTools());
            if ((mounted.Count == 0 && tools.Count == 0) || limit.Elapsed > TimeSpan.FromSeconds(60))
            {
                break;
            }

            Thread.Sleep(1000);
        }

        log.Check("aucune image montée, aucun programme en marche", mounted.Count + tools.Count == 0, mounted.Count + tools.Count == 0 ? null : string.Join(", ", mounted.Concat(tools)));
        var hives = machine.LoadedHives();
        log.Check("aucune ruche d'image chargée", hives.Count == 0, hives.Count == 0 ? null : string.Join(", ", hives));
    }

    // ----- g. Arrêt -----

    /// <summary>Seconde construction, arrêtée une fois l'image montée.</summary>
    private void Stop()
    {
        Go("Sortie");
        user.Type("Fichier ISO", plan.StoppedIso);
        Go("Appliquer");
        WaitForPlan();
        user.Click("Appliquer");
        user.Wait("construction en route", IsRunning, TimeSpan.FromMinutes(3));
        WaitForMount();
        dialogs.Expect("Annuler l'exécution", true);
        var clock = Stopwatch.StartNew();
        user.Click("Annuler");
        user.Wait("arrêt", () => !IsRunning(), TimeSpan.FromMinutes(15));
        var isStopped = log.Check("construction arrêtée", State() == "Exécution annulée", $"{State()}, {clock.Elapsed.TotalSeconds:0} s");
        ShowSteps(isStopped ? 2 : 60);
        ConfirmNothingLeft();
        log.Check("reprise proposée", user.Buttons.Any(b => b.StartsWith("Reprendre", StringComparison.Ordinal)), string.Join(" / ", user.Buttons));
        log.Check("pas d'ISO inachevée", !machine.FileExists(plan.StoppedIso));
    }

    private void WaitForMount()
    {
        // Sur le fil de l'essai : la question est posée à Windows, pas à la fenêtre.
        var clock = Stopwatch.StartNew();
        while (BuildMounts().Count == 0 || CurrentStep().StartsWith("Montage ", StringComparison.Ordinal))
        {
            if (clock.Elapsed > TimeSpan.FromMinutes(20) || !IsRunning())
            {
                throw new UserException($"aucune image montée par la construction après {clock.Elapsed.TotalMinutes:0.0} min : {string.Join(" / ", user.Texts().Take(8))}");
            }

            Thread.Sleep(200);
        }

        Thread.Sleep(plan.StopAfter);
        log.Line("en cours : " + string.Join(" / ", user.Texts().Where(t => t.Length > 2).Take(8)));
    }

    /// <summary>Étape en cours : le texte qui suit « Étape 7 sur 26 ». La sortie, plus bas, garde les lignes des étapes passées.</summary>
    private string CurrentStep() => user.Texts().SkipWhile(t => !t.StartsWith("Étape ", StringComparison.Ordinal)).Skip(1).FirstOrDefault() ?? string.Empty;

    /// <summary>« Reprendre » de l'historique, puis plus rien : l'appelant arrête le processus quand l'image est montée.</summary>
    public void ResumeAndLeave()
    {
        user.Resize(plan.Window);
        Go("Appliquer");
        user.Tab("Historique");
        user.Wait("construction annulée dans l'historique", () => user.Has<Button>("Reprendre"), TimeSpan.FromMinutes(1));
        log.Line(Short(user.Rows("Exécutions terminées", 1)[0]));
        // Le premier preset enregistré a gardé l'autre nom d'ISO : la reprise le dit.
        dialogs.Expect("Reprendre la construction", true);
        user.Click("Reprendre");
        user.Wait("reprise en route", IsRunning, plan.OpenTime);
        dialogs.TakeUnused();
        WaitForMount();
    }

    /// <summary>« Abandonner » d'une construction que la fin brutale du programme a interrompue.</summary>
    public void Abandon()
    {
        user.Resize(plan.Window);
        log.Check("image restée montée", BuildMounts().Count > 0, string.Join(", ", BuildMounts()));
        Go("Appliquer");
        user.Wait("construction interrompue annoncée", () => user.Has<Button>("Abandonner"), TimeSpan.FromMinutes(2));
        log.Line(user.Texts().FirstOrDefault(t => t.StartsWith("Construction interrompue", StringComparison.Ordinal)) ?? "sans date");
        dialogs.Expect("Abandonner la construction", true);
        user.Click("Abandonner");
        user.Wait("abandon fini", () => !user.Has<Button>("Abandonner"), TimeSpan.FromMinutes(10));
        ConfirmNothingLeft();
    }

    // ----- h. Fermeture -----

    /// <summary>Ferme la fenêtre comme sa croix ; l'appelant vérifie que le programme se termine.</summary>
    public void Close()
    {
        // Fermer pendant une opération demande confirmation, à juste titre : l'utilisateur attend qu'elle finisse.
        user.WaitForRest();

        // L'essai a pu laisser un preset modifié : la question est normale, et peut ne pas venir.
        dialogs.Expect("Preset non enregistré", true);
        user.CloseWindow();
        dialogs.TakeUnused();
    }

    /// <summary>Ferme la fenêtre pendant que DISM lit l'image : rien n'est demandé, et l'image se démonte une fois cette lecture finie.</summary>
    private void CloseWhileReading()
    {
        Go("Fonctionnalités");
        user.WaitForRest(plan.ReadTime);
        user.Click("Actualiser");
        log.Line(user.IsTrueWithin(() => user.Bars().Any(b => b.Value is null), TimeSpan.FromSeconds(5)) ? "lecture en cours à la fermeture" : "lecture finie avant la fermeture");
        Thread.Sleep(plan.LeaveAfter);
        dialogs.Expect("Preset non enregistré", true);
        user.CloseWindow();
        dialogs.TakeUnused();
    }

    // ----- Observer -----

    private TimeSpan Go(string page)
    {
        var time = user.GoTo(page);
        Look();
        return time;
    }

    private void Take(string name)
    {
        if (plan.Pictures is { } folder)
        {
            user.Capture(Path.Combine(folder, string.Join("-", name.Split(' ', '\'', '’')) + ".png"));
        }
    }

    private void Look()
    {
        foreach (var error in machine.TakeErrors().Distinct().Take(8))
        {
            log.Fail($"erreur relevée ({user.Page})", error);
        }

        var freezes = heart.Take();
        _freezes.AddRange(freezes);
        _stepFreezes.AddRange(freezes);
        foreach (var freeze in freezes.Where(f => f.Length - f.Machine > plan.FrozenAfter))
        {
            log.Fail("fenêtre figée", $"{freeze.Length.TotalSeconds:0.0} s ({freeze.Where})");
        }
    }

    /// <summary>Fluidité de tout le parcours et mémoire.</summary>
    public void Summarize()
    {
        using var process = Process.GetCurrentProcess();
        log.Evidence("mesures",
        [
            $"{heart.Beats} battements, {_freezes.Count} attentes de plus de {Heartbeat.Noticeable.TotalMilliseconds:0} ms, la plus longue {(_freezes.Count == 0 ? 0 : _freezes.Max(f => f.Length.TotalMilliseconds)):0} ms",
            .. _freezes.OrderByDescending(f => f.Length).Take(5).Select(f => $"{f.Length.TotalMilliseconds:0} ms : {f.Where}{(f.Machine > Heartbeat.Noticeable ? $" (ordinateur en retard de {f.Machine.TotalMilliseconds:0} ms)" : string.Empty)}"),
            $"mémoire : {process.WorkingSet64 >> 20} Mo, dont {GC.GetTotalMemory(forceFullCollection: true) >> 20} Mo d'objets ; au plus {process.PeakWorkingSet64 >> 20} Mo ; {process.HandleCount} poignées",
        ]);
        if (user.Unnamed.Count > 0)
        {
            log.Line("sans nom pour un lecteur d'écran : " + string.Join(" ; ", user.Unnamed.Take(12)));
        }
    }

    private static string Short(string text, int length = 90) => text.Length <= length ? text : text[..length] + "…";
}
