using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Commande exécutée par l'installation, dans l'une des trois passes qui le permettent.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Unattend.SetupCommandView</c>.</remarks>
public sealed class SetupCommandViewModel : StagedItemViewModel
{
    private readonly UnattendCommand _command;
    private UnattendPass _pass;

    public SetupCommandViewModel(UnattendCommand command, UnattendPass pass)
    {
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _pass = pass;
        CommandLine = Field("commandLine", new("Commande", () => command.CommandLine, TextFieldViewModel.Free(v => command.CommandLine = v ?? string.Empty), OnEdited) { Placeholder = "cmd /c …" });
        Description = Field("description", new("Description", () => command.Description, TextFieldViewModel.Free(v => command.Description = v), OnEdited));
    }

    public override object Model => _command;

    public override string Name => string.IsNullOrWhiteSpace(_command.Description) ? _command.CommandLine : _command.Description;

    /// <summary>La commande elle-même sous sa description, sinon rien de plus.</summary>
    public override string Summary => string.IsNullOrWhiteSpace(_command.Description) ? string.Empty : _command.CommandLine;

    public IReadOnlyList<Choice<UnattendPass>> Passes => UnattendText.CommandPasses;

    public UnattendPass Pass
    {
        get => _pass;
        set
        {
            if (value != _pass)
            {
                _pass = value;
                OnRestaged();
            }
        }
    }

    public override int StageRank => PassRank(_pass);

    public override string StageLabel => Passes[StageRank].Label;

    public override int Order => _command.Order;

    /// <summary>Le preset ne sait pas désactiver une commande : la liste n'affiche pas de case.</summary>
    public override bool Enabled
    {
        get => true;
        set => OnPropertyChanged();
    }

    public bool CanDisable => false;

    public TextFieldViewModel CommandLine { get; }

    public TextFieldViewModel Description { get; }

    public bool IsFirstLogon => _pass == UnattendPass.OobeSystem;

    public bool CanReboot => !IsFirstLogon;

    public bool RequiresUserInput
    {
        get => _command.RequiresUserInput;
        set
        {
            if (value != _command.RequiresUserInput)
            {
                _command.RequiresUserInput = value;
                OnEdited();
            }
        }
    }

    public IReadOnlyList<Choice<string?>> Reboots => UnattendText.Reboots;

    /// <summary>Redémarrage demandé par la commande ; une valeur inconnue reste dans le preset, signalée.</summary>
    public string? WillReboot
    {
        get => Reboots.FirstOrDefault(r => string.Equals(r.Value, _command.WillReboot?.Trim(), StringComparison.OrdinalIgnoreCase))?.Value;
        set
        {
            if (value != _command.WillReboot)
            {
                _command.WillReboot = value;
                OnEdited();
            }
        }
    }

    protected override string StageProperty => "pass";

    public static int PassRank(UnattendPass pass) => pass switch
    {
        UnattendPass.WindowsPE => 0,
        UnattendPass.Specialize => 1,
        _ => 2,
    };

    public override void SetStageRank(int rank) => _pass = Passes[rank].Value;

    public override void ClearOrder() => _command.Order = 0;

    public override StagedItemViewModel Duplicate() => new SetupCommandViewModel(NtlikeJson.Clone(_command), _pass);

    protected internal override void Refresh()
    {
        base.Refresh();
        OnPropertyChanged(nameof(Pass));
        OnPropertyChanged(nameof(IsFirstLogon));
        OnPropertyChanged(nameof(CanReboot));
        OnPropertyChanged(nameof(RequiresUserInput));
        OnPropertyChanged(nameof(WillReboot));
    }
}
