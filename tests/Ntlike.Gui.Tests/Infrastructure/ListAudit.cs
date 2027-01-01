using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Ntlike.App.ViewModels;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>
/// Gestes qui n'ont pas de commande à lire dans la vue : écrire dans la case d'un tableau, cocher l'une des lignes choisies, prendre un
/// modèle dans une liste qui sert de menu, suivre une arborescence, choisir une date, valider un champ par Entrée.
/// </summary>
internal sealed class ListAudit(KeyAudit keys)
{
    private const int MaximumAttempts = 3;

    /// <summary>Sortes de gestes de <see cref="GesturesOf"/>.</summary>
    public const int KindCount = 7;

    private readonly HashSet<string> _done = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _attempts = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, int> _kinds = new(StringComparer.Ordinal);

    /// <summary>Gestes faits, par sorte.</summary>
    public IReadOnlyDictionary<string, int> Kinds => _kinds;

    public List<string> Problems { get; } = [];

    public void TryAll(GuiSession session, PageViewModel viewModel, int tab, string scenario, GestureDoubles doubles, Action inside)
    {
        ArgumentNullException.ThrowIfNull(session);
        var page = GuiSession.ShortName(viewModel);
        foreach (var element in LayoutAudit.VisibleElements(session.Window).OfType<Control>().ToList())
        {
            foreach (var (kind, name, act) in GesturesOf(session, element, doubles, inside).ToList())
            {
                var key = $"{(ButtonAudit.ViewOf(element) is nameof(MainWindow) ? "Fenêtre" : page)} | {kind} | {ButtonAudit.ViewOf(element)} | {name}";
                WindowWalk.Note("geste " + key, scenario);
                if (element is DatePicker or ComboBox)
                {
                    WindowWalk.Reach(element, element.GetType().Name, BindingOperations.GetBinding(element, element is DatePicker ? DatePicker.SelectedDateProperty : ItemsControl.ItemsSourceProperty));
                }

                if (!element.IsVisible || _done.Contains(key) || _attempts.GetValueOrDefault(key) >= MaximumAttempts)
                {
                    continue;
                }

                _attempts[key] = _attempts.GetValueOrDefault(key) + 1;
                session.TakeProblems();
                var preset = session.Json();
                var problem = act();
                if (problem is not "")
                {
                    _done.Add(key);
                    _kinds[kind] = _kinds.GetValueOrDefault(kind) + 1;
                }

                if (problem is { Length: > 0 })
                {
                    Problems.Add($"{key} [{scenario}] : {problem}");
                }

                session.Wait(viewModel);
                Problems.AddRange(session.TakeProblems().Select(p => $"{key} [{scenario}] : {p}"));
                session.Undo(preset);
                session.TakeProblems();
                session.Return(viewModel, tab);
            }
        }
    }

    /// <summary>Gestes qu'offre ce contrôle ; un geste répond null s'il marche, vide s'il n'a pas pu être fait, sinon le défaut.</summary>
    private IEnumerable<(string Kind, string Name, Func<string?> Act)> GesturesOf(GuiSession session, Control element, GestureDoubles doubles, Action inside)
    {
        var name = AutomationProperties.GetName(element) is { Length: > 0 } label ? label : element.Name;
        switch (element)
        {
            case DataGrid { IsReadOnly: false, IsEnabled: true } grid:
                foreach (var column in grid.Columns.OfType<DataGridTextColumn>().Where(c => c is { IsReadOnly: false, Visibility: Visibility.Visible }))
                {
                    yield return ("case", $"{name} | {column.Header}", () => EditCell(session, grid, column));
                }

                break;
            case ComboBox { IsEnabled: true, HasItems: true } box when IsMenu(box):
                yield return ("liste qui sert de menu", name, () => Take(session, box, doubles));
                break;
            case TabControl { Items.Count: > 1 } tabs when IsInner(tabs):
                yield return ("onglet intérieur", string.Join(", ", tabs.Items.OfType<TabItem>().Select(t => t.Header)), () => Open(tabs, inside));
                break;
            case TreeView { HasItems: true } tree:
                yield return ("arborescence", name, () => Follow(session, tree));
                break;
            case DatePicker { IsEnabled: true } picker:
                yield return ("date", name, () => WriteDate(picker));
                break;
            case TextBox { IsReadOnly: false, IsEnabled: true } field when HasKeyHandler(field):
                yield return ("Entrée", name.Length > 0 ? name : BindingOperations.GetBindingExpression(field, TextBox.TextProperty)?.ResolvedSourcePropertyName ?? "sans nom", () => Validate(field));
                break;
        }

        if (element is DataGrid or ListBox && (GridCheckBoxes.GetKeepSelection(element) || ContentGrid.GetList(element) is not null))
        {
            yield return ("case de plusieurs lignes", name, () => TickTwo((Selector)element));
        }
    }

