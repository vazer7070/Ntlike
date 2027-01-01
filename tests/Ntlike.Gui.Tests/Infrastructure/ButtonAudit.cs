using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.ViewModels;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>
/// Actionne les boutons, liens et entrées de menu affichés, par leur <see cref="AutomationPeer"/>, et relève ce qui en sort : erreur, travail
/// sans fin, aucun effet. Il retient aussi les boutons jamais utilisables, et ceux qui restent gris alors que leur commande est possible.
/// </summary>
internal sealed partial class ButtonAudit
{
    /// <summary>Scénarios où un bouton qui ne change rien est essayé.</summary>
    private const int MaximumAttempts = 3;

    /// <summary>Un libellé qui compte ses clics donnerait sans fin un nouveau bouton.</summary>
    private const int MaximumPresses = 150;

    /// <summary>Ce qu'attendent les champs « Ajouter » : un nom, un chemin, une langue, une adresse, un nombre.</summary>
    private static readonly string[] Samples = ["essai", @"C:\Dépôt\outil.msi", "/usr/share/essai", "it-IT", "https://exemple.fr/image.iso", "12"];

    /// <summary>Boutons essayés à la suite de celui qui les a fait apparaître.</summary>
    private const int MaximumRevealed = 12;

    private HashSet<string>? _again;

    private bool _isRevealed;
    private HashSet<string> _before = [];
    private readonly HashSet<string> _menus = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Known> _known = new(StringComparer.Ordinal);

    /// <summary>Boutons vus, par vue et commande ; vrai dès que l'un d'eux a été utilisable.</summary>
    public Dictionary<(string View, string Command), bool> Commands { get; } = [];

    /// <summary>Erreurs, travaux sans fin et boutons restés gris.</summary>
    public List<string> Problems { get; } = [];

    /// <summary>Boutons qui n'ont rien changé : clé, puis scénario.</summary>
    public Dictionary<string, string> WithoutEffect { get; } = new(StringComparer.Ordinal);

    /// <summary>Boutons actionnés.</summary>
    public int Pressed { get; private set; }

    /// <summary>Boutons vus, jamais utilisables.</summary>
    public IEnumerable<string> NeverEnabled => _known.Values.Where(k => !k.WasEnabled).Select(k => $"{k.Key} [{k.Place}]");

    /// <summary>Boutons utilisables que le parcours a perdus de vue avant de les essayer.</summary>
    public IEnumerable<string> Missed => _known.Values.Where(k => k.WasEnabled && IsLost(k)).Select(k => $"{k.Key} [{k.Place}]");

    /// <summary>Pages où ce scénario a montré un bouton utilisable que rien n'a encore essayé : un autre l'a fait disparaître.</summary>
    public IReadOnlyList<string> MissedPages(string scenario) =>
        _known.Values.Where(k => k.EnabledIn == scenario && k.Searches < MaximumSearches && IsLost(k)).Select(k => k.Key[..k.Key.IndexOf(" | ", StringComparison.Ordinal)]).Distinct().ToList();

    /// <summary>Scénarios où un bouton perdu de vue est cherché dans une fenêtre neuve.</summary>
    private static int MaximumSearches => WindowWalk.IsComplete ? 5 : 1;

    /// <summary>Une fenêtre neuve n'a pas suffi : trop de scénarios n'en rouvriront pas une pour les mêmes boutons.</summary>
    public void GiveUp(string scenario)
    {
        foreach (var button in _known.Values.Where(k => k.EnabledIn == scenario && IsLost(k)))
        {
            button.Searches++;
            WindowWalk.Trace($"{scenario} introuvable dans une fenêtre neuve : {button.Key}");
        }
    }

    /// <summary>Jamais essayé, sous ce nom ni sous un autre : « Monter une édition » porte celui de l'édition.</summary>
    private bool IsLost(Known button) => button.Attempts == 0 && !_known.Values.Any(k => k.Attempts > 0 && k.Gesture == button.Gesture);

    /// <summary>Retient les boutons affichés.</summary>
    /// <returns>Vrai si l'un d'eux, utilisable, n'a pas encore été essayé.</returns>
    public bool Look(DependencyObject root, string page, string scenario)
    {
        var isUntried = false;
        foreach (var button in Buttons(root))
        {
            var known = Remember(button, page, scenario);
            isUntried |= button.IsEnabled ? known.IsToTry(scenario) : known.IsToFill(scenario);
        }

        return isUntried;
    }

