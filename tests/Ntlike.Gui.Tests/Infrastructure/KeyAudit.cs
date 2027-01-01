using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.ViewModels;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>
/// Joue les touches comme des événements du clavier : chaque raccourci d'une liste ou d'un champ, avec aucune, une, puis deux lignes choisies ;
/// les mêmes touches dans les champs que contient la liste, où elles ne concernent que le texte ; Tab du premier au dernier contrôle.
/// </summary>
internal sealed class KeyAudit
{
    private const int MaximumStops = 600;

    /// <summary>Scénarios où une touche encore impossible est rejouée.</summary>
    private const int MaximumAttempts = 4;

    private readonly HashSet<string> _tried = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _attempts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _walked = new(StringComparer.Ordinal);

    /// <summary>Raccourcis vus ; vrai dès que l'un d'eux a exécuté sa commande.</summary>
    public Dictionary<string, bool> Shortcuts { get; } = new(StringComparer.Ordinal);

    /// <summary>Champs où les touches de leur liste ont été tapées.</summary>
    public HashSet<string> Fields { get; } = new(StringComparer.Ordinal);

    /// <summary>Contrôles atteints par Tab.</summary>
    public int Stops { get; private set; }

    public List<string> Problems { get; } = [];

    /// <summary>Raccourcis des éléments affichés, hors ceux de la fenêtre.</summary>
    /// <param name="viewModel">Page à remontrer quand une touche en ouvre une autre.</param>
    /// <param name="tab">Rang de son onglet.</param>
    public void PressAll(GuiSession session, PageViewModel viewModel, int tab, string scenario)
    {
        ArgumentNullException.ThrowIfNull(session);
        var page = GuiSession.ShortName(viewModel);
        foreach (var owner in LayoutAudit.VisibleElements(session.Window).OfType<FrameworkElement>().Where(e => e is not Window && e.InputBindings.Count > 0).ToList())
        {
            var name = $"{page} | {Describe(owner)}";
            var bindings = owner.InputBindings.OfType<KeyBinding>().ToList();
            foreach (var binding in bindings)
            {
                WindowWalk.Note($"touche {name} | {Gesture(binding)}", scenario);
                WindowWalk.Reach(owner, nameof(KeyBinding), BindingOperations.GetBinding(binding, InputBinding.CommandProperty));
                var key = $"{name} | {Gesture(binding)}";
                foreach (var state in StatesOf(owner).Where(s => !_tried.Contains($"{key} {s} True") && _attempts.GetValueOrDefault(key + s) < MaximumAttempts))
                {
                    session.Return(viewModel, tab);
                    if (owner.IsVisible)
                    {
                        _attempts[key + state] = _attempts.GetValueOrDefault(key + state) + 1;
                        Press(session, owner, binding, key, state, scenario);
                    }
                }
            }

            session.Return(viewModel, tab);
            foreach (var box in LayoutAudit.VisibleElements(owner).OfType<TextBoxBase>().Where(b => b != owner && b.TemplatedParent != owner).ToList())
            {
                TypeInField(session, box, bindings, name, scenario);
            }
        }
    }

    private static string[] StatesOf(FrameworkElement owner) => owner switch
    {
        Selector and not ComboBox => ["aucune ligne", "une ligne", "deux lignes", "dernière ligne"],
        TextBox { IsReadOnly: false } => ["champ vide", "champ rempli"],
        _ => [string.Empty],
    };

