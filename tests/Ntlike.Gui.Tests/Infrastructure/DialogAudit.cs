using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Presets;
using Ntlike.Gui.Dialogs;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>
/// Ouvre chaque fenêtre secondaire avec un contenu d'exemple : ses choix, ses boutons, Entrée qui actionne le bouton par défaut et Échap qui
/// referme sans rien changer. Les états sont ceux des essais de chaque fenêtre, qui en vérifient déjà la mise en page.
/// </summary>
internal sealed class DialogAudit(WindowWalk walk)
{
    /// <summary>Un bouton peut fermer la fenêtre : elle est rouverte pour le suivant, au plus ce nombre de fois.</summary>
    private const int MaximumOpenings = 12;

    /// <summary>Fenêtres sans bouton par défaut : elles ne font que montrer, ou leur travail est long et ne part que d'un clic.</summary>
    private static readonly string[] WithoutDefault = ["ConversionDialog", "UsbKeyDialog", "comparer", "modifications", "versions"];

    private static readonly (string State, Action<Action<Window, TestHost>> Open)[] Windows =
    [
        .. new[] { "import", "import-non-repris", "import-remarques", "comparer", "modifications", "versions", "copie", "copie-relire" }
            .Select(s => (s, new Action<Action<Window, TestHost>>(act => ExchangeWindowTests.Show(s, new Size(1060, 680), act)))),
        .. new[] { "vide", "iso", "reunion", "renommer", "linux", "swm", "disque", "en-cours", "terminee", "echec" }
            .Select(s => (s, new Action<Action<Window, TestHost>>(act => ConversionDialogTests.Show(s, new Size(860, 680), act)))),
        .. new[] { "cles", "tous", "creation", "prete", "echec", "linux" }
            .Select(s => (s, new Action<Action<Window, TestHost>>(act => UsbKeyDialogTests.Show(s, new Size(740, 560), act)))),
        .. new[] { "modele", "tous", "adresse" }
            .Select(s => (s, new Action<Action<Window, TestHost>>(act => DriverPackPickerDialogTests.Show(s, new Size(940, 600), inspect: act)))),
    ];

    /// <summary>États dont le passage ordinaire actionne aussi les boutons : un par fenêtre.</summary>
    private static readonly string[] Usual = ["import", "modifications", "versions", "copie", "iso", "cles", "modele"];

    public List<string> Problems { get; } = [];

    /// <summary>Fenêtres ouvertes.</summary>
    public int Opened { get; private set; }

    public void Visit()
    {
        var exceptions = new List<string>();
        void OnException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            exceptions.Add("exception : " + e.Exception);
            e.Handled = true;
        }

        Application.Current.DispatcherUnhandledException += OnException;
        try
        {
            foreach (var (state, open) in Windows)
            {
                Visit(state, open, exceptions, !WindowWalk.IsTyping && (!WindowWalk.IsUsual || Usual.Contains(state)));
            }

            VisitSmallDialogs();
        }
        finally
        {
            Application.Current.DispatcherUnhandledException -= OnException;
        }