    /// <summary>Actionne tout ce que l'état affiché montre et qui ne l'a pas encore été, le plus destructeur en dernier.</summary>
    /// <param name="page">Page à remontrer quand un bouton en ouvre une autre.</param>
    /// <param name="tab">Rang de son onglet.</param>
    /// <param name="isAgain">Vrai pour actionner aussi ceux qui l'ont déjà été, tant qu'il en manque : c'est un autre bouton qui fait paraître celui-là.</param>
    public void PressAll(GuiSession session, PageViewModel page, int tab, string scenario, GestureDoubles doubles, bool isAgain = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(page);
        _again = isAgain ? new(StringComparer.Ordinal) : null;
        PressEnabled(session, page, tab, scenario, doubles);

        // « Monter » attend une autre ligne que la première.
        if (SelectLast(session))
        {
            PressEnabled(session, page, tab, scenario, doubles);
        }

        PressFilled(session, page, tab, scenario, doubles);
        PressMenus(session, page, scenario, doubles);
    }

    private void PressEnabled(GuiSession session, PageViewModel page, int tab, string scenario, GestureDoubles doubles)
    {
        var name = GuiSession.ShortName(page);
        for (var i = 0; i < MaximumPresses && (_again is null || MissedPages(scenario).Count > 0); i++)
        {
            session.GoTo(page, tab);
            var next = Buttons(session.Window).Where(b => b.IsEnabled)
                .Select(b => (Button: b, Known: Remember(b, name, scenario)))
                .Where(b => b.Known.IsToTry(scenario) || (_again is not null && Danger(b.Known.Name) < 2 && !_again.Contains(b.Known.Key)))
                .OrderBy(b => _again is not null && b.Known.Attempts > 0).ThenBy(b => Danger(b.Known.Name)).FirstOrDefault();
            if (next.Button is null)
            {
                break;
            }

            next.Known.Count(scenario);
            _again?.Add(next.Known.Key);
            WindowWalk.Trace($"{scenario} {name} {tab} {next.Known.Key}");
            Press(session, page, tab, next.Button, next.Known, scenario, doubles);
        }
    }

    /// <summary>Actionne, avant tout autre, les boutons que le premier passage a perdus de vue.</summary>
    public void PressMissed(GuiSession session, PageViewModel page, int tab, string scenario, GestureDoubles doubles)
    {
        ArgumentNullException.ThrowIfNull(session);
        var name = GuiSession.ShortName(page);
        while (Buttons(session.Window).Where(b => b.IsEnabled).Select(b => (Button: b, Known: Remember(b, name, scenario))).FirstOrDefault(b => IsLost(b.Known)) is { Button: { } button, Known: var known })
        {
            known.Count(scenario);
            WindowWalk.Trace($"{scenario} {name} {tab} {known.Key}");
            Press(session, page, tab, button, known, scenario, doubles);
            session.GoTo(page, tab);
        }
    }

    /// <summary>« Ajouter » attend un texte ou une ligne cochée : le champ voisin est rempli, ou une ligne cochée, puis le bouton actionné.</summary>
    private void PressFilled(GuiSession session, PageViewModel page, int tab, string scenario, GestureDoubles doubles)
    {
        var name = GuiSession.ShortName(page);
        for (var i = 0; i < MaximumPresses; i++)
        {
            session.GoTo(page, tab);
            var next = Buttons(session.Window).Where(b => !b.IsEnabled).Select(b => (Button: b, Known: Remember(b, name, scenario)))
                .FirstOrDefault(b => b.Known.IsToFill(scenario));
            if (next.Button is null)
            {
                break;
            }

            next.Known.CountFill(scenario);
            if ((FieldBeside(next.Button) is { } box && Fill(box, () => next.Button.IsEnabled)) || TickBeside(next.Button))
            {
                Remember(next.Button, name, scenario);
                next.Known.Count(scenario);
                Press(session, page, tab, next.Button, next.Known, scenario, doubles);
            }
        }
    }

