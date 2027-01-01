using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Registry;
using Ntlike.App.ViewModels.Remove;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>
/// Actionne les cases, boutons radio, listes, sections repliées, mots de passe et champs affichés comme le ferait l'utilisateur, puis compare
/// ce que montre le contrôle avec ce que le programme a reçu. Une liaison qui garde la valeur pour elle ne se voit pas à l'écran, et WPF n'en
/// dit rien.
/// </summary>
internal sealed class ChoiceAudit
{
    /// <summary>Contrôles essayés pour une même propriété d'une même page : les lignes suivantes d'un tableau ont le même modèle.</summary>
    private const int PerProperty = 3;

    /// <summary>Une liste plus longue est un catalogue : ses lignes montrent toutes la même chose.</summary>
    private const int LongList = 25;

    /// <summary>Un choix peut en montrer un autre, qui en montre un troisième.</summary>
    private const int MaximumDepth = 3;

    private const string Password = "Essai é 1";

    /// <summary>Un choix peut attendre la fin d'un calcul fait en arrière-plan, comme les dépendances d'un paquet Linux.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    private readonly Dictionary<string, int> _tried = new(StringComparer.Ordinal);
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _kinds = new(StringComparer.Ordinal);
    private int _depth;

    /// <summary>Contrôles essayés, par type.</summary>
    public IReadOnlyDictionary<string, int> Kinds => _kinds;

    /// <summary>Écarts entre l'écran et le programme.</summary>
    public List<string> Problems { get; } = [];

    /// <summary>Essaie ce que <paramref name="root"/> montre et qui ne l'a pas encore été ; un choix peut faire apparaître d'autres contrôles.</summary>
    /// <param name="root">Fenêtre ou page.</param>
    /// <param name="page">Nom de la page : un contrôle présent dans plusieurs de ses états n'est essayé qu'une fois.</param>
    /// <param name="scenario">Scénario affiché, pour les problèmes.</param>
    /// <param name="type">Essaie les champs affichés : un choix peut en montrer d'autres.</param>
    public void TryAll(DependencyObject root, string page, string scenario, Action? type = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        TryAll(root, page, scenario, type, new HashSet<FrameworkElement>());
    }

    /// <param name="shown">Déjà montrés avant le choix en cours : leur tour viendra, et l'un d'eux pourrait fermer ce que ce choix vient d'ouvrir.</param>
    private void TryAll(DependencyObject root, string page, string scenario, Action? type, IReadOnlySet<FrameworkElement> shown)
    {
        for (var found = true; found;)
        {
            found = false;
            foreach (var choice in LayoutAudit.VisibleElements(root).Where(e => !shown.Contains(e)).ToList().Select(e => e.IsVisible ? Find(e, page, scenario) : null).OfType<Choice>())
            {
                found = true;
                Report(choice);
            }
        }

        void Report(Choice choice)
        {
            var before = choice is { IsFirst: true, Element: ToggleButton or Selector or Expander } ? LayoutAudit.VisibleElements(root).ToHashSet() : [];
            string? problem;
            try
            {
                problem = Try(choice, () => Reveal(before));
            }
            catch (Exception exception) when (exception is InvalidOperationException or TargetInvocationException or ElementNotEnabledException)
            {
                problem = exception.GetBaseException().Message;
            }

            if (problem is not null)
            {
                Problems.Add($"{page} ({scenario}), « {choice.Name} », {choice.Property} : {problem}");
            }
        }

        // Le choix est fait et pas encore défait : ce qu'il montre ne se verra peut-être nulle part ailleurs.
        void Reveal(IReadOnlySet<FrameworkElement> before)
        {
            if (_depth >= MaximumDepth)
            {
                return;
            }

            _depth++;
            try
            {
                foreach (var section in LayoutAudit.VisibleElements(root).OfType<Expander>().Where(e => !e.IsExpanded && !before.Contains(e)).ToList())
                {
                    section.IsExpanded = true;
                }

                Settle();
                type?.Invoke();
                TryAll(root, page, scenario, type, before);
            }
            finally
            {
                _depth--;
            }
        }
    }