    /// <summary>
    /// Double clic sur la première ligne des listes qui y répondent, puis sur un en-tête, qui ne fait que trier. Les événements sont ceux de la
    /// souris : une liste qui les garderait pour elle rendrait le double clic muet.
    /// </summary>
    public void DoubleClickAll(GuiSession session, string page, string scenario, GestureDoubles doubles)
    {
        ArgumentNullException.ThrowIfNull(session);
        foreach (var list in LayoutAudit.VisibleElements(session.Window).OfType<Selector>().Where(AnswersToDoubleClick).ToList())
        {
            var key = $"{page} | {ButtonAudit.ViewOf(list)} | {Describe(list)}";
            if (!DoubleClicks.ContainsKey(key))
            {
                WithoutRow.Add(key);
            }

            if (DoubleClicks.GetValueOrDefault(key) || !list.IsVisible || Choose(list, "une ligne") is not { } row || LayoutAudit.VisibleElements(Ancestor<DataGridRow>(row) ?? row).OfType<TextBlock>().FirstOrDefault(t => t.Text.Length > 1) is not { } text)
            {
                continue;
            }

            WithoutRow.Remove(key);
            DoubleClicks.TryAdd(key, false);

            // Le premier appui donne le focus à la case ; l'audit n'en joue que le second.
            Ancestor<DataGridCell>(text)?.Focus();

            if (LayoutAudit.VisibleElements(list).OfType<DataGridColumnHeader>().FirstOrDefault(h => h.Column is { CanUserSort: false }) is { } header)
            {
                var quiet = Answer(header);
                if (quiet.Before != quiet.After)
                {
                    Problems.Add($"{key} [{scenario}] : le double clic sur un en-tête agit sur la liste");
                }
            }

            var (before, after) = Answer(text);
            DoubleClicks[key] = before != after;
        }

        (string Before, string After) Answer(UIElement element)
        {
            session.TakeProblems();
            var preset = session.Json();
            var before = ButtonAudit.Picture(session, doubles);
            DoubleClick(element);
            WpfHost.Pump(TimeSpan.FromMilliseconds(10));
            session.Wait(session.Host.Main.SelectedPage!);
            var after = ButtonAudit.Picture(session, doubles);
            Problems.AddRange(session.TakeProblems().Select(p => $"{page} [{scenario}], double clic : {p}"));
            session.Undo(preset);
            return (before, after);
        }
    }

    /// <summary>Listes qui répondent au double clic ; vrai dès qu'il a changé quelque chose.</summary>
    public Dictionary<string, bool> DoubleClicks { get; } = new(StringComparer.Ordinal);

    /// <summary>Listes qui y répondraient, mais où aucun scénario n'a montré de ligne.</summary>
    public HashSet<string> WithoutRow { get; } = new(StringComparer.Ordinal);

    private static bool AnswersToDoubleClick(Selector list) =>
        list.InputBindings.OfType<MouseBinding>().Any(b => b.MouseAction == MouseAction.LeftDoubleClick) || HasHandler(list, Control.MouseDoubleClickEvent);

    internal static bool HasHandler(UIElement element, RoutedEvent routed)
    {
        var store = typeof(UIElement).GetProperty("EventHandlersStore", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(element);
        return store?.GetType().GetMethod("GetRoutedEventHandlers", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(store, [routed]) is Array { Length: > 0 };
    }

    /// <summary>Second appui d'un double clic, comme la souris l'envoie : WPF en tire lui-même le double clic.</summary>
    public static void DoubleClick(UIElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.GetSetMethod(nonPublic: true)!.Invoke(press, [2]);
        element.RaiseEvent(press);
        press.RoutedEvent = Mouse.MouseDownEvent;
        element.RaiseEvent(press);
        element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });
        Mouse.Capture(null);
    }

    /// <summary>Raccourcis de la fenêtre : en dernier, car ils remplacent le preset.</summary>
    public void PressWindow(GuiSession session, string scenario)
    {
        ArgumentNullException.ThrowIfNull(session);
        foreach (var binding in session.Window.InputBindings.OfType<KeyBinding>().ToList())
        {
            Press(session, session.Window, binding, "Fenêtre | " + Gesture(binding), string.Empty, scenario);
        }
    }