    /// <summary>Menus du clic droit.</summary>
    private void PressMenus(GuiSession session, PageViewModel page, string scenario, GestureDoubles doubles)
    {
        var name = GuiSession.ShortName(page);
        foreach (var element in LayoutAudit.VisibleElements(session.Window).OfType<FrameworkElement>()
            .Where(e => e.ContextMenu is { } menu && BindingOperations.GetBindingExpressionBase(e, FrameworkElement.ContextMenuProperty) is null
                && _menus.Add($"{name} | {ViewOf(e)} | {string.Join('|', menu.Items.OfType<MenuItem>().Select(CommandOf))}")).ToList())
        {
            PressMenu(session, page, 0, scenario, doubles, () =>
            {
                var menu = element.ContextMenu!;
                menu.PlacementTarget = element;
                menu.IsOpen = true;
                Settle();
                return menu;
            });
            CloseMenus();
        }
    }

    /// <summary>Actionne ce que montre une boîte de dialogue ouverte, jusqu'à ce qu'elle se ferme.</summary>
    /// <param name="outside">Ce que la boîte demande au reste du programme.</param>
    /// <returns>Vrai s'il reste des boutons à essayer : la boîte est à rouvrir.</returns>
    public bool PressDialog(Window window, string name, Func<string> outside, Func<IEnumerable<string>> problems)
    {
        ArgumentNullException.ThrowIfNull(window);
        while (window.IsVisible)
        {
            Look(window, window.GetType().Name, name);
            var next = Buttons(window).Where(b => b.IsEnabled).Select(b => (Button: b, Known: Remember(b, window.GetType().Name, name)))
                .Where(b => b.Known.IsToTry(name)).OrderBy(b => Danger(b.Known.Name)).FirstOrDefault();
            if (next.Button is null)
            {
                return false;
            }

            next.Known.Count(name);
            Pressed++;
            var before = Picture(outside());
            Invoke(next.Button);
            WpfHost.Pump(TimeSpan.FromMilliseconds(30));
            Problems.AddRange(problems().Select(p => $"{next.Known.Key} [{name}] : {p}"));
            if (window.IsVisible && next.Button is Button { IsCancel: true })
            {
                // La fenêtre n'est pas modale ici : ShowDialog la fermerait par ce bouton, sauf refus de l'une de ses parties.
                window.Close();
            }

            Judge(next.Known, name, !window.IsVisible || Picture(outside()) != before);
        }

        return true;
    }

    /// <summary>Nom du bouton, tel qu'un lecteur d'écran ou l'œil le lit.</summary>
    public static string NameOf(FrameworkElement element)
    {
        if (AutomationProperties.GetName(element) is { Length: > 0 } label)
        {
            return label;
        }

        var text = element switch
        {
            HeaderedItemsControl { Header: string header } => header,
            ContentControl { Content: string content } => content,
            _ => string.Join(' ', LayoutAudit.VisibleElements(element).OfType<TextBlock>().Select(t => t.Text)),
        };
        return text.Any(char.IsLetter) ? text : element.ToolTip as string ?? text;
    }

    /// <summary>Commande liée, sans le chemin qui y mène ; le nom du bouton s'il n'en a pas.</summary>
    private static string CommandOf(FrameworkElement button)
    {
        var property = button is MenuItem ? MenuItem.CommandProperty : ButtonBase.CommandProperty;
        return BindingOperations.GetBindingExpression(button, property)?.ParentBinding.Path?.Path is { } path ? path[(path.LastIndexOf('.') + 1)..]
            : button is ButtonBase { Command: RoutedCommand routed } ? routed.Name
            : "clic " + (button.Name.Length > 0 ? button.Name : NameOf(button));
    }