    private Choice? Find(FrameworkElement element, string page, string scenario)
    {
        if (!element.IsEnabled)
        {
            return null;
        }

        DependencyProperty? property = element switch
        {
            ToggleButton => ToggleButton.IsCheckedProperty,
            Expander => Expander.IsExpandedProperty,
            Selector => new[] { Selector.SelectedItemProperty, Selector.SelectedValueProperty, Selector.SelectedIndexProperty }
                .FirstOrDefault(p => BindingOperations.GetBindingExpression(element, p) is not null),
            PasswordBox => PasswordBoxAssistant.BoundPasswordProperty,
            TextBox { IsReadOnly: false } => TextBox.TextProperty,
            _ => null,
        };
        if (property is null
            || BindingOperations.GetBindingExpression(element, property) is not { ResolvedSource: { } source } expression
            || source is DependencyObject
            || source.GetType().GetProperties().FirstOrDefault(p => p.Name == expression.ResolvedSourcePropertyName && p.GetIndexParameters().Length == 0) is not { } sourceProperty)
        {
            return null;
        }

        // Le journal et la barre de titre sont les mêmes sur toutes les pages.
        page = ButtonAudit.ViewOf(element) == nameof(MainWindow) ? nameof(MainWindow) : page;
        var bound = $"{source.GetType().Name}.{sourceProperty.Name}";
        var name = AutomationProperties.GetName(element) is { Length: > 0 } label ? label : (element as ContentControl)?.Content as string ?? string.Empty;
        var kind = element.GetType().Name;
        var key = $"{page}|{kind}|{bound}";
        WindowWalk.Note("choix " + key, scenario);
        WindowWalk.Reach(element, kind, expression.ParentBinding);
        if (_names.Contains($"{key}|{name}") || _tried.GetValueOrDefault(key) >= PerProperty)
        {
            return null;
        }

        _names.Add($"{key}|{name}");
        _tried[key] = _tried.GetValueOrDefault(key) + 1;
        _kinds[kind] = _kinds.GetValueOrDefault(kind) + 1;
        return new Choice(element, expression, source, sourceProperty, bound, name, _tried[key] == 1);
    }

