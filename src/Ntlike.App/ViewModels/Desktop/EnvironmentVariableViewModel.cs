using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Variable d'environnement de l'ordinateur.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.EnvironmentVariableView</c>.</remarks>
public sealed class EnvironmentVariableViewModel : AdditionRowViewModel
{
    private readonly EnvironmentVariableAddition _item;

    public EnvironmentVariableViewModel(EnvironmentVariableAddition item, AdditionServices services)
        : base(services)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        VariableName = Field("name", "Nom", () => _item.Name, v => _item.Name = v ?? string.Empty, "Path");
        ModeIssue = Slot("mode");
        Value = Field("value", "Valeur", () => _item.Value, v => _item.Value = v, @"%ProgramFiles%\Contoso\bin");
        Update();
    }

    public static IReadOnlyList<Choice<EnvironmentVariableMode>> Modes { get; } = Choices.ForEnum<EnvironmentVariableMode>(ModeName);

    public override object Model => _item;

    public override bool IsEnabled
    {
        get => _item.Enabled;
        set => Set(_item.Enabled, value, v => _item.Enabled = v);
    }

    public override string Kind => ModeName(_item.Mode) ?? string.Empty;

    public override string Extra => _item.Mode == EnvironmentVariableMode.Remove ? string.Empty : _item.Value ?? string.Empty;

    public TextFieldViewModel VariableName { get; }

    public EnvironmentVariableMode Mode
    {
        get => _item.Mode;
        set => Set(_item.Mode, value, v => _item.Mode = v);
    }

    public IssueSlot ModeIssue { get; }

    public TextFieldViewModel Value { get; }

    protected override string? NameText => _item.Name;

    public override object CloneModel() => NtlikeJson.Clone(_item);

    internal override AdditionQuery CreateQuery()
    {
        var item = NtlikeJson.Clone(_item);
        item.Enabled = true;
        return new AdditionQuery(new Preset { Additions = { EnvironmentVariables = { item } } }, "additions.environmentVariables[0]");
    }

    protected override void OnEdited()
    {
        Update();
        OnPropertyChanged(nameof(Mode));
        base.OnEdited();
    }

    private static string? ModeName(EnvironmentVariableMode mode) => mode switch
    {
        EnvironmentVariableMode.Set => "Définir",
        EnvironmentVariableMode.Append => "Ajouter à la fin",
        EnvironmentVariableMode.Remove => "Supprimer",
        _ => null,
    };

    private void Update() => Value.IsVisible = _item.Mode != EnvironmentVariableMode.Remove;
}
