using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux.Settings;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Variable d'environnement de tous les utilisateurs.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.LinuxVariableView</c>.</remarks>
public sealed class LinuxVariableViewModel : LinuxElementViewModel<LinuxVariable>
{
    public LinuxVariableViewModel(LinuxVariable item, AdditionServices services)
        : base(item, services, "linux.settings.environment", o => o.Settings.Environment)
    {
        VariableName = Field("name", "Nom", () => Item.Name, v => Item.Name = v ?? string.Empty, "EDITOR");
        Value = Field("value", "Valeur", () => Item.Value, v => Item.Value = v ?? string.Empty, "vim");
    }

    public TextFieldViewModel VariableName { get; }

    public TextFieldViewModel Value { get; }

    public override string Kind => Item.Value;

    protected override string? NameText => Item.Name;
}
