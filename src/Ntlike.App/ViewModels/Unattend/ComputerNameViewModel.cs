using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Nom de l'ordinateur, commun aux pages « Fichier de réponses » et « Domaine ».</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Unattend.ComputerNameView</c>.</remarks>
public sealed partial class ComputerNameViewModel : SectionViewModel
{
    private const string IgnoredPath = "unattend.computerNameIgnoredAddresses";

    public ComputerNameViewModel(ProjectSession session, SecretStore secrets, Action changed)
        : base(session, secrets, changed)
    {
        Name = Text("unattend.computerName", "Nom", () => Options.ComputerName, v =>
        {
            Options.ComputerName = v;
            OnPropertyChanged(nameof(IsComputed));
        });
        ModeIssue = Slot("unattend.computerNameMode");
        AddressIssue = Slot("unattend.computerNameAddress");
        IgnoredAddresses = Text(
            IgnoredPath,
            "Adresses ignorées",
            () => Options.ComputerNameIgnoredAddresses is { Count: > 0 } values ? string.Join(" ; ", values) : null,
            v => Options.ComputerNameIgnoredAddresses = [.. (v ?? string.Empty).Split([';', ',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)],
            "Docks et adaptateurs USB : adresses ou préfixes, séparés par des points-virgules");
        IgnoredAddresses.Placeholder = "00:50:B6 ; A4:BB:6D:01:02:03";
        OnReload(Refresh);
        Refresh();
    }

    public IReadOnlyList<Choice<ComputerNameMode>> Modes => UnattendText.NameModes;

    public ComputerNameMode Mode
    {
        get => Options.ComputerNameMode;
        set
        {
            if (Write(Options.ComputerNameMode, value, v => Options.ComputerNameMode = v))
            {
                Refresh();
            }
        }
    }

    /// <summary>Nom fixe, modèle, ou nom proposé.</summary>
    public TextFieldViewModel Name { get; }

    public IssueSlot ModeIssue { get; }

    /// <summary>Jetons d'un modèle ou d'un nom proposé, ajoutés d'un clic à la fin du nom.</summary>
    public IReadOnlyList<Choice<string>> Tokens { get; } =
    [
        new("{SERIAL:8}", "Fin du numéro de série"),
        new("{MAC:6}", "Fin de l'adresse MAC"),
        new("{MAC:12}", "Adresse MAC entière"),
        new("{RANDOM:5}", "Caractères aléatoires"),
    ];

    /// <summary>Cartes dont l'adresse peut nommer le poste.</summary>
    public IReadOnlyList<Choice<ComputerNameAddress>> Addresses => UnattendText.NameAddresses;

    public ComputerNameAddress Address
    {
        get => Options.ComputerNameAddress;
        set => Write(Options.ComputerNameAddress, value, v => Options.ComputerNameAddress = v);
    }

    public IssueSlot AddressIssue { get; }

    /// <summary>Adresses et préfixes jamais utilisés pour le nom.</summary>
    public TextFieldViewModel IgnoredAddresses { get; }

    public IReadOnlyList<Choice<ComputerNameFallback>> Fallbacks => UnattendText.NameFallbacks;

    public ComputerNameFallback Fallback
    {
        get => Options.ComputerNameFallback;
        set => Write(Options.ComputerNameFallback, value, v => Options.ComputerNameFallback = v);
    }

    public override IReadOnlyList<ValidationIssue> ShowIssues(IReadOnlyList<ValidationIssue> issues)
    {
        // Une remarque par adresse : la première, sous le champ.
        var rest = base.ShowIssues(issues);
        var own = rest.Where(i => UnattendText.ItemOf(i.Path, IgnoredPath) is not null).ToList();
        if (own.Count > 0)
        {
            IgnoredAddresses.SetChecked(UnattendText.ToFieldIssue(own[0]));
        }

        return own.Count == 0 ? rest : rest.Except(own).ToList();
    }

    /// <summary>Le nom peut contenir des jetons.</summary>
    public bool HasTokens => Mode is ComputerNameMode.Pattern or ComputerNameMode.Prompt;

    /// <summary>Le nom se calcule sur l'ordinateur : modèle, ou nom proposé avec un jeton.</summary>
    public bool IsComputed => Mode == ComputerNameMode.Pattern || (Mode == ComputerNameMode.Prompt && Options.ComputerName?.Contains('{') == true);

    [RelayCommand]
    private void AddToken(string? token) => Name.Text += token;

    private void Refresh()
    {
        Name.IsVisible = Mode != ComputerNameMode.Random;
        Name.Label = Mode == ComputerNameMode.Prompt ? "Nom proposé" : "Nom";
        Name.Placeholder = HasTokens ? "PC-{SERIAL:8}" : "PC-0001";
        OnPropertyChanged(nameof(HasTokens));
        OnPropertyChanged(nameof(IsComputed));
    }
}
