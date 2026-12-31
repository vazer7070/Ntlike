using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Gui.Views.Deploy;

namespace Ntlike.Gui.Tests;

/// <summary>Saisie au clavier dans la vraie fenêtre : ce qui est tapé reste dans le champ, et arrive dans le preset.</summary>
public class TypingTests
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

    /// <summary>Un seul passage sur toutes les pages, qui dure plusieurs minutes, sert aux deux essais suivants.</summary>
    private static readonly Lazy<(HashSet<string> Fields, List<string> Problems, ChoiceAudit Choices)> Everywhere = new(() =>
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var choices = new ChoiceAudit();
        var problems = GuiScenario.All.SelectMany(s => WpfHost.Run(() => TypeEverywhere(s, seen, choices))).ToList();
        return (seen, problems, choices);
    });

    [Fact]
    public void EveryFieldKeepsWhatIsTyped()
    {
        var (fields, problems, _) = Everywhere.Value;

        Assert.True(fields.Count > 200, $"{fields.Count} champs seulement.");
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>Case, bouton radio, liste, section repliée, mot de passe : le programme reçoit le choix dès le geste.</summary>
    [Fact]
    public void EveryChoiceReachesTheProgram()
    {
        var choices = Everywhere.Value.Choices;
        var tried = string.Join(", ", choices.Kinds.Select(k => $"{k.Value} {k.Key}"));

        Assert.True(choices.Problems.Count == 0, string.Join(Environment.NewLine, choices.Problems));
        Assert.True(new[] { nameof(CheckBox), nameof(ComboBox), nameof(ListBox), nameof(RadioButton), nameof(PasswordBox), nameof(Expander) }.All(choices.Kinds.ContainsKey) && choices.Kinds.Values.Sum() > 400, tried);
    }

    /// <summary>Un raccourci, un bouton et la fermeture laissent le focus dans le champ : sa saisie est écrite d'abord.</summary>
    [Theory]
    [InlineData("raccourci")]
    [InlineData("bouton")]
    [InlineData("fermeture")]
    public void TheFocusedFieldIsWrittenFirst(string action)
    {
        var (before, after, confirmations) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get(GuiScenario.Empty), Tall);
            var box = SystemField(session, out var image);
            Type(box, "9");
            var typed = image.OsId;
            switch (action)
            {
                case "raccourci":
                    box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, 0, Key.F12) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    break;
                case "bouton":
                    var button = LayoutAudit.VisibleElements(session.Window).OfType<Button>().First(b => b.Command == session.Host.Main.ToggleLogCommand);
                    ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
                    break;
                default:
                    session.Host.Dialogs.ConfirmAnswer = false;
                    session.Window.Close();
                    break;
            }

            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            return (typed, image.OsId, session.Host.Dialogs.Messages.Count(m => m.Kind != "error"));
        });

        Assert.Null(before);
        Assert.Equal(9, after);
        Assert.Equal(action == "fermeture" ? 1 : 0, confirmations);
    }

    /// <summary>Un champ qui propose une valeur ne la montre plus sous la saisie, et garde un texte refusé avec son erreur.</summary>
    [Fact]
    public void TheHintLeavesWithTheFirstCharacter_AndARefusedTextStays()
    {
        var (hint, typing, shown, error) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get(GuiScenario.Empty), Tall);
            var box = SystemField(session, out _);
            var field = (FogIdFieldViewModel)box.DataContext;
            var view = LayoutAudit.VisibleElements(session.Window).OfType<FogIdFieldView>().First(v => v.DataContext == field);
            var before = Hints();
            Type(box, "abc");
            var during = Hints();
            BindingOperations.GetBindingExpression(box.TemplatedParent, ComboBox.TextProperty)!.UpdateSource();
            WpfHost.Pump(TimeSpan.FromMilliseconds(50));
            return (before, during, box.Text, field.Error);

            int Hints() => LayoutAudit.VisibleElements(view).OfType<TextBlock>().Count(t => t.Text == field.Placeholder);
        });

        Assert.Equal((1, 0), (hint, typing));
        Assert.Equal("abc", shown);
        Assert.NotNull(error);
    }

    /// <summary>Champ « Système » de la page FOG, écrit à la sortie du champ.</summary>
    private static TextBox SystemField(GuiSession session, out FogOptions options)
    {
        var page = session.Host.Main.VisiblePages.OfType<FogViewModel>().Single();
        options = session.Host.Session.Preset.Deployment.Fog;
        foreach (var _ in session.Show(page, audit: false))
        {
            if (Fields(session.Window).FirstOrDefault(b => b.DataContext == page.Image.System) is { } box)
            {
                return box;
            }
        }

        throw new InvalidOperationException("Champ « Système » introuvable.");
    }

    private static List<string> TypeEverywhere(GuiScenario scenario, HashSet<string> seen, ChoiceAudit choices)
    {
        var problems = new List<string>();
        using var session = new GuiSession(scenario, Tall);
        foreach (var page in session.Host.Main.VisiblePages.Where(scenario.Concerns).ToList())
        {
            foreach (var report in session.Show(page, audit: false))
            {
                foreach (var box in Fields(session.Window).ToList())
                {
                    if (Describe(box) is not { } field || !seen.Add(field.Key) || !box.IsVisible)
                    {
                        continue;
                    }

                    var before = box.Text;
                    var text = OtherTexts.GetValueOrDefault(field.Property, Text);
                    Type(box, text);

                    // Une liste modifiable complète la saisie avec la casse de ses éléments.
                    if (!string.Equals(box.Text, text, box.TemplatedParent is ComboBox ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    {
                        problems.Add($"{report.Name} ({scenario.Name}), « {field.Label} », {field.Property} : « {text} » devient « {box.Text} »");
                    }

                    box.Text = before;
                }

                choices.TryAll(session.Window, report.Name, scenario.Name);
                problems.AddRange(session.TakeExceptions().Select(e => $"{report.Name} ({scenario.Name}) : {e}"));
            }
        }

        return problems;
    }

    /// <summary>Champs modifiables visibles, celui d'une liste modifiable compris.</summary>
    private static IEnumerable<TextBox> Fields(Window window) =>
        LayoutAudit.VisibleElements(window).OfType<TextBox>().Where(b => b is { IsEnabled: true, IsReadOnly: false });

    /// <summary>Propriété liée et libellé, ou null si le champ n'est pas lié.</summary>
    private static (string Key, string Property, string Label)? Describe(TextBox box)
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
        return ($"{property}|{label}", property, label);
    }

    /// <summary>
    /// Remplace le texte par une frappe caractère par caractère ; la liaison peut le réécrire à chaque fois. Une pause après une espace laisse
    /// à une liaison différée le temps d'écrire.
    /// </summary>
    private static void Type(TextBox box, string text)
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