    /// <summary>F2, la saisie, puis Entrée ; les raccourcis de la liste ne concernent alors que le texte, et Échap rend la case.</summary>
    private string? EditCell(GuiSession session, DataGrid grid, DataGridTextColumn column)
    {
        if (grid.Items.Count == 0 || (column.Binding as Binding)?.Path.Path is not { } path)
        {
            return string.Empty;
        }

        var item = grid.Items[0];
        grid.ScrollIntoView(item, column);
        WpfHost.Pump(TimeSpan.FromMilliseconds(5));
        var before = Read();
        if (Open() is not { } cancelled)
        {
            return "F2 n'ouvre pas la case";
        }

        keys.TypeInField(session, cancelled, grid.InputBindings.OfType<KeyBinding>().Where(b => b.Key != Key.Enter).ToList(), AutomationProperties.GetName(grid), "case");
        WindowWalk.Type(cancelled, "7");
        KeyAudit.Play(cancelled, Key.Escape, ModifierKeys.None);
        WpfHost.Pump(TimeSpan.FromMilliseconds(5));
        if (Read() != before)
        {
            grid.CancelEdit();
            return $"Échap laisse « {Read()} » au lieu de « {before} »";
        }

        if (Open() is not { } box)
        {
            return "F2 n'ouvre plus la case après Échap";
        }

        WindowWalk.Type(box, "7");
        KeyAudit.Play(box, Key.Enter, ModifierKeys.None);
        WpfHost.Pump(TimeSpan.FromMilliseconds(5));
        return Read() == "7" ? null : $"Entrée écrit « {Read()} » au lieu de « 7 »";

        string? Read() => path.Split('.').Aggregate((object?)item, (o, p) => o?.GetType().GetProperty(p)?.GetValue(o))?.ToString();

        TextBox? Open()
        {
            grid.SelectedItem = item;
            if (column.GetCellContent(item)?.Parent is not DataGridCell cell)
            {
                return null;
            }

            cell.Focus();
            KeyAudit.Play(cell, Key.F2, ModifierKeys.None);
            WpfHost.Pump(TimeSpan.FromMilliseconds(5));
            return column.GetCellContent(item) as TextBox;
        }
    }

    /// <summary>Un clic sur la case de l'une des deux lignes choisies garde les deux et les change toutes les deux.</summary>
    private static string? TickTwo(Selector list)
    {
        var selected = list is MultiSelector grid ? grid.SelectedItems : ((ListBox)list).SelectedItems;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var boxes = Enumerable.Range(0, list.Items.Count).Select(list.ItemContainerGenerator.ContainerFromIndex).OfType<Control>().Where(r => r.IsVisible && !IsGuarded(r.DataContext))
                .Select(r => (Item: r.DataContext, Box: BoxOf(r))).Where(r => r.Box is { IsEnabled: true, IsChecked: not null }).ToLookup(r => r.Box!.IsChecked == true);
            var before = boxes[false].Count() < 2;
            var items = boxes[before].Take(2).Select(r => r.Item).ToList();
            if (items.Count < 2)
            {
                return string.Empty;
            }

            selected.Clear();
            items.ForEach(i => selected.Add(i));
            WpfHost.Pump(TimeSpan.FromMilliseconds(5));
            if (selected.Count != 2 || BoxOf(items[0]) is not { } box)
            {
                // Une recherche ou un calcul fini entre-temps a refait les lignes.
                WpfHost.Pump(TimeSpan.FromMilliseconds(50));
                continue;
            }

            Press(box);
            WpfHost.PumpWhile(() => items.Exists(i => !IsTicked(i, !before)), TimeSpan.FromSeconds(3));
            return selected.Count != 2 ? $"le clic ne garde que {selected.Count} ligne"
                : items.Find(i => !IsTicked(i, !before)) is { } item ? $"« {item.GetType().GetProperty("Name")?.GetValue(item)} » n'est pas {(before ? "décochée" : "cochée")}"
                : null;
        }