        Problems.AddRange(exceptions);
    }

    /// <param name="presses">Faux : ses champs et ses choix seulement, sans ses boutons, déjà essayés dans un autre état.</param>
    private void Visit(string state, Action<Action<Window, TestHost>> open, List<string> exceptions, bool presses)
    {
        var again = true;
        var hasDefault = false;
        for (var i = 0; again && i < MaximumOpenings; i++)
        {
            var isFirst = i == 0;
            open((window, host) =>
            {
                Opened++;
                WindowWalk.Trace($"{window.GetType().Name} {state}");
                if (isFirst)
                {
                    again = presses;
                    void TypeAll() => walk.TypeAll(window, window.GetType().Name, state);
                    TypeAll();
                    walk.Choices.TryAll(window, window.GetType().Name + "-" + state, state, TypeAll);
                    walk.Sorts.SortAll(window, window.GetType().Name, state);
                    walk.Drops.DropOn(window, state);
                    hasDefault = CheckDefault(window, state) && presses;
                    CheckCancel(window, state, host);
                    return;
                }

                again = walk.Buttons.PressDialog(
                    window,
                    state,
                    () => string.Join('|', host.Dialogs.Messages.Count, host.Dialogs.Asked.Count, host.Clipboard.Text, host.Processes.Requests.Count),
                    () => Take(host, exceptions));
            });
        }

        if (hasDefault)
        {
            // Entrée part d'un champ, comme à l'ouverture.
            open((window, _) =>
            {
                Opened++;
                var button = DefaultOf(window)!;
                if (button.IsEnabled && !Clicks(window, button, Key.Enter))
                {
                    Problems.Add($"{window.GetType().Name} [{state}] : Entrée n'actionne pas « {ButtonAudit.NameOf(button)} »");
                }
            });
        }

        Problems.AddRange(exceptions.Select(e => $"{state} : {e}"));
        exceptions.Clear();
    }

    private static Button? DefaultOf(Window window) => LayoutAudit.VisibleElements(window).OfType<Button>().FirstOrDefault(b => b.IsDefault);

    private bool CheckDefault(Window window, string state)
    {
        if (DefaultOf(window) is not null)
        {
            return true;
        }

        if (!WithoutDefault.Contains(window.GetType().Name) && !WithoutDefault.Contains(state.Split('-')[0]))
        {
            Problems.Add($"{window.GetType().Name} [{state}] : aucun bouton par défaut");
        }

        return false;
    }

    /// <summary>Échap actionne le bouton d'annulation, qui ferme une fenêtre modale sans rien demander.</summary>
    private void CheckCancel(Window window, string state, TestHost host)
    {
        var name = $"{window.GetType().Name} [{state}]";
        var asked = host.Dialogs.Asked.Count;
        if (LayoutAudit.VisibleElements(window).OfType<Button>().FirstOrDefault(b => b.IsCancel) is not { } button)
        {
            Problems.Add($"{name} : aucun bouton d'annulation");
        }
        else if (!Clicks(window, button, Key.Escape))
        {
            Problems.Add($"{name} : Échap n'actionne pas « {ButtonAudit.NameOf(button)} »");
        }
        else if (host.Dialogs.Asked.Count != asked)
        {
            Problems.Add($"{name} : Échap demande un fichier");
        }
    }

    private static List<string> Take(TestHost host, List<string> exceptions)
    {
        List<string> problems = [.. exceptions, .. host.Dialogs.Messages.Where(m => m.Kind == "error").Select(m => $"message d'erreur : {m.Title} — {m.Message}")];
        exceptions.Clear();
        host.Dialogs.Messages.Clear();
        return problems;
    }

    /// <summary>Vrai si la touche, tapée dans la fenêtre, actionne ce bouton.</summary>
    private static bool Clicks(Window window, Button button, Key key)
    {
        var clicked = false;
        button.Click += (_, _) => clicked = true;
        window.Activate();
        if (Keyboard.FocusedElement is not DependencyObject focused || Window.GetWindow(focused) != window)
        {
            window.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }

        Send(window, key);
        return clicked;
    }

    /// <summary>La touche passe par le gestionnaire d'entrée : c'est lui qui trouve les boutons par défaut et d'annulation.</summary>
    private static void Send(Window window, Key key)
    {
        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
        WpfHost.Pump(TimeSpan.FromMilliseconds(30));
    }

    private void VisitSmallDialogs()
    {
        Expect("texte, Entrée", "Bureau", () => InputDialog.Prompt(null, "Renommer", "Nom", "Salle", isSecret: false), w => Fill(w, "Bureau", Key.Enter));
        Expect("texte, Échap", null, () => InputDialog.Prompt(null, "Renommer", "Nom", "Salle", isSecret: false), w => Fill(w, "Bureau", Key.Escape));
        Expect("texte, OK", "Salle", () => InputDialog.Prompt(null, "Renommer", "Nom", "Salle", isSecret: false), w => Click(w, "OK"));
        Expect("texte, Annuler", null, () => InputDialog.Prompt(null, "Renommer", "Nom", "Salle", isSecret: false), w => Click(w, "Annuler"));
        Expect("secret, Entrée", "Secret1", () => InputDialog.Prompt(null, "Clé", "Clé de produit", null, isSecret: true), w =>
        {
            LayoutAudit.VisibleElements(w).OfType<PasswordBox>().Single().Password = "Secret1";
            Send(w, Key.Enter);
        });
        Expect("secret, Échap", null, () => InputDialog.Prompt(null, "Clé", "Clé de produit", null, isSecret: true), w => Send(w, Key.Escape));

        var current = new PresetProperties("Salle 204", "Postes de la salle 204", "Atelier");
        Expect("propriétés, Entrée", "Bureau", () => PresetPropertiesDialog.Edit(null, current)?.Name, w => Fill(w, "Bureau", Key.Enter));
        Expect("propriétés, OK", current, () => PresetPropertiesDialog.Edit(null, current), w => Click(w, "OK"));
        Expect("propriétés, Échap", null, () => PresetPropertiesDialog.Edit(null, current), w => Fill(w, "Bureau", Key.Escape));
        Expect("propriétés sans nom, Entrée", null, () => PresetPropertiesDialog.Edit(null, current), w =>
        {
            Fill(w, " ", Key.Enter);
            Send(w, Key.Escape);
        });

        var replaced = new PresetSaveWarning(@"C:\Presets\salle-204.ntlike.json", ["1 propriété inconnue sera perdue."], ReplacesFile: true);
        var created = replaced with { ReplacesFile = false };
        Expect("remplacer, Entrée", PresetSaveChoice.SaveAs, () => PresetSaveDialog.Confirm(null, replaced), w => Send(w, Key.Enter));
        Expect("remplacer, Échap", PresetSaveChoice.Cancel, () => PresetSaveDialog.Confirm(null, replaced), w => Send(w, Key.Escape));
        Expect("enregistrer, Entrée", PresetSaveChoice.Cancel, () => PresetSaveDialog.Confirm(null, created), w => Send(w, Key.Enter));
        Expect("enregistrer, bouton", PresetSaveChoice.Save, () => PresetSaveDialog.Confirm(null, created), w =>
            LayoutAudit.VisibleElements(w).OfType<Button>().First(b => b is { IsCancel: false, IsDefault: false }).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));

        var templates = PresetTemplates.List();
        Expect("modèle, Entrée", templates[0].Id, () => PresetTemplateDialog.Choose(null, templates)?.TemplateId, w => Send(w, Key.Enter));
        Expect("modèle, Créer", templates[1].Id, () => PresetTemplateDialog.Choose(null, templates)?.TemplateId, w =>
        {
            LayoutAudit.VisibleElements(w).OfType<ListBox>().First().SelectedIndex = 1;
            Click(w, "Créer");
        });
        Expect("modèle, double-clic", templates[1].Id, () => PresetTemplateDialog.Choose(null, templates)?.TemplateId, w =>
        {
            var list = LayoutAudit.VisibleElements(w).OfType<ListBox>().First();
            list.SelectedIndex = 1;
            KeyAudit.DoubleClick(LayoutAudit.VisibleElements(list.ItemContainerGenerator.ContainerFromIndex(1)).OfType<TextBlock>().First());
        });
        Expect("modèle, Échap", null, () => PresetTemplateDialog.Choose(null, templates), w => Send(w, Key.Escape));
    }

    /// <summary>Ouvre une boîte modale, y fait un geste et compare sa réponse ; ses textes sont lus à la taille d'ouverture et à la plus petite.</summary>
    private void Expect(string name, object? expected, Func<object?> open, Action<Window> act)
    {
        using var listener = BindingErrorListener.Attach();
        var before = Application.Current.Windows.OfType<Window>().ToHashSet();
        var acted = false;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            var window = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => !before.Contains(w));
            if (window is null)
            {
                return;
            }

            acted = true;
            Opened++;
            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            Problems.AddRange(LayoutAudit.Inspect((FrameworkElement)window.Content).Select(p => $"{name} : {p}"));
            if (window.SizeToContent == SizeToContent.Manual)
            {
                (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
                WpfHost.Pump(TimeSpan.FromMilliseconds(50));
                Problems.AddRange(LayoutAudit.Inspect((FrameworkElement)window.Content).Select(p => $"{name}, taille minimale : {p}"));
            }

            act(window);
            if (window.IsVisible)
            {
                Problems.Add($"{name} : la boîte reste ouverte");
                window.Close();
            }
        });
        var answer = open();
        if (!acted || !Equals(answer, expected))
        {
            Problems.Add($"{name} : « {answer} » au lieu de « {expected} »");
        }

        Problems.AddRange(listener.TakeErrors().Select(e => $"{name} : {e}"));
    }

    private static void Fill(Window window, string text, Key key)
    {
        var box = LayoutAudit.VisibleElements(window).OfType<TextBox>().First();
        box.Focus();
        box.Text = text;
        Send(window, key);
    }

    private static void Click(Window window, string name)
    {
        ButtonAudit.Invoke(LayoutAudit.VisibleElements(window).OfType<Button>().Single(b => ButtonAudit.NameOf(b) == name));
        WpfHost.Pump(TimeSpan.FromMilliseconds(30));
    }
}
