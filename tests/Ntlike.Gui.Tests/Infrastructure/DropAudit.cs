using System.Reflection;
using System.Windows;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Desktop;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>
/// Dépose un fichier, un dossier, plusieurs fichiers puis un texte sur chaque élément qui les attend, avec les événements de WPF.
/// Un fichier accepté change quelque chose ; un texte ne change rien ; aucun ne lève d'exception.
/// </summary>
internal sealed class DropAudit
{
    private static readonly ConstructorInfo Arguments = typeof(DragEventArgs).GetConstructor(
        BindingFlags.Instance | BindingFlags.NonPublic,
        [typeof(IDataObject), typeof(DragDropKeyStates), typeof(DragDropEffects), typeof(DependencyObject), typeof(Point)])!;

    /// <summary>Ce que l'utilisateur prend dans l'Explorateur.</summary>
    private static readonly (string Name, object Data)[] Loads =
    [
        ("un fichier inconnu", new[] { @"C:\Dépôt\notes.xyz" }),
        ("un fichier", new[] { @"C:\Dépôt\outil.msi" }),
        ("un dossier", new[] { @"C:\Dépôt\Pilotes" }),
        ("plusieurs", new[] { "a.exe", "b.appx", "c.msu", "d.ps1", "e.cer", "f.inf", "g.ttf", "h.snap", "i.xml", "Dossier" }.Select(n => @"C:\Dépôt\" + n).ToArray()),
        ("un preset", new[] { @"C:\Dépôt\poste.ntlike.json" }),
        ("une image", new[] { SampleImage.InstallImage }),
        ("un paquet Linux", new[] { @"C:\Dépôt\outil.deb", @"C:\Dépôt\outil.sh" }),
        ("un texte", "ab cd"),
    ];

    /// <summary>Une vue commune à plusieurs listes : la première les essaie tous, les suivantes ceux-ci.</summary>
    private static readonly string[] Few = ["plusieurs", "un texte"];

    private readonly HashSet<string> _tried = new(StringComparer.Ordinal);
    private readonly HashSet<string> _views = new(StringComparer.Ordinal);

    /// <summary>Éléments essayés, avec ce qu'ils ont accepté.</summary>
    public Dictionary<string, List<string>> Targets { get; } = new(StringComparer.Ordinal);

    public List<string> Problems { get; } = [];

    /// <summary>Vrai si un élément affiché attend un dépôt et n'a pas été essayé.</summary>
    public bool Look(GuiSession session, string page, string scenario)
    {
        ArgumentNullException.ThrowIfNull(session);
        var targets = Find(session.Window, page).ToList();
        targets.ForEach(t => WindowWalk.Note("dépôt " + t.Key, scenario));
        return targets.Exists(t => !_tried.Contains(t.Key));
    }

    public void DropAll(GuiSession session, PageViewModel page, int tab, string scenario, GestureDoubles doubles)
    {
        ArgumentNullException.ThrowIfNull(session);
        var name = GuiSession.ShortName(page);
        while (true)
        {
            session.GoTo(page, tab);
            if (Find(session.Window, name).FirstOrDefault(t => !_tried.Contains(t.Key)) is not { Element: { } } target)
            {
                return;
            }

            _tried.Add(target.Key);
            var accepted = Targets[target.Key] = [];
            var isKnown = !_views.Add(ButtonAudit.ViewOf(target.Element) + target.Element.Name);
            foreach (var (kind, data) in Loads.Where(l => !isKnown || Few.Contains(l.Name)))
            {
                session.GoTo(page, tab);
                if (Find(session.Window, name).FirstOrDefault(t => t.Key == target.Key).Element is not { } element)
                {
                    break;
                }

                if (Drop(session, element, data, $"{target.Key}, {kind} [{scenario}]", doubles))
                {
                    accepted.Add(kind);
                }
            }

            if (accepted.Count == 0)
            {
                Problems.Add($"{target.Key} [{scenario}] : aucun dépôt n'a d'effet");
            }
        }
    }

    /// <summary>Une fenêtre secondaire qui attend un dépôt : elle prend une image, ou son curseur l'interdit ; un texte ne change rien.</summary>
    public void DropOn(Window window, string state)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!window.AllowDrop)
        {
            return;
        }

        var place = $"{window.GetType().Name} | {state}";
        var accepted = Targets[place] = [];

        // L'image en dernier : la fenêtre la lit encore un instant après le dépôt.
        foreach (var (kind, data) in Loads.Where(l => l.Name is "une image" or "un texte").OrderBy(l => l.Name == "une image"))
        {
            var before = ButtonAudit.Picture(string.Empty);
            var load = data is string text ? new DataObject(DataFormats.UnicodeText, text) : new DataObject(DataFormats.FileDrop, data);
            var over = Raise(window, load, DragDrop.PreviewDragOverEvent, DragDrop.DragOverEvent);
            var isPromised = over is { Handled: true, Effects: not DragDropEffects.None };
            if (over.Handled && !isPromised)
            {
                continue;
            }

            Raise(window, load, DragDrop.PreviewDropEvent, DragDrop.DropEvent);
            var hasEffect = WpfHost.PumpWhile(() => ButtonAudit.Picture(string.Empty) == before, TimeSpan.FromMilliseconds(isPromised ? 2000 : 30));
            if (hasEffect != isPromised)
            {
                Problems.Add($"{place}, {kind} : {(hasEffect ? "le dépôt change la fenêtre" : "le dépôt n'a pas d'effet")}");
            }

            if (hasEffect)
            {
                accepted.Add(kind);
            }
        }
    }

