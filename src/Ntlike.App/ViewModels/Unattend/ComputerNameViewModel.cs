using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Nom de l'ordinateur, commun aux pages « Fichier de réponses » et « Domaine ».</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Unattend.ComputerNameView</c>.</remarks>
public sealed partial class ComputerNameViewModel : SectionViewModel
{
    public ComputerNameViewModel(ProjectSession session, SecretStore secrets, Action changed)
        : base(session, secrets, changed)
    {
        Name = Text("unattend.computerName", "Nom", () => Options.ComputerName, v => Options.ComputerName = v);
        ModeIssue = Slot("unattend.computerNameMode");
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

    /// <summary>Nom fixe ou modèle.</summary>
    public TextFieldViewModel Name { get; }

    public IssueSlot ModeIssue { get; }

    /// <summary>Jetons d'un modèle, ajoutés d'un clic à la fin du nom.</summary>
    public IReadOnlyList<Choice<string>> Tokens { get; } =
    [
        new("{SERIAL:8}", "Fin du numéro de série"),
        new("{MAC:6}", "Fin de l'adresse MAC"),
        new("{RANDOM:5}", "Caractères aléatoires"),
    ];

    public bool IsPattern => Mode == ComputerNameMode.Pattern;

    [RelayCommand]
    private void AddToken(string? token) => Name.Text += token;

    private void Refresh()
    {
        Name.IsVisible = Mode is ComputerNameMode.Fixed or ComputerNameMode.Pattern;
        Name.Placeholder = IsPattern ? "PC-{SERIAL:8}" : "PC-0001";
        OnPropertyChanged(nameof(IsPattern));
    }
}