    /// <summary>Tab depuis le premier contrôle : chaque contrôle de la page est atteint, aucun arrêt n'est invisible, rien ne retient le focus.</summary>
    public void WalkTabs(GuiSession session, FrameworkElement view, string page, string scenario)
    {
        ArgumentNullException.ThrowIfNull(session);
        var wanted = TabStops(view).ToList();
        if (wanted.Count == 0 || !_walked.Add($"{page} {string.Join('|', wanted.Select(w => ButtonAudit.NameOf(w)).Order(StringComparer.Ordinal))}"))
        {
            return;
        }

        var reached = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance);
        if (!view.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)))
        {
            Problems.Add($"{page} [{scenario}] : Tab n'entre pas dans la page");
            return;
        }

        for (var i = 0; i < MaximumStops && Keyboard.FocusedElement is FrameworkElement focused; i++)
        {
            if (!reached.Add(focused))
            {
                break;
            }

            if (Hidden(focused) is { } reason)
            {
                Problems.Add($"{page} [{scenario}] : Tab s'arrête sur {Describe(focused)}, {reason}");
            }

            // Dans un tableau, Tab va de case en case : Ctrl+Tab en sort.
            var inside = Ancestor<DataGrid>(focused);
            if (inside is not null)
            {
                reached.Add(inside);
                foreach (var stop in wanted.Where(w => Ancestor<DataGrid>(w) == inside))
                {
                    reached.Add(stop);
                }

                inside.MoveFocus(new TraversalRequest(FocusNavigationDirection.Last));
                if (Keyboard.FocusedElement is not FrameworkElement last || !last.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)) || Ancestor<DataGrid>(Keyboard.FocusedElement as DependencyObject) == inside)
                {
                    Next(inside);
                }

                continue;
            }

            if (Ancestor<ListBox>(focused) is { } list)
            {
                reached.Add(list);
            }

            focused.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }

        Stops += reached.Count;
        var missed = wanted.Where(w => w.IsVisible && !reached.Contains(w) && !reached.Any(r => r is Visual && w.IsAncestorOf(r)) && !SharesStop(w, reached)).Select(Describe).ToList();
        if (missed.Count > 0)
        {
            Problems.Add($"{page} [{scenario}] : Tab n'atteint pas {string.Join(", ", missed.Take(8))}{(missed.Count > 8 ? $" et {missed.Count - 8} autres" : string.Empty)} ({reached.Count} arrêts sur {wanted.Count})");
        }

        void Next(FrameworkElement grid)
        {
            var order = TabStops(view).ToList();
            var after = order.FindLastIndex(w => w == grid || Ancestor<DataGrid>(w) == grid) + 1;
            if (after < order.Count)
            {
                order[after].Focus();
            }
        }
    }

    private static bool SharesStop(FrameworkElement missed, HashSet<DependencyObject> reached)
    {
        // Un groupe de boutons radio ou une barre d'onglets n'a qu'un arrêt : les flèches font le reste.
        for (var parent = VisualTreeHelper.GetParent(missed); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (KeyboardNavigation.GetTabNavigation(parent) is KeyboardNavigationMode.Once && reached.Any(r => r is Visual v && parent is Visual p && p.IsAncestorOf(v)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Contrôles que Tab doit atteindre, dans l'ordre de l'écran.</summary>
    private static IEnumerable<FrameworkElement> TabStops(FrameworkElement view) =>
        LayoutAudit.VisibleElements(view).OfType<Control>().Where(c => c is { Focusable: true, IsTabStop: true, IsEnabled: true }
            && c is ButtonBase or TextBoxBase or PasswordBox or ComboBox or DataGrid or ListBox or Expander && (c.TemplatedParent is null or ContentPresenter)
            && Ancestor<ListBox>(VisualTreeHelper.GetParent(c)) is null);

    private static string? Hidden(FrameworkElement element) =>
        element is { ActualWidth: < 2 } or { ActualHeight: < 2 } ? "sans taille"
            : element is not Control ? null
            : element.GetType() == typeof(ContentControl) || element.GetType() == typeof(ItemsControl) || element is ScrollViewer or UserControl ? "que rien ne montre" : null;

    private static T? Ancestor<T>(DependencyObject? element)
        where T : DependencyObject
    {
        while (element is not null and not T)
        {
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }

        return element as T;
    }

    private void Press(GuiSession session, FrameworkElement owner, KeyBinding binding, string key, string state, string scenario)
    {
        var place = $"{key}{(state.Length > 0 ? $", {state}" : string.Empty)} [{scenario}]";
        var target = owner is Selector and not ComboBox ? Choose((Selector)owner, state) : owner;
        if (binding.Command is not { } command)
        {
            Problems.Add($"{place} : raccourci sans commande");
            return;
        }

        if (state == "champ vide")
        {
            ((TextBox)owner).Text = string.Empty;
        }
        else if (state == "champ rempli")
        {
            ButtonAudit.Fill((TextBox)owner, () => command.CanExecute(binding.CommandParameter));
        }

        var isPossible = command.CanExecute(binding.CommandParameter);
        Shortcuts.TryAdd(key, false);
        if (target is null || !_tried.Add($"{key} {state} {isPossible}"))
        {
            return;
        }

        session.TakeProblems();
        var preset = session.Json();

        // Un calcul fini entre-temps a pu refaire les lignes, et la touche irait à une case qui n'est plus là.
        for (var i = 0; i < 5 && owner is Selector and not ComboBox && PresentationSource.FromVisual(target) is null; i++)
        {
            target = Choose((Selector)owner, state) ?? target;
        }

        var (ran, handled) = Watch(binding, runs: true, () => Play(target, binding.Key, binding.Modifiers));
        if (ran != isPossible)
        {
            Problems.Add($"{place} : {(ran ? "la touche agit alors que la commande est impossible" : handled ? "la touche est prise par un autre élément" : "la touche ne fait rien")}");
        }

        Shortcuts[key] |= ran;
        session.Wait(session.Host.Main.SelectedPage!, () => command is IAsyncRelayCommand { IsRunning: true });
        WpfHost.Pump(TimeSpan.FromMilliseconds(5));
        Problems.AddRange(session.TakeProblems().Select(p => $"{place} : {p}"));
        session.Undo(preset);
        Problems.AddRange(session.TakeProblems().Select(p => $"{place}, puis « Annuler » : {p}"));
    }

    /// <summary>Les touches d'une liste, tapées dans un champ de cette liste, ne concernent que le texte.</summary>
    internal void TypeInField(GuiSession session, TextBoxBase box, List<KeyBinding> bindings, string name, string scenario)
    {
        var property = BindingOperations.GetBindingExpression(box, TextBox.TextProperty)?.ResolvedSourcePropertyName;
        var field = $"{name} | {(property is null ? Describe(box) : property)}{(box.IsReadOnly ? " (lecture seule)" : string.Empty)}";
        if (box is not { IsVisible: true, IsEnabled: true } || !Fields.Add(field))
        {
            return;
        }

        foreach (var binding in bindings.Where(b => b.Key != Key.Escape && !box.InputBindings.OfType<KeyBinding>().Any(k => k.Key == b.Key)))
        {
            box.Focus();
            box.SelectAll();
            if (Watch(binding, runs: false, () => Play(box, binding.Key, binding.Modifiers)).Ran)
            {
                Problems.Add($"{field} [{scenario}] : {Gesture(binding)} dans le champ agit sur la liste");
            }
        }

        session.TakeProblems();
    }

    /// <summary>Joue <paramref name="play"/> et dit si le raccourci a répondu.</summary>
    private static (bool Ran, bool Handled) Watch(KeyBinding binding, bool runs, Func<bool> play)
    {
        var original = binding.Command;
        var ran = false;
        var isBound = BindingOperations.IsDataBound(binding, InputBinding.CommandProperty);
        binding.SetCurrentValue(InputBinding.CommandProperty, new Probe(original, () => ran = true, runs));
        try
        {
            var handled = play();
            return (ran, handled);
        }
        finally
        {
            if (isBound)
            {
                BindingOperations.GetBindingExpressionBase(binding, InputBinding.CommandProperty)?.UpdateTarget();
            }
            else
            {
                binding.SetCurrentValue(InputBinding.CommandProperty, original);
            }
        }
    }

    /// <summary>Premier élément qui recevrait la touche : la case d'une ligne, ou la liste vide.</summary>
    private static UIElement? Choose(Selector list, string state)
    {
        var rows = Enumerable.Range(0, list.Items.Count).Select(list.ItemContainerGenerator.ContainerFromIndex).OfType<Control>().Where(r => r.IsVisible).ToList();
        var wanted = state switch { "aucune ligne" => 0, "une ligne" => 1, _ => 2 };
        var isLast = state == "dernière ligne";
        if (rows.Count < wanted || (wanted == 2 && !isLast && !IsMultiple(list)))
        {
            return null;
        }

        list.SelectedIndex = wanted == 0 ? -1 : list.ItemContainerGenerator.IndexFromContainer(rows[isLast ? ^1 : 0]);
        if (wanted == 2 && !isLast)
        {
            var second = list.ItemContainerGenerator.ItemFromContainer(rows[1]);
            _ = list is DataGrid grid ? grid.SelectedItems.Add(second) : ((ListBox)list).SelectedItems.Add(second);
        }

        WpfHost.Pump(TimeSpan.FromMilliseconds(1));
        if (rows.Count == 0)
        {
            return list;
        }

        var chosen = rows[isLast ? ^1 : 0];
        var target = chosen is DataGridRow row ? LayoutAudit.VisibleElements(row).OfType<DataGridCell>().FirstOrDefault() ?? chosen : chosen;
        target.Focus();
        WpfHost.Pump(TimeSpan.FromMilliseconds(1));

        // Le focus d'une case choisit sa ligne : sans sélection, la touche part de la liste.
        if (wanted == 0)
        {
            list.SelectedIndex = -1;
            return list;
        }

        return target;
    }

    private static bool IsMultiple(Selector list) =>
        list is DataGrid { SelectionMode: DataGridSelectionMode.Extended } or ListBox { SelectionMode: not SelectionMode.Single };

    /// <summary>Même suite d'événements que le clavier ; vrai si un élément a pris la touche.</summary>
    public static bool Play(UIElement target, Key key, ModifierKeys modifiers)
    {
        ArgumentNullException.ThrowIfNull(target);
        var source = PresentationSource.FromVisual(target)!;
        var before = new byte[256];
        GetKeyboardState(before);
        var during = (byte[])before.Clone();
        Hold(during, modifiers.HasFlag(ModifierKeys.Shift), 0x10, 0xA0);
        Hold(during, modifiers.HasFlag(ModifierKeys.Control), 0x11, 0xA2);
        Hold(during, modifiers.HasFlag(ModifierKeys.Alt), 0x12, 0xA4);
        SetKeyboardState(during);
        try
        {
            var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            target.RaiseEvent(preview);
            if (preview.Handled)
            {
                return true;
            }

            var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
            target.RaiseEvent(down);
            return down.Handled;
        }
        finally
        {
            SetKeyboardState(before);
        }
    }

    private static void Hold(byte[] keys, bool isDown, params int[] codes)
    {
        foreach (var code in codes)
        {
            keys[code] = isDown ? (byte)0x80 : (byte)0;
        }
    }

    private static string Gesture(KeyBinding binding) => binding.Modifiers == ModifierKeys.None ? binding.Key.ToString() : $"{binding.Modifiers}+{binding.Key}";

    private static string Describe(FrameworkElement element)
    {
        var name = AutomationProperties.GetName(element) is { Length: > 0 } label ? label
            : element.Name.Length > 0 ? element.Name
            : element is TextBox box ? BindingOperations.GetBindingExpression(box, TextBox.TextProperty)?.ResolvedSourcePropertyName ?? "sans nom"
            : element is Control ? ButtonAudit.NameOf(element) : "sans nom";
        return $"{element.GetType().Name} « {name} »";
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetKeyboardState(byte[] keys);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetKeyboardState(byte[] keys);

    /// <summary>Note l'exécution, et la transmet si elle est voulue.</summary>
    private sealed class Probe(ICommand command, Action ran, bool runs) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add => command.CanExecuteChanged += value;
            remove => command.CanExecuteChanged -= value;
        }

        public bool CanExecute(object? parameter) => !runs || command.CanExecute(parameter);

        public void Execute(object? parameter)
        {
            ran();
            if (runs)
            {
                command.Execute(parameter);
            }
        }
    }
}
