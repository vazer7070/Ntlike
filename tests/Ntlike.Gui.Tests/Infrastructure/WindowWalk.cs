using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>
/// Un seul passage sur toutes les pages, dans les scénarios de <see cref="Usual"/> : il dure plusieurs minutes et sert à <see cref="TypingTests"/> et à
/// <see cref="GestureTests"/>. Dans chaque état d'une page : saisie, choix, tri des colonnes. Les boutons viennent ensuite, page par page,
/// car ils changent ce que la fenêtre montre.
/// </summary>
internal sealed class WindowWalk
{
    /// <summary>Espaces et séparateurs : ce qu'un champ qui nettoie sa valeur à chaque frappe ferait disparaître.</summary>
    private const string Text = "ab cd, e; f";

    /// <summary>Assez haute pour que presque tous les champs d'une page soient visibles.</summary>
    private static readonly Size Tall = new(1320, 2400);

    /// <summary>Champs qui n'acceptent qu'un texte d'une autre nature.</summary>
    private static readonly Dictionary<string, string> OtherTexts = new(StringComparer.Ordinal)
    {
        ["PartitionRowViewModel.Letter"] = "E:",
    };

    /// <summary>Fenêtres secondaires, à leur rang dans la liste des scénarios.</summary>
    private const string DialogsName = "dialogues";

    /// <summary>
    /// Scénarios du passage ordinaire : ils montrent la plupart des contrôles en peu de temps. Le premier sert aussi aux raccourcis de la
    /// fenêtre. À refaire avec les lignes « OU » du journal d'un passage complet.
    /// </summary>
    private static readonly string[] Usual =
    [
        WindowKeys, "boutons-sans-droits", "modele-linux-serveur-minimal", "guide-fog", "modele-windows11-pro-allege", "installe-mettre-a-niveau", "echec", "wds",
        "langues", "recherche-echec", "linux-fichiers-recherche", "fog-import", "fog-rapports", "compositions", "retraits", "registre", "linux-bureau",
        "bureau-selection", "secureboot-ordinateurs", "liste-finie", "bureau-secrets", "reponses-xml", "fog-poste", "linux-domaine-hors-ligne", "postinstallation-options",
        "linux-systeme-erreurs", "linux-installation", DialogsName,
    ];

    /// <summary>Scénarios de plus au passage ordinaire, pour la saisie, les choix et les listes seulement : ils montrent des champs que les autres n'ont pas.</summary>
    private static readonly string[] Brief =
    [
        "guide-linux", "guide", "linux-peripheriques-erreurs", "linux-support", "fog-tache", "linux-hote-programmes", "linux-noyau", "finition", "linux-reseau",
        "integration-manuel", "fog-identite", "linux-navigateurs", "essai-reglages", "linux-sortie", "linux-paquets", "modele-kit-deploiement-reseau-winpe",
        "linux-installation-raid", "linux-scripts", "recherche-ouverte",
    ];

    /// <summary>Scénario des raccourcis de la fenêtre.</summary>
    private const string WindowKeys = "boutons";