    private void Press(GuiSession session, PageViewModel page, int tab, FrameworkElement button, Known known, string scenario, GestureDoubles doubles)
    {
        var place = $"{known.Key} [{scenario}]";
        var command = (button as ButtonBase)?.Command ?? (button as MenuItem)?.Command;
        session.TakeProblems();
        var preset = session.Json();
        var before = Picture(session, doubles);
        if (!_isRevealed)
        {
            _before = Buttons(session.Window).Where(b => b.IsEnabled).Select(b => KeyOf(b, GuiSession.ShortName(page))).ToHashSet(StringComparer.Ordinal);
        }

        Pressed++;
        try
        {
            Invoke(button);
        }
        catch (Exception exception) when (exception is InvalidOperationException or TargetInvocationException or ElementNotEnabledException)
        {
            Problems.Add($"{place} : {exception.GetBaseException().Message}");
            return;
        }

        Settle();
        if (!session.Wait(page, () => command is IAsyncRelayCommand { IsRunning: true }))
        {
            Problems.Add($"{place} : le travail n'est pas fini après 10 s");
            (command as IAsyncRelayCommand)?.Cancel();
            session.Wait(page);
        }

        Settle();
        var after = Picture(session, doubles);
        var problems = session.TakeProblems();
        Problems.AddRange(problems.Select(p => $"{place} : {p}"));
        known.IsRefused = problems.Count > 0;
        if (OpenMenus() is [var opened, ..])
        {
            PressMenu(session, page, tab, scenario, doubles, () => opened.IsOpen ? opened : Reopen(session, page, tab, button, known, scenario));
            known.HasGrayEntries = opened.Items.OfType<MenuItem>().Any(e => !Remember(e, GuiSession.ShortName(page), scenario).WasEnabled);
            CloseMenus();
        }

        Look(session.Window, GuiSession.ShortName(session.Host.Main.SelectedPage ?? page), scenario);
        Judge(known, scenario, before != after);
        PressRevealed(session, page, tab, scenario, doubles);
        Restore(session, preset, place);
    }

    /// <summary>Boutons qui n'existent que grâce au précédent : une ligne ajoutée, un plan calculé. « Annuler » les ferait disparaître.</summary>
    private void PressRevealed(GuiSession session, PageViewModel page, int tab, string scenario, GestureDoubles doubles)
    {
        if (_isRevealed || session.Host.Main.SelectedPage != page)
        {
            return;
        }

        _isRevealed = true;
        for (var i = 0; i < MaximumRevealed; i++)
        {
            session.Return(page, tab);
            var next = Buttons(session.Window).Where(b => b.IsEnabled && !_before.Contains(KeyOf(b, GuiSession.ShortName(page))))
                .Select(b => (Button: b, Known: Remember(b, GuiSession.ShortName(page), scenario)))
                .Where(b => b.Known.IsToTry(scenario)).OrderBy(b => Danger(b.Known.Name)).FirstOrDefault();
            if (next.Button is null)
            {
                break;
            }

            next.Known.Count(scenario);
            WindowWalk.Trace($"{scenario} {GuiSession.ShortName(page)} {tab} + {next.Known.Key}");
            Press(session, page, tab, next.Button, next.Known, scenario, doubles);
        }

        _isRevealed = false;
    }

    private void Judge(Known known, string scenario, bool hasEffect)
    {
        known.HasEffect |= hasEffect;
        if (known.HasEffect)
        {
            WithoutEffect.Remove(known.Key);
        }
        else
        {
            WithoutEffect.TryAdd(known.Key, scenario);
        }
    }

    /// <summary>Entrées d'un menu, rouvert après chacune : elle le ferme.</summary>
    private void PressMenu(GuiSession session, PageViewModel page, int tab, string scenario, GestureDoubles doubles, Func<ContextMenu?> open)
    {
        for (var i = 0; i < MaximumPresses && open() is { } menu; i++)
        {
            var next = menu.Items.OfType<MenuItem>().Where(e => e.IsVisible)
                .Select(e => (Item: e, Known: Remember(e, GuiSession.ShortName(page), scenario))).ToList()
                .Where(e => e.Item.IsEnabled && e.Known.IsToTry(scenario)).OrderBy(e => Danger(e.Known.Name)).FirstOrDefault();
            if (next.Item is null)
            {
                return;
            }

            next.Known.Count(scenario);
            Press(session, page, tab, next.Item, next.Known, scenario, doubles);
        }
    }

    private static ContextMenu? Reopen(GuiSession session, PageViewModel page, int tab, FrameworkElement button, Known known, string scenario)
    {
        session.GoTo(page, tab);
        var again = button.IsVisible && button.IsEnabled ? button : null;
        if (again is null)
        {
            WindowWalk.Trace($"{scenario} menu perdu : {known.Key}");
            return null;
        }

        Invoke(again);
        Settle();
        return OpenMenus().FirstOrDefault();
    }

