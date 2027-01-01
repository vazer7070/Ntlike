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
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Registry;
using Ntlike.App.ViewModels.Remove;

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

    /// <summary>Désigne la ligne qui reste seule après une recherche.</summary>
    public const string OnlyRow = "";

    /// <summary>Un ordinateur occupé prend son temps : ce délai ne coûte qu'à une attente qui échoue.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);

    private readonly HashSet<string> _unnamed = new(StringComparer.Ordinal);
    private long _ownTicks;

    /// <summary>Dernière action, pour situer un ralentissement.</summary>
    public string Action { get; private set; } = "ouverture";

    /// <summary>Page où il est allé.</summary>
    public string Page { get; private set; } = "Accueil";

    /// <summary>Temps pris au fil de la fenêtre par les lectures et les images de l'essai lui-même.</summary>
    public TimeSpan OwnTime => Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _ownTicks));

    /// <summary>Contrôles employés qu'un lecteur d'écran ne sait pas nommer.</summary>
    public IReadOnlyCollection<string> Unnamed => _unnamed;

    // ----- Lire -----

    /// <summary>Lit l'état de la fenêtre sur son fil, sans compter ce temps dans ses ralentissements.</summary>
    public T Read<T>(Func<T> read) => dispatcher.CheckAccess() ? read() : On(DispatcherPriority.Background, () =>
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
    public bool IsTrueWithin(Func<bool> condition, TimeSpan? timeout = null)
    {
        var clock = Stopwatch.StartNew();
        while (!Read(condition))
        {
            if (clock.Elapsed > (timeout ?? Patience))
            {
                return false;
            }

            // Une attente longue interroge moins souvent : la fenêtre n'est pas là pour l'essai.
            Thread.Sleep(clock.Elapsed < TimeSpan.FromSeconds(20) ? 100 : 500);
        }

        return true;
    }

    /// <summary>Attend la fin de ce que la fenêtre fait : une lecture de la page, ou l'opération de la barre d'état.</summary>
    public void WaitForRest(TimeSpan? timeout = null)
    {
        if (!IsTrueWithin(() => !IsBusy(), timeout ?? TimeSpan.FromMinutes(5)))
        {
            throw new UserException($"page « {Page} » toujours occupée : {Read(() => (Main().DataContext as MainViewModel)?.Busy.Message) ?? "lecture en cours"}");
        }
    }

    private bool IsBusy() => Main().DataContext is MainViewModel { Busy.IsBusy: true } || Visible(PageRoot()).OfType<ProgressBar>().Any(b => b.IsIndeterminate);

    /// <summary>Textes affichés sous un nom de contrôle, ou dans toute la page.</summary>
    public IReadOnlyList<string> Texts(string? within = null) => Read(() => TextsOf(within is null ? PageRoot() : Find<FrameworkElement>(within))
        .Where(t => t.Length > 0).ToList());

    /// <summary>Vrai si la page montre un texte qui contient celui-ci.</summary>
    public bool Shows(string text) => Texts().Any(t => t.Contains(text, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Vrai si un contrôle visible de la page, ou de la fenêtre, porte ce nom.</summary>
    public bool Has<T>(string name, bool inWindow = false)
        where T : FrameworkElement => Read(() => Seek<T>(name, inWindow ? Root() : PageRoot()) is not null);

    /// <summary>Noms des boutons visibles de la page.</summary>
    public IReadOnlyList<string> Buttons => Read(() => Visible(PageRoot()).OfType<ButtonBase>().Where(b => b.IsEnabled).Select(NameOf).Where(n => n.Length > 0).ToList());

    /// <summary>Titre affiché de la page.</summary>
    public string PageTitle => Read(() => Visible(Root()).OfType<ListBox>().FirstOrDefault(l => NameOf(l) == "Navigation")?.SelectedItem is { } item
        ? TextOfItem("Navigation", item) : string.Empty);

    /// <summary>Lignes d'une liste (nombre d'éléments, y compris ceux qu'il faut faire défiler).</summary>
    public int Count(string list) => Read(() => Find<ItemsControl>(list).Items.Count);

    /// <summary>Noms des éléments d'une liste de la fenêtre.</summary>
    public IReadOnlyList<string> Items(string list) => Read(() =>
    {
        var control = Find<ItemsControl>(list, Root());
        return Enumerable.Range(0, control.Items.Count).Select(i => Container(control, i)).OfType<FrameworkElement>().Select(NameOf).ToList();
    });

    /// <summary>Ce que désigne chaque ligne d'une liste, même hors de la vue : le nom que lui donnent DISM ou le registre.</summary>
    public IReadOnlyList<string> Identities(string list) => Read(() => Find<ItemsControl>(list).Items.Cast<object>().Select(item => item switch
    {
        ComponentRow row => row.Identity,
        ContentRow row => row.Id,
        ServiceRow row => row.Name,
        TaskRow row => row.Path,
        _ => item.ToString() ?? string.Empty,
    }).ToList());

    /// <summary>Texte des premières lignes d'une liste.</summary>
    public IReadOnlyList<string> Rows(string list, int count, bool inWindow = false) => Read(() =>
    {
        var control = Find<ItemsControl>(list, inWindow ? Root() : null);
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

    /// <summary>Avancement affiché par une barre, ou null si la page n'en montre pas de ce nom.</summary>
    public double? Progress(string bar) => Read(() => Seek<ProgressBar>(bar, PageRoot())?.Value);

    /// <summary>Barres d'avancement visibles de la page : nom, valeur, ou null quand elle ne la connaît pas.</summary>
    public IReadOnlyList<(string Name, double? Value)> Bars() =>
        Read(() => Visible(PageRoot()).OfType<ProgressBar>().Select(b => (NameOf(b), b.IsIndeterminate ? (double?)null : b.Value)).ToList());

    /// <summary>État d'une case de la ligne qui contient ce texte.</summary>
    public bool? IsRowChecked(string list, string row, string? column = null) => Read(() => CellControl<ToggleButton>(list, row, column).IsChecked);

    // ----- Agir -----

    /// <summary>Donne à la fenêtre sa taille habituelle, qu'un petit écran a pu réduire.</summary>
    /// <returns>Taille obtenue et taille de l'écran.</returns>
    public string Resize(Size size)
    {
        Act("taille de la fenêtre", () => (Main().WindowState, Main().Width, Main().Height) = (WindowState.Normal, size.Width, size.Height));
        return Read(() => $"fenêtre de {Main().ActualWidth:0} × {Main().ActualHeight:0}, écran de {SystemParameters.PrimaryScreenWidth:0} × {SystemParameters.PrimaryScreenHeight:0}");
    }

    /// <summary>Va sur une page par la barre latérale.</summary>
    /// <returns>Temps jusqu'à ce que sa vue soit dessinée.</returns>
    public TimeSpan GoTo(string page)
    {
        (Page, Action) = (page, "ouverture de la page");
        var clock = Stopwatch.StartNew();
        On(DispatcherPriority.Input, () =>
        {
            var list = Find<ItemsControl>("Navigation", Root());
            SelectItem(list, RowOf(list, page));
            return true;
        });

        // Un message de cette priorité passe après la mise en page et le dessin.
        On(DispatcherPriority.Loaded, () => true);
        var length = clock.Elapsed;
        Wait($"page « {page} »", () => PageTitle == page && VisualTreeHelper.GetChildrenCount(PageRoot()) > 0);
        Settle();
        return length;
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

    /// <summary>Coche la case d'une seule ligne et décoche les autres.</summary>
    public void CheckOnly(string list, string row, string column) => Act($"« {row} » seule cochée", () =>
    {
        var control = Find<ItemsControl>(list);
        var wanted = RowOf(control, row);
        for (var i = 0; i < control.Items.Count; i++)
        {
            if (Container(control, i) is { } container)
            {
                Toggle(CellControl<ToggleButton>(container, row, column), ReferenceEquals(container, wanted));
            }
        }
    });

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
        // Les recherches attendent 150 ms sans frappe.
        Thread.Sleep(180);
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
    /// Ctrl et une lettre, tapés pour de bon ; faux si Windows ne donne pas le clavier à la fenêtre ou garde la frappe (l'appelant prend
    /// alors le bouton).
    /// </summary>
    public bool Shortcut(char letter)
    {
        Action = $"Ctrl+{letter}";
        var isReceived = false;
        KeyEventHandler note = (_, e) => isReceived |= e.Key.ToString().Equals(letter.ToString(), StringComparison.OrdinalIgnoreCase);
        var hasKeyboard = On(DispatcherPriority.Input, () =>
        {
            var main = Main();
            main.Activate();
            main.AddHandler(Keyboard.PreviewKeyDownEvent, note, handledEventsToo: true);
            return NativeWindows.IsForeground(new WindowInteropHelper(main).Handle);
        });
        if (hasKeyboard)
        {
            NativeWindows.TypeWithControl(letter);
            IsTrueWithin(() => isReceived, TimeSpan.FromSeconds(10));
            Settle();
        }

        return On(DispatcherPriority.Input, () =>
        {
            Main().RemoveHandler(Keyboard.PreviewKeyDownEvent, note);
            return isReceived;
        });
    }

    /// <summary>Page « Source » : les éditions sont là, et leur détail, lu après, aussi.</summary>
    public bool AreEditionsRead => Has<DataGrid>("Éditions") && Count("Éditions") > 0 && !Texts().Any(t => t.StartsWith("Lecture ", StringComparison.Ordinal));

    /// <summary>Précision qu'un lecteur d'écran ajoute au nom du bouton ; vide sans précision.</summary>
    public string Help(string button) => Read(() => AutomationProperties.GetHelpText(Find<Button>(button, Root())));

    /// <summary>Champ qui a le clavier, ou null.</summary>
    public string? FocusedField => Read(() => FocusManager.GetFocusedElement(Main()) is FrameworkElement element ? NameOf(element) : null);

    /// <summary>Ferme la fenêtre comme sa croix.</summary>
    public void CloseWindow() => Act("fermeture", () => NativeWindows.Close(new WindowInteropHelper(Main()).Handle));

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
        if (dispatcher.CheckAccess())
        {
            throw new InvalidOperationException($"« {action} » dans une attente : la fenêtre ne travaille plus pendant ce temps.");
        }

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
        if (dispatcher.CheckAccess())
        {
            return function();
        }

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

    /// <summary>Ligne dont le nom ou un texte est celui-ci, sinon la première qui le contient ; <see cref="OnlyRow"/> : la seule.</summary>
    private static FrameworkElement RowOf(ItemsControl list, string text)
    {
        if (text == OnlyRow)
        {
            return list.Items.Count == 1 && Container(list, 0) is { } only ? only : throw new UserException($"« {NameOf(list)} » a {list.Items.Count} lignes au lieu d'une");
        }

        // Une ligne sortie de l'écran prête son conteneur à une autre : seul celui qui vient d'être lu est sûr.
        var (near, read) = (-1, new List<string>());
        for (var i = 0; i < Math.Min(list.Items.Count, 200); i++)
        {
            if (Container(list, i) is not { } row)
            {
                continue;
            }

            List<string> texts = [NameOf(row), .. TextsOf(row).Where(t => t.Length > 0)];
            if (texts.Contains(text, StringComparer.CurrentCultureIgnoreCase))
            {
                return row;
            }

            if (near < 0 && texts.Any(t => t.Contains(text, StringComparison.CurrentCultureIgnoreCase)))
            {
                near = i;
            }

            if (read.Count < 6)
            {
                read.Add(string.Join(" | ", texts.Where(t => t.Length > 0).Distinct().Take(3)));
            }
        }

        return (near < 0 ? null : Container(list, near))
            ?? throw new UserException($"« {text} » absent de « {NameOf(list)} » ({list.Items.Count} lignes) : {string.Join(" / ", read)}");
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
        where T : Control => CellControl<T>(RowOf(list, row), row, column);

    private static T CellControl<T>(FrameworkElement container, string row, string? column)
        where T : Control
    {
        var controls = Visible(container).OfType<T>().Where(c => c is not ToggleButton or CheckBox).ToList();
        var found = column is null
            ? controls.FirstOrDefault()
            : controls.FirstOrDefault(c => Ancestor<DataGridCell>(c)?.Column?.Header is string header && Clean(header) == column);
        return found ?? throw new UserException($"« {row} » n'a pas ce contrôle{(column is null ? string.Empty : $" dans « {column} »")}");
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
        if (!box.Focus())
        {
            Ancestor<DataGridCell>(box)?.Focus();
        }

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

        // Un clic donne d'abord le clavier à la ligne : le champ quitté écrit alors sa saisie.
        container.Focus();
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