    /// <summary>Fait le geste, puis le défait.</summary>
    private static string? Try(Choice choice, Action reveal)
    {
        switch (choice.Element)
        {
            case RadioButton { IsChecked: true }:
                return null;
            case RadioButton radio:
                Pattern<ISelectionItemProvider>(radio, PatternInterface.SelectionItem).Select();
                return Compare(choice, () => radio.IsChecked) ?? (Waits(() => radio.IsChecked == true) ? null : "le clic ne change rien");
            case ToggleButton toggle:
                return Switch(choice, () => toggle.IsChecked, () => Pattern<IToggleProvider>(toggle, PatternInterface.Toggle).Toggle(), reveal);
            case Expander expander:
                return Switch(choice, () => expander.IsExpanded, () =>
                {
                    var peer = Pattern<IExpandCollapseProvider>(expander, PatternInterface.ExpandCollapse);
                    if (expander.IsExpanded)
                    {
                        peer.Collapse();
                    }
                    else
                    {
                        peer.Expand();
                    }
                }, reveal);
            case Selector { Items.Count: > 1 } list:
                return Pick(choice, list, reveal);
            case PasswordBox box:
            {
                var before = box.Password;
                box.Password = Password;
                var problem = Compare(choice, () => box.Password) ?? (box.Password == Password ? null : "le mot de passe n'est pas gardé");
                box.Password = before;
                Settle();
                return problem;
            }

            case TextBox box:
            {
                var before = box.Text;
                Write(box, "9");
                var problem = choice.Expression is { IsDirty: true, HasValidationError: false, Status: BindingStatus.Active } ? "le texte n'arrive pas au programme" : null;
                Write(box, before);
                return problem;
            }

            default:
                return null;
        }

        void Write(TextBox box, string text)
        {
            box.SetCurrentValue(TextBox.TextProperty, text);
            box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, box));
            Settle(choice.Expression.ParentBinding.Delay);
        }
    }

    /// <summary>Contrôle à deux états : un clic le change, un second le remet.</summary>
    private static string? Switch(Choice choice, Func<bool?> read, Action click, Action reveal)
    {
        var before = read();
        var refused = IsRefusal(choice.Source);
        click();
        if (Compare(choice, () => read()) is { } problem)
        {
            return problem;
        }

        if (IsElsewhere(choice))
        {
            return null;
        }

        if (refused ? read() == before : !Waits(() => read() != before))
        {
            return refused || IsRefusal(choice.Source) ? null : "le clic ne change rien";
        }

        if (choice.IsFirst)
        {
            reveal();
        }

        if (IsElsewhere(choice) || !choice.Element.IsEnabled)
        {
            return null;
        }

        click();
        return Compare(choice, () => read());
    }

    /// <summary>Prend l'élément suivant de la liste, puis les autres si elle est courte, puis revient au premier choix.</summary>
    private static string? Pick(Choice choice, Selector list, Action reveal)
    {
        var (before, count) = (list.SelectedIndex, list.Items.Count);
        string? problem = null;
        var isShort = choice.IsFirst && list is ComboBox && count <= LongList;
        foreach (var next in Enumerable.Range(1, count).Select(i => (before + i) % count).Where(IsOffered).Take(isShort ? count : 1).ToList())
        {
            problem ??= Pick(choice, list, next);
            if (isShort && IsSame())
            {
                reveal();
            }

            // Le choix a pu remplacer la ligne, et cette liste avec elle.
            if (!IsSame())
            {
                return problem;
            }
        }

        if (before >= 0)
        {
            list.SetCurrentValue(Selector.SelectedIndexProperty, before);
            Settle();
        }

        return problem;

        bool IsSame() => !IsElsewhere(choice) && list is { IsEnabled: true, HasItems: true } && list.Items.Count == count;

        bool IsOffered(int index) =>
            index != before && list.ItemContainerGenerator.ContainerFromIndex(index) is not UIElement { IsVisible: false } and not UIElement { IsEnabled: false };
    }

    private static string? Pick(Choice choice, Selector list, int next)
    {
        var item = list.Items[next];
        var wanted = choice.Expression.TargetProperty == Selector.SelectedIndexProperty ? next
            : choice.Expression.TargetProperty == Selector.SelectedValueProperty && list.SelectedValuePath is { Length: > 0 } path ? item?.GetType().GetProperty(path)?.GetValue(item)
            : item;
        var state = StateOf(choice.Source);
        list.SetCurrentValue(Selector.SelectedIndexProperty, next);
        if (Compare(choice, () => list.GetValue(choice.Expression.TargetProperty)) is { } problem)
        {
            return problem;
        }

        // Un choix peut trier la liste des lignes, et donc remplacer le contrôle ; une liste d'ajout revient à vide une fois le nom ajouté.
        if (!Waits(() => Equals(Received(choice), wanted) || StateOf(choice.Source) != state))
        {
            return "le choix n'arrive pas au programme";
        }

        return null;
    }

    /// <summary>Choix que le programme écarte, en le montrant ou parce qu'il n'y a rien à choisir.</summary>
    private static bool IsRefusal(object source) => source switch
    {
        // Un essai garde au moins un scénario.
        TrialScenarioItem => true,

        // La ligne dit « Conservé pour … » ; un second clic retire la demande.
        ComponentRow row => row.IsKept,
        ServiceRow row => row.IsKept,
        FogHostsViewModel hosts => hosts.Hosts.Count == 0,
        FogReportsViewModel reports => reports.Rows.Count == 0,
        _ => false,
    };

    /// <summary>La page a retiré la ligne, ou la liste s'est rangée et ce contrôle en montre une autre.</summary>
    private static bool IsElsewhere(Choice choice) =>
        choice.Expression.Status != BindingStatus.Active || !ReferenceEquals(choice.Expression.ResolvedSource, choice.Source) || !choice.Element.IsVisible;

    /// <summary>Écart entre le contrôle et le programme après le geste.</summary>
    private static string? Compare(Choice choice, Func<object?> read)
    {
        Settle(choice.Expression.ParentBinding.Delay);
        if (IsElsewhere(choice))
        {
            return null;
        }

        if (choice.Expression.IsDirty)
        {
            return "la valeur reste dans le contrôle, le programme ne la reçoit pas";
        }

        var (received, shown) = (Received(choice), read());
        return Equals(received, shown) || (received is null or "" && shown is null or "") ? null : $"le contrôle montre « {shown} », le programme a « {received} »";
    }

    /// <summary>Valeur du programme, telle que le contrôle la montre.</summary>
    private static object? Received(Choice choice)
    {
        var binding = choice.Expression.ParentBinding;
        var value = choice.SourceProperty.GetValue(choice.Source);
        return binding.Converter is { } converter ? converter.Convert(value, choice.Expression.TargetProperty?.PropertyType ?? typeof(object), binding.ConverterParameter, binding.ConverterCulture) : value;
    }

    /// <summary>Valeurs simples de l'objet : elles changent si le programme a reçu un choix que sa propriété ne garde pas.</summary>
    private static string StateOf(object source) => string.Join('|', source.GetType().GetProperties()
        .Where(p => p.GetIndexParameters().Length == 0 && (p.PropertyType == typeof(string) || p.PropertyType.IsValueType || p.PropertyType.IsAssignableTo(typeof(System.Collections.ICollection))))
        .Select(p => p.GetValue(source))
        .Select(v => v is System.Collections.ICollection list ? list.Count : v));

    private static T Pattern<T>(UIElement element, PatternInterface pattern)
        where T : class =>
        UIElementAutomationPeer.CreatePeerForElement(element)?.GetPattern(pattern) as T ?? throw new InvalidOperationException("Contrôle sans accès pour un lecteur d'écran.");

    private static bool Waits(Func<bool> done) => done() || WpfHost.PumpWhile(() => !done(), Patience);

    private static void Settle(int delay = 0)
    {
        if (delay > 0)
        {
            WpfHost.Pump(TimeSpan.FromMilliseconds(delay + 50));
        }

        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.Background);
    }

    private sealed record Choice(FrameworkElement Element, BindingExpression Expression, object Source, PropertyInfo SourceProperty, string Property, string Name, bool IsFirst);
}