    /// <summary>Choisit la dernière ligne des listes affichées, sauf celle des pages ; faux si aucune n'a deux lignes.</summary>
    private static bool SelectLast(GuiSession session)
    {
        var changed = false;
        foreach (var list in LayoutAudit.VisibleElements(session.Window).OfType<Selector>().Where(l => l is DataGrid or ListBox && l.SelectedItem is not PageViewModel).ToList())
        {
            // Le choix précédent a pu refaire cette liste.
            if (list is { IsVisible: true, IsEnabled: true, Items.Count: > 1 } && list.SelectedIndex != list.Items.Count - 1)
            {
                list.SelectedIndex = list.Items.Count - 1;
                Settle();
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>Champ modifiable le plus proche, vide de préférence.</summary>
    private static TextBox? FieldBeside(DependencyObject button)
    {
        var parent = VisualTreeHelper.GetParent(button);
        for (var i = 0; i < 5 && parent is not null and not Window; i++, parent = VisualTreeHelper.GetParent(parent))
        {
            var boxes = LayoutAudit.VisibleElements(parent).OfType<TextBox>().Where(b => b is { IsReadOnly: false, IsEnabled: true }).ToList();
            if (boxes.Count > 0)
            {
                return boxes.Find(b => b.Text.Length == 0) ?? boxes[0];
            }
        }

        return null;
    }

    /// <summary>Coche la première ligne libre des listes de la même vue ; faux, et la case reprend son état, si le bouton reste gris.</summary>
    private static bool TickBeside(FrameworkElement button)
    {
        DependencyObject? view = button;
        while (view is not null and not UserControl and not Window)
        {
            view = Parent(view);
        }

        foreach (var box in view is UserControl ? LayoutAudit.VisibleElements(view).OfType<CheckBox>().Where(b => b is { IsEnabled: true, IsChecked: false } && IsInRow(b)).Take(1).ToList() : [])
        {
            box.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            Settle();
            if (button.IsEnabled)
            {
                return true;
            }

            box.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
            Settle();
        }

        return false;
    }

    /// <summary>Écrit un exemple après l'autre jusqu'à ce que la commande soit possible ; sinon, le champ reprend son texte.</summary>
    internal static bool Fill(TextBox box, Func<bool> isPossible)
    {
        ArgumentNullException.ThrowIfNull(box);
        var before = box.Text;
        var binding = box.TemplatedParent is ComboBox owner ? BindingOperations.GetBinding(owner, ComboBox.TextProperty) : BindingOperations.GetBinding(box, TextBox.TextProperty);
        foreach (var sample in Samples)
        {
            if (isPossible())
            {
                return true;
            }

            box.Text = sample;
            WpfHost.Pump(TimeSpan.FromMilliseconds(binding is { Delay: > 0 and var delay } ? delay + 30 : 1));
        }

        if (isPossible())
        {
            return true;
        }

        // Une recherche remontre alors ses lignes.
        box.Text = before;
        WpfHost.Pump(TimeSpan.FromMilliseconds(binding is { Delay: > 0 and var wait } ? wait + 30 : 1));
        return false;
    }

    /// <summary>Le bouton suivant part du même preset : ce que celui-ci a changé est annulé, comme le ferait l'utilisateur.</summary>
    private void Restore(GuiSession session, string preset, string place)
    {
        session.Undo(preset);
        Problems.AddRange(session.TakeProblems().Select(p => $"{place}, puis « Annuler » : {p}"));
    }

    private static string KeyOf(FrameworkElement button, string page)
    {
        var view = ViewOf(button);
        return $"{(view == nameof(MainWindow) ? "Fenêtre" : page)} | {view} | {CommandOf(button)} | {(button is not MenuItem && IsInRow(button) ? "ligne" : NameOf(button))}";
    }

    private Known Remember(FrameworkElement button, string page, string scenario)
    {
        var (view, command, name) = (ViewOf(button), CommandOf(button), NameOf(button));
        var key = KeyOf(button, page);
        if (!_known.TryGetValue(key, out var known))
        {
            _known[key] = known = new Known(key, name, scenario);
        }

        known.WasEnabled |= button.IsEnabled;
        if (button.IsEnabled)
        {
            known.EnabledIn = scenario;
            WindowWalk.Note($"bouton {view} | {command}", scenario);
        }

        Commands[(view, command)] = Commands.GetValueOrDefault((view, command)) || button.IsEnabled;
        if (!button.IsEnabled && !known.IsStale && IsStale(button))
        {
            known.IsStale = true;
            Problems.Add($"{key} [{scenario}] : reste gris alors que sa commande est possible");
        }

        return known;
    }

    /// <summary>La commande répond oui, mais personne n'a prévenu le bouton.</summary>
    private static bool IsStale(FrameworkElement button)
    {
        var (command, parameter) = button switch
        {
            ButtonBase b => (b.Command, b.CommandParameter),
            MenuItem m => (m.Command, m.CommandParameter),
            _ => (null, null),
        };
        return command is not null and not RoutedCommand
            && VisualTreeHelper.GetParent(button) is not UIElement { IsEnabled: false }
            && DependencyPropertyHelper.GetValueSource(button, UIElement.IsEnabledProperty).BaseValueSource == BaseValueSource.Default
            && CanRun(command, parameter);
    }

    private static bool CanRun(ICommand command, object? parameter)
    {
        try
        {
            return command.CanExecute(parameter);
        }
        catch (ArgumentException)
        {
            // Paramètre d'un autre type : un défaut aussi, que WPF tait en laissant le bouton gris.
            return true;
        }
    }

    /// <summary>Boutons d'une page : ni les parties d'un contrôle, ni ceux que <see cref="ChoiceAudit"/> actionne.</summary>
    private static IEnumerable<FrameworkElement> Buttons(DependencyObject root) =>
        LayoutAudit.VisibleElements(root).OfType<ButtonBase>()
            .Where(b => b.TemplatedParent is not Control
                && b is not DataGridColumnHeader and not DataGridRowHeader
                && (b is not ToggleButton || BindingOperations.GetBindingExpression(b, ToggleButton.IsCheckedProperty) is null))
            .ToList();

    private static IReadOnlyList<ContextMenu> OpenMenus() =>
        PresentationSource.CurrentSources.OfType<PresentationSource>().Where(s => s.RootVisual is not null and not Window)
            .SelectMany(s => LayoutAudit.VisibleElements(s.RootVisual)).OfType<ContextMenu>().Distinct().ToList();

    private static void CloseMenus()
    {
        foreach (var menu in OpenMenus())
        {
            menu.IsOpen = false;
        }

        Settle();
    }

    internal static void Invoke(FrameworkElement button)
    {
        var peer = UIElementAutomationPeer.CreatePeerForElement(button) ?? throw new InvalidOperationException("Bouton sans accès pour un lecteur d'écran.");
        if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
        {
            invoke.Invoke();
        }
        else if (peer.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle)
        {
            toggle.Toggle();
        }
        else
        {
            throw new InvalidOperationException("Bouton sans action pour un lecteur d'écran.");
        }
    }

    /// <summary>Vue qui contient le bouton : la page, l'une de ses parties, ou la fenêtre.</summary>
    public static string ViewOf(DependencyObject element)
    {
        for (var parent = element; parent is not null; parent = Parent(parent))
        {
            if (parent is UserControl or Window)
            {
                return parent.GetType().Name;
            }
        }

        return "?";
    }

    private static DependencyObject? Parent(DependencyObject element) =>
        element is ContextMenu menu ? menu.PlacementTarget : VisualTreeHelper.GetParent(element) ?? LogicalTreeHelper.GetParent(element);

    private static bool IsInRow(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null and not UserControl and not Window; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is Panel { IsItemsHost: true } panel && ItemsControl.GetItemsOwner(panel) is not TabControl)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Ce que l'utilisateur voit, et ce que la fenêtre a demandé au reste de l'ordinateur.</summary>
    public static string Picture(GuiSession session, GestureDoubles? doubles)
    {
        var host = session.Host;
        return Picture(string.Join('|', session.Json(), doubles?.Calls.Count, host.Dialogs.Messages.Count, host.Dialogs.Asked.Count, host.Clipboard.Text,
            host.Processes.Requests.Count, host.Main.Log.Entries.Count, FocusManager.GetFocusedElement(session.Window)?.GetHashCode()));
    }

    /// <param name="outside">Ce que la fenêtre a demandé au reste du programme.</param>
    public static string Picture(string outside)
    {
        var text = new StringBuilder(outside).AppendLine();
        foreach (var source in PresentationSource.CurrentSources.OfType<PresentationSource>().ToList())
        {
            foreach (var element in source.RootVisual is null ? [] : LayoutAudit.VisibleElements(source.RootVisual))
            {
                object? shown = element switch
                {
                    TextBlock block => block.Text,
                    TextBox box => box.Text,
                    PasswordBox box => box.Password.Length,
                    ToggleButton toggle => toggle.IsChecked,
                    ButtonBase => element.IsEnabled,
                    DataGrid grid => $"{grid.Items.Count} {grid.SelectedItems.Count} {grid.SelectedIndex}",
                    Selector list => $"{list.Items.Count} {list.SelectedIndex}",
                    Expander expander => expander.IsExpanded,
                    ScrollViewer scroll => $"{scroll.VerticalOffset:0} {scroll.HorizontalOffset:0}",
                    ProgressBar bar => bar.Value,
                    System.Windows.Controls.Image image => image.Source?.GetHashCode(),
                    _ => null,
                };
                if (shown is not null)
                {
                    text.Append(element.GetType().Name).Append(' ').Append(shown).AppendLine();
                }
            }
        }

        return text.ToString();
    }

    private static void Settle() => WpfHost.Pump(TimeSpan.FromMilliseconds(10));

    private static int Danger(string name) => Dangerous().IsMatch(name) ? 2 : Working().IsMatch(name) ? 1 : 0;

    [GeneratedRegex("Démonter|Retirer|Supprimer|Vider|Tout|Nouveau|Effacer|Réinitialiser|Oublier|Fermer|Abandonner|Déconnecter", RegexOptions.IgnoreCase)]
    private static partial Regex Dangerous();

    [GeneratedRegex("Lancer|Construire|Appliquer|Publier|Télécharger|Envoyer|Installer|Essayer|Créer|Monter|Démarrer|Arrêter", RegexOptions.IgnoreCase)]
    private static partial Regex Working();

    private sealed class Known(string key, string name, string place)
    {
        public string Key { get; } = key;

        /// <summary>Vue et commande, sans la page ni le nom affiché.</summary>
        public string Gesture { get; } = string.Join(" | ", key.Split(" | ")[1..3]);

        public string Name { get; } = name;

        public string Place { get; } = place;

        public bool WasEnabled { get; set; }

        /// <summary>Dernier scénario où il était utilisable.</summary>
        public string? EnabledIn { get; set; }

        public int Attempts { get; private set; }

        public bool HasEffect { get; set; }

        /// <summary>Le programme a refusé la dernière fois : un autre scénario peut faire aboutir le même geste.</summary>
        public bool IsRefused { get; set; }

        public bool IsStale { get; set; }

        /// <summary>Scénarios qui l'ont cherché en vain dans une fenêtre neuve.</summary>
        public int Searches { get; set; }

        /// <summary>Le menu qu'il ouvre a des entrées encore jamais utilisables.</summary>
        public bool HasGrayEntries { get; set; }

        private int Fills { get; set; }

        private string LastFill { get; set; } = string.Empty;

        private string LastScenario { get; set; } = string.Empty;

        /// <summary>Pas encore d'effet : un autre scénario peut le montrer.</summary>
        public bool IsToTry(string scenario) => (!HasEffect || IsRefused || HasGrayEntries) && Attempts < MaximumAttempts && LastScenario != scenario;

        /// <summary>Encore gris : remplir le champ voisin peut suffire.</summary>
        public bool IsToFill(string scenario) => (!WasEnabled || Attempts == 0) && Fills < MaximumAttempts && LastFill != scenario;

        public void CountFill(string scenario)
        {
            Fills++;
            LastFill = scenario;
        }

        public void Count(string scenario)
        {
            Attempts++;
            LastScenario = scenario;
        }
    }
}