        return "la liste se refait sans cesse";

        CheckBox? BoxOf(object item) => (item as Control ?? list.ItemContainerGenerator.ContainerFromItem(item)) is Control { IsVisible: true } row
            ? LayoutAudit.VisibleElements(row).OfType<CheckBox>().FirstOrDefault() : null;

        // Un dossier garde ses lignes protégées : il est alors à demi coché. Une ligne qu'une fonction protégée garde reste décochée et le dit.
        bool IsTicked(object item, bool wanted) => (wanted && IsKeptFor(item)) || (BoxOf(item) is { } box && (box.IsChecked is null || box.IsChecked == wanted));
    }

    /// <summary>« Conservé pour … » : le retrait est demandé, mais une fonction protégée l'écarte.</summary>
    private static bool IsKeptFor(object row) =>
        new[] { "Choice", "ChoiceText" }.Any(p => row.GetType().GetProperty(p)?.GetValue(row) is string text && (text.StartsWith("Conservé pour ", StringComparison.Ordinal) || text.StartsWith("Conservée pour ", StringComparison.Ordinal)));

    /// <summary>Une ligne protégée ou « Conservée » ne se coche pas.</summary>
    private static bool IsGuarded(object row) => row.GetType().GetProperty("IsKept")?.GetValue(row) is true || row.GetType().GetProperty("IsProtected")?.GetValue(row) is true;

    /// <summary>Appui de la souris ; WPF en tire les événements du bouton gauche.</summary>
    internal static void Press(UIElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
        element.RaiseEvent(press);
        if (!press.Handled)
        {
            press.RoutedEvent = Mouse.MouseDownEvent;
            element.RaiseEvent(press);
        }

        element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });
        Mouse.Capture(null);
    }

    /// <summary>Liste sans choix lié : elle agit dès qu'un élément est pris, puis revient à son titre.</summary>
    private static bool IsMenu(ComboBox box) =>
        new[] { Selector.SelectedItemProperty, Selector.SelectedValueProperty, Selector.SelectedIndexProperty, ComboBox.TextProperty }.All(p => BindingOperations.GetBindingExpressionBase(box, p) is null);

    private static string? Take(GuiSession session, ComboBox box, GestureDoubles doubles)
    {
        var before = ButtonAudit.Picture(session, doubles);

        // Un modèle déjà dans la liste n'y est pas ajouté deux fois.
        for (var i = box.Items.Count - 1; i >= 0; i--)
        {
            box.SetCurrentValue(Selector.SelectedIndexProperty, i);
            WpfHost.Pump(TimeSpan.FromMilliseconds(10));
            if (box.SelectedIndex >= 0)
            {
                return "la liste ne revient pas à son titre";
            }

            if (ButtonAudit.Picture(session, doubles) != before)
            {
                return null;
            }
        }

        return "aucun choix ne change rien";
    }

    /// <summary>Onglets contenus dans ceux de la page : <see cref="GuiSession.Show"/> ne parcourt que ces derniers.</summary>
    private static bool IsInner(DependencyObject tabs)
    {
        for (var parent = VisualTreeHelper.GetParent(tabs); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is TabControl)
            {
                return true;
            }
        }

        return false;
    }

    private static string? Open(TabControl tabs, Action inside)
    {
        var before = tabs.SelectedIndex;
        foreach (var tab in Enumerable.Range(0, tabs.Items.Count).Where(i => i != before))
        {
            tabs.SelectedIndex = tab;
            WpfHost.Pump(TimeSpan.FromMilliseconds(10));
            inside();
        }

        tabs.SelectedIndex = before;
        WpfHost.Pump(TimeSpan.FromMilliseconds(10));
        return null;
    }

    /// <summary>Choisit un autre nœud, puis en ouvre un qui est fermé.</summary>
    private static string? Follow(GuiSession session, TreeView tree)
    {
        var nodes = LayoutAudit.VisibleElements(tree).OfType<TreeViewItem>().ToList();
        if (nodes.Find(n => !n.IsSelected && n.DataContext != tree.SelectedItem) is not { } other)
        {
            return string.Empty;
        }

        var before = ButtonAudit.Picture(session, null);
        other.IsSelected = true;
        WpfHost.Pump(TimeSpan.FromMilliseconds(10));
        session.Wait(session.Host.Main.SelectedPage!);
        if (ButtonAudit.Picture(session, null) == before)
        {
            return "un autre nœud ne montre rien d'autre";
        }

        if (LayoutAudit.VisibleElements(tree).OfType<TreeViewItem>().FirstOrDefault(n => n is { IsExpanded: false, HasItems: true }) is { } closed)
        {
            closed.IsExpanded = true;
            WpfHost.PumpWhile(() => closed.Items.Count == 0 || !LayoutAudit.VisibleElements(closed).OfType<TreeViewItem>().Skip(1).Any(), TimeSpan.FromSeconds(3));
            return LayoutAudit.VisibleElements(closed).OfType<TreeViewItem>().Skip(1).Any() ? null : "un nœud ouvert ne montre rien";
        }

        return null;
    }

    /// <summary>La date s'écrit comme en français, quelle que soit la langue de Windows.</summary>
    private static string? WriteDate(DatePicker picker)
    {
        if (BindingOperations.GetBindingExpression(picker, DatePicker.SelectedDateProperty) is not { ResolvedSource: { } source } binding
            || LayoutAudit.VisibleElements(picker).OfType<DatePickerTextBox>().FirstOrDefault() is not { } box)
        {
            return string.Empty;
        }

        var property = source.GetType().GetProperty(binding.ResolvedSourcePropertyName)!;
        var before = property.GetValue(source);
        box.Focus();
        box.Text = "03/02/2031";
        KeyAudit.Play(box, Key.Enter, ModifierKeys.None);
        WpfHost.Pump(TimeSpan.FromMilliseconds(5));
        var received = property.GetValue(source);
        property.SetValue(source, before);
        WpfHost.Pump(TimeSpan.FromMilliseconds(5));
        return received is not DateTime date || date.Date != new DateTime(2031, 2, 3) ? $"« 03/02/2031 » devient « {received:yyyy-MM-dd} »" : null;
    }

    private static bool HasKeyHandler(UIElement element) => KeyAudit.HasHandler(element, Keyboard.PreviewKeyDownEvent) || KeyAudit.HasHandler(element, Keyboard.KeyDownEvent);

    /// <summary>Champ dont la vue écoute les touches : Entrée y écrit la saisie, sans attendre la sortie du champ.</summary>
    private static string? Validate(TextBox box)
    {
        if (BindingOperations.GetBindingExpression(box, TextBox.TextProperty) is not { } binding)
        {
            return string.Empty;
        }

        var before = box.Text;
        box.Focus();
        box.SetCurrentValue(TextBox.TextProperty, before.Length == 0 ? "essai" : before + "1");
        var waited = binding.IsDirty;
        KeyAudit.Play(box, Key.Enter, ModifierKeys.None);
        WpfHost.Pump(TimeSpan.FromMilliseconds(5));
        var problem = waited && binding is { IsDirty: true, HasValidationError: false } ? "Entrée n'écrit pas la saisie" : null;
        box.SetCurrentValue(TextBox.TextProperty, before);
        binding.UpdateSource();
        return problem;
    }
}
