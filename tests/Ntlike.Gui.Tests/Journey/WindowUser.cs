using System.Collections;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Ntlike.Gui.Tests.Journey;

/// <summary>Ce que l'utilisateur voulait faire et n'a pas pu.</summary>
internal sealed class UserException(string message) : Exception(message);

/// <summary>
/// Utilisateur de la fenêtre : il trouve un contrôle par le nom qu'il lit et agit par son <see cref="AutomationPeer"/>, qui refuse un
/// contrôle grisé. Il n'exécute aucune commande et ne modifie aucun ViewModel. Il a son propre fil : la fenêtre vit pendant qu'il attend.
/// </summary>
internal sealed class WindowUser(Dispatcher dispatcher, Func<Window?> window)
{
    /// <summary>Au-delà, la fenêtre ne répond plus : l'essai ne peut pas continuer.</summary>
    private static readonly TimeSpan NoAnswer = TimeSpan.FromMinutes(3);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private readonly HashSet<string> _unnamed = new(StringComparer.Ordinal);
    private long _ownTicks;

    /// <summary>Dernière action, pour situer un ralentissement.</summary>
    public string Action { get; private set; } = "ouverture";

    /// <summary>Temps pris au fil de la fenêtre par les lectures et les images de l'essai lui-même.</summary>
    public TimeSpan OwnTime => Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _ownTicks));

    /// <summary>Contrôles employés qu'un lecteur d'écran ne sait pas nommer.</summary>
    public IReadOnlyCollection<string> Unnamed => _unnamed;

    // ----- Lire -----

    /// <summary>Lit l'état de la fenêtre sur son fil, sans compter ce temps dans ses ralentissements.</summary>
    public T Read<T>(Func<T> read) => On(DispatcherPriority.Background, () =>
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            return read();
        }
        finally
        {
            Interlocked.Add(ref _ownTicks, Stopwatch.GetTimestamp() - start);
        }
    });

    /// <summary>Attend qu'une condition soit vraie.</summary>
    /// <param name="what">Ce qui est attendu, pour le journal.</param>
    /// <param name="condition">Lue sur le fil de la fenêtre.</param>
    public void Wait(string what, Func<bool> condition, TimeSpan? timeout = null)
    {
        if (!IsTrueWithin(condition, timeout ?? Patience))
        {
            throw new UserException($"{what} : toujours pas après {(timeout ?? Patience).TotalSeconds:0} s");
        }
    }

    /// <summary>Vrai dès que la condition l'est, faux après le délai.</summary>
    public bool IsTrueWithin(Func<bool> condition, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (!Read(condition))
        {
            if (clock.Elapsed > timeout)
            {
                return false;
            }

            // Une attente longue interroge moins souvent : la fenêtre n'est pas là pour l'essai.
            Thread.Sleep(clock.Elapsed < TimeSpan.FromSeconds(20) ? 100 : 500);
        }

        return true;
    }

    /// <summary>Textes affichés sous un nom de contrôle, ou dans toute la page.</summary>
    public IReadOnlyList<string> Texts(string? within = null) => Read(() => TextsOf(within is null ? PageRoot() : Find<FrameworkElement>(within))
        .Where(t => t.Length > 0).ToList());

    /// <summary>Vrai si la page montre un texte qui contient celui-ci.</summary>
    public bool Shows(string text) => Texts().Any(t => t.Contains(text, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Vrai si un contrôle visible de la page porte ce nom.</summary>
    public bool Has<T>(string name)
        where T : FrameworkElement => Read(() => Seek<T>(name, PageRoot()) is not null);

    /// <summary>Titre affiché de la page.</summary>
    public string PageTitle => Read(() => Visible(Root()).OfType<ListBox>().FirstOrDefault(l => NameOf(l) == "Navigation")?.SelectedItem is { } item
        ? TextOfItem("Navigation", item) : string.Empty);

    /// <summary>Lignes d'une liste (nombre d'éléments, y compris ceux qu'il faut faire défiler).</summary>
    public int Count(string list) => Read(() => Find<ItemsControl>(list).Items.Count);

    /// <summary>Texte des premières lignes d'une liste.</summary>
    public IReadOnlyList<string> Rows(string list, int count) => Read(() =>
    {
        var control = Find<ItemsControl>(list);
        return Enumerable.Range(0, Math.Min(count, control.Items.Count)).Select(i => Container(control, i)).OfType<FrameworkElement>()
            .Select(c => string.Join(" | ", TextsOf(c).Where(t => t.Length > 0))).ToList();
    });

    /// <summary>Valeur affichée par un champ ou par une liste déroulante.</summary>
    public string Value(string field) => Read(() => Find<Control>(field) switch
    {
        ComboBox { IsEditable: true } combo => combo.Text,
        ComboBox combo => string.Join(" ", TextsOf(combo)),
        TextBox box => box.Text,
        var control => string.Join(" ", TextsOf(control)),
    });

    /// <summary>État d'une case de la ligne qui contient ce texte.</summary>
    public bool? IsRowChecked(string list, string row, string? column = null) => Read(() => CellControl<ToggleButton>(list, row, column).IsChecked);

    // ----- Agir -----

    /// <summary>Va sur une page par la barre latérale ; revient quand sa vue est affichée.</summary>
    public TimeSpan GoTo(string page)
    {
        var clock = Stopwatch.StartNew();
        Choose("Navigation", page);
        Wait($"page « {page} »", () => TextsOf(Root()).Contains(page) && VisualTreeHelper.GetChildrenCount(PageRoot()) > 0);
        Settle();
        return clock.Elapsed;
    }

    /// <summary>Attend que la fenêtre ait fini de s'afficher ; une animation peut l'occuper sans fin.</summary>
    public void Settle()
    {
        try
        {
            dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ApplicationIdle).Task.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
            // La fenêtre vient de se fermer.
        }
    }

    /// <summary>Ouvre un onglet de la page.</summary>
    public void Tab(string name) => Act($"onglet « {name} »", () =>
    {
        var tab = Visible(PageRoot()).OfType<TabItem>().FirstOrDefault(t => TextIs(t, name)) ?? throw new UserException($"Onglet « {name} » introuvable");
        SelectItem((ItemsControl)ItemsControl.ItemsControlFromItemContainer(tab), tab);
    });

    /// <summary>Actionne un bouton de la page, ou de la fenêtre.</summary>
    public void Click(string button, bool inWindow = false, TimeSpan? timeout = null)
    {
        Action = $"bouton « {button} »";
        Wait($"bouton « {button} » utilisable", () => Seek<ButtonBase>(button, inWindow ? Root() : PageRoot()) is { IsEnabled: true }, timeout);
        Act(Action, () => Invoke(Find<ButtonBase>(button, inWindow ? Root() : PageRoot())));
    }

    /// <summary>Actionne un bouton de la ligne qui contient ce texte.</summary>
    public void ClickInRow(string list, string row, string button) =>
        Act($"bouton « {button} » de « {row} »", () => Invoke(Seek<ButtonBase>(button, RowOf(list, row)) ?? throw new UserException($"« {row} » n'a pas de bouton « {button} »")));

    /// <summary>Met une case de la page dans l'état voulu.</summary>
    public void Check(string box, bool value = true) => Act($"case « {box} »", () => Toggle(Find<ToggleButton>(box), value));

    /// <summary>Coche la case d'une ligne ; <paramref name="column"/> départage deux cases de même nom.</summary>
    public void CheckRow(string list, string row, bool value = true, string? column = null) =>
        Act($"case de « {row} »", () => Toggle(CellControl<ToggleButton>(list, row, column), value));

    /// <summary>Choisit une ligne d'une liste.</summary>
    public void Choose(string list, string row) => Act($"« {row} » dans « {list} »", () =>
    {
        var control = Find<ItemsControl>(list, list == "Navigation" ? Root() : null);
        SelectItem(control, RowOf(control, row));
    });

    /// <summary>Ouvre une liste déroulante, y prend un choix et la referme.</summary>
    public void Pick(string combo, string choice) => PickIn(() => Find<ComboBox>(combo), combo, choice);

    /// <summary>Change la liste déroulante d'une ligne.</summary>
    public void PickInRow(string list, string row, string? column, string choice) => PickIn(() => CellControl<ComboBox>(list, row, column), row, choice);

    /// <summary>Ouvre une section repliée.</summary>
    public void Expand(string section) => Act($"section « {section} »", () => Pattern<IExpandCollapseProvider>(Find<Expander>(section), PatternInterface.ExpandCollapse).Expand());

    /// <summary>Remplace le texte d'un champ, puis laisse une liaison différée l'écrire.</summary>
    /// <param name="index">Rang du champ parmi ceux du même nom.</param>
    public void Type(string field, string text, bool inWindow = false, int index = 0)
    {
        Act($"champ « {field} »", () =>
        {
            var box = Visible(inWindow ? Root() : PageRoot()).OfType<Control>()
                .Where(c => c is TextBoxBase or PasswordBox or ComboBox { IsEditable: true } && NameOf(c) == field && c.TemplatedParent is not ComboBox).ElementAtOrDefault(index)
                ?? throw new UserException($"Champ « {field} » introuvable ; la page a {Names<Control>(PageRoot(), c => c is TextBoxBase or PasswordBox or ComboBox)}");
            box.BringIntoView();
            box.Focus();
            Pattern<IValueProvider>(box, PatternInterface.Value).SetValue(text);
        });
        Thread.Sleep(250);
        Settle();
    }

    /// <summary>Touche reçue par un champ, comme si elle venait du clavier.</summary>
    public void Press(string field, Key key, bool inWindow = false) => Act($"touche {key} dans « {field} »", () =>
    {
        var box = Find<Control>(field, inWindow ? Root() : null);
        var source = PresentationSource.FromVisual(box) ?? throw new UserException("La fenêtre n'est pas affichée");
        foreach (var down in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent })
        {
            var e = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = down };
            box.RaiseEvent(e);
            if (e.Handled)
            {
                return;
            }
        }
    });

    /// <summary>
    /// Ctrl et une lettre, tapés pour de bon ; faux si Windows ne donne pas le clavier à la fenêtre (l'appelant prend alors le bouton).
    /// </summary>
    public bool Shortcut(char letter)
    {
        Action = $"Ctrl+{letter}";
        var hasKeyboard = On(DispatcherPriority.Input, () =>
        {
            var main = Main();
            main.Activate();
            return NativeWindows.IsForeground(new WindowInteropHelper(main).Handle);
        });
        if (hasKeyboard)
        {
            NativeWindows.TypeWithControl(letter);
            Thread.Sleep(200);
            Settle();
        }

        return hasKeyboard;
    }

    /// <summary>Champ qui a le clavier, ou null.</summary>
    public string? FocusedField => Read(() => FocusManager.GetFocusedElement(Main()) is FrameworkElement element ? NameOf(element) : null);

    /// <summary>Ferme la fenêtre comme sa croix.</summary>
    public void CloseWindow() => Act("fermeture", () => Pattern<IWindowProvider>(Main(), PatternInterface.Window).Close());

    /// <summary>Enregistre une image de la fenêtre.</summary>
    public void Capture(string path) => Read(() =>
    {
        var main = Main();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(main.ActualWidth), (int)Math.Ceiling(main.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(main);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var stream = File.Create(path);
        encoder.Save(stream);
        return true;
    });

    // ----- Fil de la fenêtre -----

    private void Act(string action, Action act)
    {
        Action = action;
        try
        {
            On(DispatcherPriority.Input, () =>
            {
                act();
                return true;
            });
        }
        catch (ElementNotEnabledException)
        {
            throw new UserException($"{action} : grisé");
        }

        // Un bouton n'exécute sa commande qu'au tour suivant.
        Settle();
    }

    private T On<T>(DispatcherPriority priority, Func<T> function)
    {
        var operation = dispatcher.InvokeAsync(function, priority);
        try
        {
            return operation.Task.WaitAsync(NoAnswer).GetAwaiter().GetResult();
        }
        catch (TimeoutException)
        {
            throw new UserException($"La fenêtre ne répond plus depuis {NoAnswer.TotalMinutes:0} min ({Action})");
        }
        catch (TaskCanceledException)
        {
            throw new UserException($"La fenêtre est fermée ({Action})");
        }
    }

    private Window Main() => window() ?? throw new UserException("La fenêtre n'est pas ouverte");

    private DependencyObject Root() => Main();

    private DependencyObject PageRoot() => (DependencyObject)Main().FindName("PageContent");

    // ----- Trouver -----

    private static IEnumerable<FrameworkElement> Visible(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.TryPop(out var node))
        {
            if (node is UIElement { IsVisible: false })
            {
                continue;
            }

            if (node is FrameworkElement element)
            {
                yield return element;
            }

            for (var i = VisualTreeHelper.GetChildrenCount(node) - 1; i >= 0; i--)
            {
                stack.Push(VisualTreeHelper.GetChild(node, i));
            }
        }
    }

    private T Find<T>(string name, DependencyObject? within = null)
        where T : FrameworkElement
    {
        var root = within ?? PageRoot();
        return Seek<T>(name, root) ?? throw new UserException($"« {name} » introuvable ; il y a {Names<T>(root, _ => true)}");
    }

    private static T? Seek<T>(string name, DependencyObject root)
        where T : FrameworkElement => Visible(root).OfType<T>().Where(e => e.TemplatedParent is not (ComboBox or Expander or DatePicker)).FirstOrDefault(e => TextIs(e, name));

    private static string Names<T>(DependencyObject root, Func<T, bool> filter)
        where T : FrameworkElement
    {
        var names = Visible(root).OfType<T>().Where(filter).Where(e => e is Control).Select(NameOf).Where(n => n.Length is > 0 and < 60).Distinct().Take(25).ToList();
        return names.Count == 0 ? "aucun contrôle de ce genre" : "« " + string.Join(" », « ", names) + " »";
    }

    private static bool TextIs(FrameworkElement element, string name) => string.Equals(NameOf(element), name, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Nom d'un contrôle : celui de l'accessibilité, sinon le texte qu'il montre.</summary>
    private static string NameOf(FrameworkElement element)
    {
        var name = AutomationProperties.GetName(element);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = element switch
            {
                HeaderedContentControl { Header: string header } => header,
                ContentControl { Content: string content } => content,
                TextBlock text => PlainText(text),
                TabItem or ButtonBase => string.Join(" ", TextsOf(element).Where(t => t.Length > 0)),
                _ => string.Empty,
            };
        }

        return Clean(name);
    }

    private static string Clean(string text) =>
        new string([.. text.Replace('\u00a0', ' ').Replace('\u202f', ' ').Where(c => c is not (>= '\ue000' and <= '\uf8ff'))]).ReplaceLineEndings(" ").Trim();

    private static string PlainText(TextBlock text) => new System.Windows.Documents.TextRange(text.ContentStart, text.ContentEnd).Text;

    private static IEnumerable<string> TextsOf(DependencyObject root) => Visible(root).Select(e => e switch
    {
        TextBlock text => Clean(PlainText(text)),
        TextBox box => Clean(box.Text),
        _ => string.Empty,
    });

    private string TextOfItem(string list, object item) =>
        Seek<ItemsControl>(list, Root()) is { } control && control.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement container ? NameOf(container) : string.Empty;

    private FrameworkElement RowOf(string list, string text) => RowOf(Find<ItemsControl>(list), text);

    /// <summary>Ligne dont le nom ou un texte est celui-ci, sinon la première qui le contient.</summary>
    private static FrameworkElement RowOf(ItemsControl list, string text)
    {
        var rows = new List<(FrameworkElement Row, List<string> Texts)>();
        for (var i = 0; i < Math.Min(list.Items.Count, 200); i++)
        {
            if (Container(list, i) is { } row)
            {
                rows.Add((row, [NameOf(row), .. TextsOf(row).Where(t => t.Length > 0)]));
            }
        }

        var found = rows.FirstOrDefault(r => r.Texts.Contains(text, StringComparer.CurrentCultureIgnoreCase)).Row
            ?? rows.FirstOrDefault(r => r.Texts.Any(t => t.Contains(text, StringComparison.CurrentCultureIgnoreCase))).Row;
        return found ?? throw new UserException($"« {text} » absent de « {NameOf(list)} » ({list.Items.Count} lignes) : "
            + string.Join(" / ", rows.Take(6).Select(r => string.Join(" | ", r.Texts.Where(t => t.Length > 0).Distinct().Take(3)))));
    }

    /// <summary>Conteneur d'un élément, amené à l'écran s'il n'existe pas encore.</summary>
    private static FrameworkElement? Container(ItemsControl list, int index)
    {
        if (list.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement { IsLoaded: true } container)
        {
            return container;
        }

        switch (list)
        {
            case DataGrid grid:
                grid.ScrollIntoView(grid.Items[index]);
                break;
            case ListBox box:
                box.ScrollIntoView(box.Items[index]);
                break;
            default:
                return list.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
        }

        list.UpdateLayout();
        return list.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
    }

    private T CellControl<T>(string list, string row, string? column)
        where T : Control
    {
        var controls = Visible(RowOf(list, row)).OfType<T>().Where(c => c is not ToggleButton or CheckBox).ToList();
        var found = column is null
            ? controls.FirstOrDefault()
            : controls.FirstOrDefault(c => Ancestor<DataGridCell>(c)?.Column?.Header is string header && Clean(header) == column);
        return found ?? throw new UserException($"« {row} » de « {list} » n'a pas ce contrôle{(column is null ? string.Empty : $" dans « {column} »")}");
    }

    private static T? Ancestor<T>(DependencyObject node)
        where T : class
    {
        for (var parent = VisualTreeHelper.GetParent(node); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is T found)
            {
                return found;
            }
        }

        return null;
    }

    // ----- Automation -----

    private void Invoke(ButtonBase button)
    {
        button.BringIntoView();
        if (button is ToggleButton)
        {
            throw new UserException($"« {NameOf(button)} » n'est pas un bouton");
        }

        Pattern<IInvokeProvider>(button, PatternInterface.Invoke).Invoke();
    }

    private void Toggle(ToggleButton box, bool value)
    {
        box.BringIntoView();
        if (box is RadioButton)
        {
            Pattern<ISelectionItemProvider>(box, PatternInterface.SelectionItem).Select();
            return;
        }

        var provider = Pattern<IToggleProvider>(box, PatternInterface.Toggle);
        for (var i = 0; i < 3 && provider.ToggleState != (value ? ToggleState.On : ToggleState.Off); i++)
        {
            provider.Toggle();
        }

        if (provider.ToggleState != (value ? ToggleState.On : ToggleState.Off))
        {
            throw new UserException($"« {NameOf(box)} » ne passe pas à {(value ? "coché" : "décoché")}");
        }
    }

    private void PickIn(Func<ComboBox> find, string name, string choice)
    {
        Act($"liste « {name} »", () => Pattern<IExpandCollapseProvider>(find(), PatternInterface.ExpandCollapse).Expand());
        Act($"« {choice} » dans « {name} »", () =>
        {
            var combo = find();
            try
            {
                SelectItem(combo, RowOf(combo, choice));
            }
            finally
            {
                Pattern<IExpandCollapseProvider>(combo, PatternInterface.ExpandCollapse).Collapse();
            }
        });
    }

    private void SelectItem(ItemsControl list, FrameworkElement container)
    {
        var peer = UIElementAutomationPeer.CreatePeerForElement(list) ?? throw new UserException($"« {NameOf(list)} » n'est pas accessible");
        var item = list.ItemContainerGenerator.ItemFromContainer(container);
        var itemPeer = ItemPeers(peer).FirstOrDefault(p => ReferenceEquals(p.Item, item) || Equals(p.Item, item))
            ?? throw new UserException($"« {NameOf(container)} » n'est pas accessible dans « {NameOf(list)} »");
        NoteName(itemPeer, NameOf(container), $"ligne de « {NameOf(list)} »");
        ((ISelectionItemProvider?)itemPeer.GetPattern(PatternInterface.SelectionItem) ?? throw new UserException($"« {NameOf(container)} » ne se choisit pas")).Select();
    }

    /// <summary>Éléments d'une liste, sous leurs groupes s'il y en a.</summary>
    private static IEnumerable<ItemAutomationPeer> ItemPeers(AutomationPeer peer)
    {
        peer.ResetChildrenCache();
        foreach (var child in (IEnumerable?)peer.GetChildren() ?? Array.Empty<AutomationPeer>())
        {
            if (child is ItemAutomationPeer item)
            {
                yield return item;
            }
            else if (child is GroupItemAutomationPeer group)
            {
                foreach (var nested in ItemPeers(group))
                {
                    yield return nested;
                }
            }
        }
    }

    private T Pattern<T>(FrameworkElement element, PatternInterface pattern)
        where T : class
    {
        var peer = UIElementAutomationPeer.CreatePeerForElement(element) ?? throw new UserException($"« {NameOf(element)} » n'est pas accessible");
        NoteName(peer, NameOf(element), element.GetType().Name);
        return !peer.IsEnabled() ? throw new ElementNotEnabledException()
            : peer.GetPattern(pattern) as T ?? throw new UserException($"« {NameOf(element)} » ({element.GetType().Name}) ne se laisse pas employer ainsi ({pattern})");
    }

    private void NoteName(AutomationPeer peer, string name, string kind)
    {
        var spoken = peer.GetName();
        if (string.IsNullOrWhiteSpace(spoken) || spoken.StartsWith("Ntlike.", StringComparison.Ordinal))
        {
            _unnamed.Add($"{kind} « {name} »");
        }
    }
}
