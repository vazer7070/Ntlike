using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Lecteur réseau de tous les utilisateurs (<c>additions.networkDrives</c>).</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.NetworkDriveView</c>.</remarks>
public sealed class NetworkDriveViewModel : AdditionRowViewModel
{
    private readonly NetworkDriveAddition _item;

    public NetworkDriveViewModel(NetworkDriveAddition item, AdditionServices services)
        : base(services)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        Letter = Field("letter", "Lettre", () => _item.Letter, v => _item.Letter = v ?? string.Empty, "S");
        Path = Field("path", "Dossier partagé", () => _item.Path, v => _item.Path = v ?? string.Empty, @"\\serveur\partage", toolTip: @"\\serveur\partage, variables acceptées (%USERNAME%), ou adresse WebDAV");
        Label = Field("label", "Nom affiché", () => _item.Label, v => _item.Label = v);
        Account = Field("account", "Compte commun", () => _item.Account, v => _item.Account = v, "Compte de chacun");
        Password = Secret("password", "Mot de passe", () => _item.Password, v => _item.Password = v);
        ModeIssue = Slot("mode");
        Update();
    }

    /// <summary>Cas courants.</summary>
    public static IReadOnlyList<Choice<Func<object>>> Templates { get; } =
    [
        new(() => new NetworkDriveAddition { Letter = "S", Path = @"\\serveur\partage" }, "Partage, compte de chacun"),
        new(() => new NetworkDriveAddition { Letter = "S", Path = @"\\serveur\partage", Account = @"serveur\lecture" }, "Partage, compte commun"),
        new(() => new NetworkDriveAddition { Letter = "U", Path = @"\\serveur\%USERNAME%$", Label = "Dossier personnel" }, "Dossier personnel"),
        new(() => new NetworkDriveAddition { Letter = "W", Path = "https://serveur/dav" }, "WebDAV"),
    ];

    public IReadOnlyList<Choice<NetworkDriveMode>> Modes { get; } = Choices.ForEnum<NetworkDriveMode>(ModeName);

    public override object Model => _item;

    public override bool IsEnabled
    {
        get => _item.Enabled;
        set => Set(_item.Enabled, value, v => _item.Enabled = v);
    }

    public override string Kind => _item.Path;

    public override string Extra => string.IsNullOrWhiteSpace(_item.Account) ? "Compte de chacun" : _item.Account;

    public TextFieldViewModel Letter { get; }

    public TextFieldViewModel Path { get; }

    public TextFieldViewModel Label { get; }

    public TextFieldViewModel Account { get; }

    public SecretInputViewModel Password { get; }

    public NetworkDriveMode Mode
    {
        get => _item.Mode;
        set => Set(_item.Mode, value, v => _item.Mode = v);
    }

    public IssueSlot ModeIssue { get; }

    protected override string? NameText => _item.Letter.Trim() is { Length: > 0 } letter ? letter.TrimEnd(':').ToUpperInvariant() + ":" : null;

    protected override string? SearchText => _item.Label;

    public override object CloneModel() => NtlikeJson.Clone(_item);

    /// <summary>Le lecteur à sa place : une lettre déjà prise et un second compte sur le même serveur dépendent des autres.</summary>
    internal override AdditionQuery CreateQuery()
    {
        var drives = Services.Session.Preset.Additions.NetworkDrives;
        var index = drives.IndexOf(_item);
        return new AdditionQuery(
            new Preset { Additions = { NetworkDrives = [.. index < 0 ? [_item] : drives.Select(NtlikeJson.Clone)] } },
            FormattableString.Invariant($"additions.networkDrives[{Math.Max(index, 0)}]"));
    }

    protected override void OnEdited()
    {
        Update();
        OnPropertyChanged(nameof(Mode));
        base.OnEdited();
    }

    private static string ModeName(NetworkDriveMode mode) => mode == NetworkDriveMode.Once ? "Une fois par utilisateur" : "À chaque session";

    /// <summary>Le mot de passe ne sert qu'à un compte commun.</summary>
    private void Update() => Password.IsVisible = !string.IsNullOrWhiteSpace(_item.Account) || _item.Password is not null;
}