    private bool Drop(GuiSession session, UIElement element, object data, string place, GestureDoubles doubles)
    {
        session.TakeProblems();
        var before = ButtonAudit.Picture(session, doubles);
        var preset = session.Json();
        var load = data is string text ? new DataObject(DataFormats.UnicodeText, text) : new DataObject(DataFormats.FileDrop, data);
        var over = Raise(element, load, DragDrop.PreviewDragOverEvent, DragDrop.DragOverEvent);
        if (data is string && over.Effects != DragDropEffects.None)
        {
            Problems.Add($"{place} : le curseur promet un dépôt");
        }

        // Windows n'envoie pas de dépôt quand le curseur l'interdit ; un lecteur tiers le pourrait.
        Raise(element, load, DragDrop.PreviewDropEvent, DragDrop.DropEvent);
        WpfHost.Pump(TimeSpan.FromMilliseconds(20));
        if (!session.Wait(session.Host.Main.SelectedPage!))
        {
            Problems.Add($"{place} : le travail n'est pas fini après 10 s");
        }

        var hasEffect = ButtonAudit.Picture(session, doubles) != before;
        if (hasEffect && (data is string || over.Effects == DragDropEffects.None))
        {
            Problems.Add($"{place} : le dépôt change la page");
        }

        // Un message qui nomme le fichier refusé est une réponse ; une exception ou une liaison rompue n'en est pas une.
        Problems.AddRange(session.TakeProblems().Where(p => !p.StartsWith("message d'erreur", StringComparison.Ordinal) && !p.StartsWith("journal : ", StringComparison.Ordinal)).Select(p => $"{place} : {p}"));
        session.Undo(preset);
        Problems.AddRange(session.TakeProblems().Select(p => $"{place}, puis « Annuler » : {p}"));
        return hasEffect;
    }

    private static DragEventArgs Raise(UIElement element, IDataObject data, RoutedEvent preview, RoutedEvent main)
    {
        var arguments = (DragEventArgs)Arguments.Invoke([data, DragDropKeyStates.LeftMouseButton, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link, element, new Point(5, 5)]);
        arguments.Effects = DragDropEffects.Copy;
        arguments.RoutedEvent = preview;
        element.RaiseEvent(arguments);
        if (!arguments.Handled)
        {
            arguments.RoutedEvent = main;
            element.RaiseEvent(arguments);
        }

        return arguments;
    }

    /// <summary>Éléments écrits avec <c>AllowDrop</c> ; un champ de texte l'a de lui-même.</summary>
    private static IEnumerable<(string Key, FrameworkElement Element)> Find(DependencyObject root, string page) =>
        LayoutAudit.VisibleElements(root).OfType<FrameworkElement>()
            .Where(e => e.AllowDrop && e is not System.Windows.Controls.Primitives.TextBoxBase and not System.Windows.Controls.PasswordBox
                && DependencyPropertyHelper.GetValueSource(e, UIElement.AllowDropProperty).BaseValueSource is not (BaseValueSource.Default or BaseValueSource.Inherited))
            .Select(e => ($"{(e is Window ? "Fenêtre" : page)} | {ButtonAudit.ViewOf(e)} | {(e.DataContext is AdditionListViewModel list ? list.Title : e.Name.Length > 0 ? e.Name : e.GetType().Name)}", e)).ToList();
}