    /// <summary>Variable <c>NTLIKE_GUI_WALK</c> : « tout », ou des scénarios (« image,vide ») pour mettre au point un essai ; vide = <see cref="Usual"/>.</summary>
    private static readonly string[] Asked = (Environment.GetEnvironmentVariable("NTLIKE_GUI_WALK") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Tous les scénarios et toutes les fenêtres secondaires : seul ce passage dit qu'un bouton n'est jamais utilisable.</summary>
    public static bool IsComplete { get; } = Asked is ["tout"];

    /// <summary>Scénarios choisis un par un : les seuils ne valent plus.</summary>
    public static bool IsPartial { get; } = Asked.Length > 0 && !IsComplete;

    /// <summary>« saisie » : tous les scénarios, sans les boutons, les touches ni les dépôts.</summary>
    public static bool IsTyping { get; } = Asked is ["saisie"];

    public static bool IsUsual => !IsComplete && !IsPartial;

    private static bool Includes(string scenario) => IsComplete || IsTyping || (IsPartial ? Asked : Usual).Contains(scenario) || IsBrief(scenario);

    private static bool IsBrief(string scenario) => IsTyping || (IsUsual && Brief.Contains(scenario));

    /// <summary>Scénarios où chaque geste est possible, notés avec le suivi du parcours : ils servent à choisir <see cref="Usual"/>.</summary>
    private static readonly SortedDictionary<string, SortedSet<string>> Places = new(StringComparer.Ordinal);

    /// <summary>Contrôles liés que le parcours a essayés : vue, type et propriété, comme dans le XAML.</summary>
    public static HashSet<string> Reached { get; } = new(StringComparer.Ordinal);

    private static readonly Lazy<WindowWalk> Done = new(() =>
    {
        var walk = new WindowWalk();
        foreach (var scenario in GuiScenario.All.Where(s => Includes(s.Name)))
        {
            WpfHost.Run(() => walk.Visit(scenario));
            if (IsBrief(scenario.Name))
            {
                walk.TraceProblems();
                continue;
            }

            for (var i = 0; i < (IsComplete ? 3 : 1) && WpfHost.Run(() => walk.Retry(scenario)); i++)
            {
            }

            walk.Buttons.GiveUp(scenario.Name);
            walk.TraceProblems();
        }

        if (Includes(DialogsName))
        {
            WpfHost.Run(() => walk.Time("boîtes", walk.Dialogs.Visit));
        }

        Console.WriteLine(walk.Summary());
        foreach (var (what, where) in Places)
        {
            Trace($"OU {what} => {string.Join(',', where)}");
        }

        foreach (var control in Reached.Order(StringComparer.Ordinal))
        {
            Trace("VU " + control);
        }

        return walk;
    });

    /// <summary>Suit le parcours dans le fichier <c>NTLIKE_GUI_WALK_LOG</c>, s'il est demandé : heure, mémoire, geste.</summary>
    public static void Trace(string text)
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_GUI_WALK_LOG") is { Length: > 0 } path)
        {
            File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.f} {GC.GetTotalMemory(false) / 1_000_000,5} / {Environment.WorkingSet / 1_000_000} Mo {text}{Environment.NewLine}");
        }
    }

    /// <summary>Note un geste possible dans ce scénario, qu'il soit essayé ou non.</summary>
    public static void Note(string what, string scenario)
    {
        if (!IsTraced)
        {
            return;
        }

        if (!Places.TryGetValue(what, out var where))
        {
            Places[what] = where = new SortedSet<string>(StringComparer.Ordinal);
        }

        where.Add(scenario);
    }

    public static void Reach(DependencyObject element, string kind, Binding? binding)
    {
        if (binding?.Path?.Path is { } path)
        {
            Reached.Add($"{ButtonAudit.ViewOf(element)} | {kind} | {path[(path.LastIndexOf('.') + 1)..]}");
        }
    }

    private static bool IsTraced { get; } = Environment.GetEnvironmentVariable("NTLIKE_GUI_WALK_LOG") is { Length: > 0 };

    private WindowWalk()
    {
        Dialogs = new DialogAudit(this);
        Lists = new ListAudit(Keys);
    }

    public static WindowWalk Everywhere => Done.Value;

    public HashSet<string> Fields { get; } = new(StringComparer.Ordinal);

    public List<string> TypingProblems { get; } = [];

    public ChoiceAudit Choices { get; } = new();

    public ButtonAudit Buttons { get; } = new();

    public SortAudit Sorts { get; } = new();

    public KeyAudit Keys { get; } = new();

    public DropAudit Drops { get; } = new();

    public ListAudit Lists { get; }

    public DialogAudit Dialogs { get; }

    /// <summary>Durée de chaque sorte de geste, pour juger ce que coûte le parcours.</summary>
    public Dictionary<string, TimeSpan> Times { get; } = new(StringComparer.Ordinal);

    /// <summary>Ce que le parcours a essayé, et ce que chaque sorte de geste a coûté.</summary>
    private string Summary() =>
        $"Parcours : {Fields.Count} champs, {Choices.Kinds.Values.Sum()} choix, {Buttons.Pressed} boutons, {Sorts.Sorted.Count} colonnes, {Keys.Shortcuts.Count} raccourcis, {Keys.DoubleClicks.Count} doubles clics, {Lists.Kinds.Values.Sum()} gestes de liste, {Keys.Stops} arrêts de Tab, {Drops.Targets.Count} zones de dépôt, {Dialogs.Opened} fenêtres. "
        + $"Processeur {Cpu.TotalSeconds:0} s, mémoire {GC.GetTotalMemory(false) / 1_000_000} Mo au plus {_peak} Mo, {Environment.WorkingSet / 1_000_000} Mo avec le système. "
        + string.Join(", ", Times.OrderByDescending(t => t.Value).Select(t => $"{t.Key} {t.Value.TotalSeconds:0} s ({Processor.GetValueOrDefault(t.Key).TotalSeconds:0} s)"));

    /// <summary>Temps de processeur de chaque sorte de geste : il ne dépend pas de ce que fait le reste de la machine.</summary>
    private Dictionary<string, TimeSpan> Processor { get; } = new(StringComparer.Ordinal);

    private static TimeSpan Cpu => System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;

    private long _peak;

    private int _shown;

    /// <summary>Ce que le dernier scénario a relevé : le journal le garde si le parcours est coupé.</summary>
    private void TraceProblems()
    {
        var problems = new[] { TypingProblems, Choices.Problems, Buttons.Problems, Sorts.Problems, Keys.Problems, Drops.Problems, Lists.Problems }.SelectMany(p => p).ToList();
        foreach (var problem in problems.Count > _shown ? problems.Where(_traced.Add) : [])
        {
            Trace("PROBLEME " + problem.ReplaceLineEndings(" // "));
        }

        _shown = problems.Count;
    }

    private readonly HashSet<string> _traced = new(StringComparer.Ordinal);

    /// <summary>La fenêtre précédente a des finaliseurs : deux passages.</summary>
    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private void Visit(GuiScenario scenario)
    {
        _peak = Math.Max(_peak, GC.GetTotalMemory(false) / 1_000_000);
        Trace("scénario " + scenario.Name);

        Collect();
        using var doubles = new GestureDoubles();
        using var session = new GuiSession(doubles.Protect(scenario), Tall);
        var pages = session.Host.Main.VisiblePages.Where(scenario.Concerns).ToList();
        var waiting = new List<(PageViewModel Page, int Tab)>();
        var isBrief = IsBrief(scenario.Name);
        foreach (var page in pages)
        {
            var name = GuiSession.ShortName(page);
            var (watch, cpu) = (System.Diagnostics.Stopwatch.StartNew(), Cpu);
            foreach (var report in session.Show(page, audit: false))
            {
                Trace($"{scenario.Name} {report.Name}");
                Times["affichage"] = Times.GetValueOrDefault("affichage") + watch.Elapsed;
                Processor["affichage"] = Processor.GetValueOrDefault("affichage") + Cpu - cpu;

                if (isBrief)
                {
                    TypeAndChoose(session, scenario, report, name);
                    if (!scenario.StaysBusy)
                    {
                        Time("listes", () => Lists.TryAll(session, page, report.Tab, scenario.Name, doubles, () => TypeAndChoose(session, scenario, report, name)));
                    }

                    session.Return(page, report.Tab);
                    TypingProblems.AddRange(session.TakeExceptions().Select(e => $"{report.Name} ({scenario.Name}) : {e}"));
                    watch.Restart();
                    cpu = Cpu;
                    continue;
                }

                // La saisie peut griser un bouton, comme « Importer » : il sera actionné dans une fenêtre neuve.
                Time("boutons", () => Buttons.Look(session.Window, name, scenario.Name));

                // Une touche peut fermer le panneau que le scénario montre : ses champs passent avant, et ce qu'elle ouvre après.
                TypeAndChoose(session, scenario, report, name);
                session.Return(page, report.Tab);
                TypingProblems.AddRange(session.TakeExceptions().Select(e => $"{report.Name} ({scenario.Name}) : {e}"));

                // Un nombre refuse les lettres : WPF l'écrit, et ce n'est pas un problème de la suite.
                session.TakeProblems();
                if (!scenario.StaysBusy)
                {
                    Time("tris", () => Sorts.SortAll(session, name, scenario.Name));
                    Time("tabulation", () => Keys.WalkTabs(session, session.FindView(page)!, name, scenario.Name));

                    // Avant les touches : Entrée ouvre un détail à la place de la liste, et Échap ferme un panneau.
                    Time("listes", () => Lists.TryAll(session, page, report.Tab, scenario.Name, doubles, () => TypeAndChoose(session, scenario, report, name)));
                    session.Return(page, report.Tab);
                    Time("doubles clics", () => Keys.DoubleClickAll(session, name, scenario.Name, doubles));
                    Time("touches", () => Keys.PressAll(session, page, report.Tab, scenario.Name));
                }

                session.Return(page, report.Tab);
                TypeAndChoose(session, scenario, report, name);
                session.Return(page, report.Tab);
                TypingProblems.AddRange(session.TakeExceptions().Select(e => $"{report.Name} ({scenario.Name}) : {e}"));
                if ((Buttons.Look(session.Window, name, scenario.Name) | Drops.Look(session, name, scenario.Name)) && !waiting.Contains((page, report.Tab)))
                {
                    waiting.Add((page, report.Tab));
                }

                watch.Restart();
                cpu = Cpu;
            }
        }

        // La page « Image source » ferme ou remplace l'image que les autres modifient : elle passe après elles.
        foreach (var (page, tab) in waiting.OrderBy(w => w.Page is SourceViewModel))
        {
            Time("boutons", () => Buttons.PressAll(session, page, tab, scenario.Name, doubles));
        }

        foreach (var (page, tab) in waiting)
        {
            Time("dépôts", () => Drops.DropAll(session, page, tab, scenario.Name, doubles));
        }

        if (scenario.Name == WindowKeys)
        {
            Time("touches", () => Keys.PressWindow(session, scenario.Name));
        }
    }

    /// <summary>Un bouton a pu en faire disparaître d'autres, comme « Actualiser » : ceux-là sont actionnés dans une fenêtre neuve.</summary>
    /// <returns>Vrai si une fenêtre de plus peut servir : il en manque encore, mais moins.</returns>
    private bool Retry(GuiScenario scenario)
    {
        if (scenario.StaysBusy || Buttons.MissedPages(scenario.Name) is not { Count: > 0 } missed)
        {
            return false;
        }

        var before = Buttons.Missed.Count();
        using var doubles = new GestureDoubles();
        using var session = new GuiSession(doubles.Protect(scenario), Tall);
        var pages = session.Host.Main.VisiblePages.Where(scenario.Concerns).ToList();
        pages = pages.Where((p, i) => missed.Contains(GuiSession.ShortName(p)) || (i == 0 && missed.Contains("Fenêtre"))).ToList();
        foreach (var page in pages)
        {
            foreach (var report in session.Show(page, audit: false))
            {
                Time("boutons", () => Buttons.PressMissed(session, page, report.Tab, scenario.Name, doubles));
                session.Return(page, report.Tab);
            }
        }

        foreach (var page in pages.Where(_ => Buttons.MissedPages(scenario.Name).Count > 0))
        {
            foreach (var report in session.Show(page, audit: false))
            {
                session.Return(page, report.Tab);
                if (Buttons.MissedPages(scenario.Name).Count > 0)
                {
                    Time("boutons", () => Buttons.PressAll(session, page, report.Tab, scenario.Name, doubles, isAgain: true));
                }
            }
        }

        return Buttons.Missed.Count() < before && Buttons.MissedPages(scenario.Name).Count > 0;
    }

    private void TypeAndChoose(GuiSession session, GuiScenario scenario, PageReport report, string page)
    {
        Time("saisie", TypeAll);
        Time("choix", () => Choices.TryAll(session.Window, page, scenario.Name, TypeAll));

        void TypeAll() => this.TypeAll(session.Window, report.Name, scenario.Name);
    }

    private void Time(string kind, Action action)
    {
        var (watch, cpu) = (System.Diagnostics.Stopwatch.StartNew(), Cpu);
        try
        {
            action();
        }
        catch (Exception exception)
        {
            // Le reste du parcours sert encore ; l'essai des boutons échoue avec ce détail.
            Buttons.Problems.Add($"{kind} : {exception}");
        }

        Times[kind] = Times.GetValueOrDefault(kind) + watch.Elapsed;
        Processor[kind] = Processor.GetValueOrDefault(kind) + Cpu - cpu;
        if (watch.Elapsed.TotalSeconds > 0.5)
        {
            Trace($"    {kind} : {watch.Elapsed.TotalSeconds:0.0} s");
        }
    }

    /// <summary>Tape dans chaque champ de la fenêtre qui ne l'a pas encore été.</summary>
    public void TypeAll(Window window, string place, string scenario)
    {
        foreach (var box in FieldsOf(window).ToList())
        {
            if (Describe(box) is not { } field)
            {
                continue;
            }

            Note("champ " + field.Key, scenario);
            Reach((DependencyObject?)(box.TemplatedParent as ComboBox) ?? box, box.TemplatedParent is ComboBox ? nameof(ComboBox) : nameof(TextBox), field.Binding);
            if (!Fields.Add(field.Key) || !box.IsVisible)
            {
                continue;
            }

            var before = box.Text;
            var text = OtherTexts.GetValueOrDefault(field.Property, Text);
            Type(box, text);

            // Une liste modifiable complète la saisie avec la casse de ses éléments.
            if (!string.Equals(box.Text, text, box.TemplatedParent is ComboBox ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                TypingProblems.Add($"{place} ({scenario}), « {field.Label} », {field.Property} : « {text} » devient « {box.Text} »");
            }

            box.Text = before;
        }
    }

    /// <summary>Champs modifiables visibles, celui d'une liste modifiable compris.</summary>
    public static IEnumerable<TextBox> FieldsOf(Window window) =>
        LayoutAudit.VisibleElements(window).OfType<TextBox>().Where(b => b is { IsEnabled: true, IsReadOnly: false });

    /// <summary>Propriété liée et libellé, ou null si le champ n'est pas lié.</summary>
    private static (string Key, string Property, string Label, Binding Binding)? Describe(TextBox box)
    {
        var owner = box.TemplatedParent as ComboBox;
        var binding = owner is null
            ? BindingOperations.GetBindingExpression(box, TextBox.TextProperty)
            : BindingOperations.GetBindingExpression(owner, ComboBox.TextProperty);
        if (binding?.ResolvedSource is not { } source)
        {
            return null;
        }

        var property = $"{source.GetType().Name}.{binding.ResolvedSourcePropertyName}";
        var label = AutomationProperties.GetName((DependencyObject?)owner ?? box);
        return ($"{property}|{label}", property, label, binding.ParentBinding);
    }

    /// <summary>
    /// Remplace le texte par une frappe caractère par caractère ; la liaison peut le réécrire à chaque fois. Une pause après une espace laisse
    /// à une liaison différée le temps d'écrire.
    /// </summary>
    public static void Type(TextBox box, string text)
    {
        var binding = box.TemplatedParent is ComboBox owner ? BindingOperations.GetBinding(owner, ComboBox.TextProperty) : BindingOperations.GetBinding(box, TextBox.TextProperty);
        var pause = binding is { Delay: > 0 and var delay } ? TimeSpan.FromMilliseconds(delay + 50) : TimeSpan.Zero;
        box.Focus();
        box.Text = string.Empty;
        foreach (var character in text)
        {
            box.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, box, character.ToString()))
            {
                RoutedEvent = TextCompositionManager.TextInputEvent,
            });
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.Background);
            if (character == ' ' && pause > TimeSpan.Zero)
            {
                WpfHost.Pump(pause);
            }
        }
    }
}
