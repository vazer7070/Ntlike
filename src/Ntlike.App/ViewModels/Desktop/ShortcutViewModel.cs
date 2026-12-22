using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Raccourci du bureau, du menu Démarrer ou du démarrage.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.ShortcutView</c>.</remarks>
public sealed partial class ShortcutViewModel : AdditionRowViewModel
{
    private const string Drive = @"C:\";
    private const string Programs = "Programmes (*.exe;*.cmd;*.bat;*.msc;*.lnk)|*.exe;*.cmd;*.bat;*.msc;*.lnk|" + AdditionServices.AllFiles;
    private const string Icons = "Icônes (*.ico)|*.ico";
    private const string ImageIcons = "Icônes (*.ico;*.exe;*.dll)|*.ico;*.exe;*.dll|" + AdditionServices.AllFiles;

    private readonly ShortcutAddition _item;

    public ShortcutViewModel(ShortcutAddition item, AdditionServices services)
        : base(services)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        ShortcutName = Field("name", "Nom", () => _item.Name, v => _item.Name = v ?? string.Empty, "Portail");
        Target = Field("target", "Cible", () => _item.Target, v => _item.Target = v ?? string.Empty, @"https://portail ou C:\Outils\app.exe");
        Arguments = Field("arguments", "Arguments", () => _item.Arguments, v => _item.Arguments = v);
        WorkingDirectory = Field("workingDirectory", "Dossier de travail", () => _item.WorkingDirectory, v => _item.WorkingDirectory = v, @"C:\Outils");
        Icon = Field(
            "icon", "Icône", () => _item.Icon, v => _item.Icon = v, @"%SystemRoot%\System32\shell32.dll,13", "Fichier .ico…", BrowseIcon, "Un fichier .ico choisi ici est copié dans l'image");
    }

    public static IReadOnlyList<Choice<ShortcutLocation>> Locations { get; } = Choices.ForEnum<ShortcutLocation>(LocationName);

    public override object Model => _item;

    public override bool IsEnabled
    {
        get => _item.Enabled;
        set => Set(_item.Enabled, value, v => _item.Enabled = v);
    }

    public override string Kind => LocationName(_item.Location) ?? string.Empty;

    public override string Extra => _item.Target;

    public TextFieldViewModel ShortcutName { get; }

    public TextFieldViewModel Target { get; }

    public TextFieldViewModel Arguments { get; }

    public TextFieldViewModel WorkingDirectory { get; }

    public TextFieldViewModel Icon { get; }

    /// <summary>Fichier de cet ordinateur copié pour l'icône, ou null.</summary>
    public string? IconSource => Services.Icons.SourceOf(_item.Icon);

    public ShortcutLocation Location
    {
        get => _item.Location;
        set => Set(_item.Location, value, v => _item.Location = v);
    }

    public bool HasImage => Services.Session.IsMounted;

    protected override string? NameText => _item.Name;

    public override object CloneModel() => NtlikeJson.Clone(_item);

    internal override AdditionQuery CreateQuery()
    {
        var item = NtlikeJson.Clone(_item);
        item.Enabled = true;
        return new AdditionQuery(new Preset { Additions = { Shortcuts = { item } } }, "additions.shortcuts[0]");
    }

    protected internal override void OnSessionChanged()
    {
        OnPropertyChanged(nameof(HasImage));
        PickTargetCommand.NotifyCanExecuteChanged();
        PickIconCommand.NotifyCanExecuteChanged();
    }

    protected override void OnEdited()
    {
        OnPropertyChanged(nameof(Location));
        base.OnEdited();
        OnPropertyChanged(nameof(IconSource));
    }

    private static string? LocationName(ShortcutLocation location) => location switch
    {
        ShortcutLocation.PublicDesktop => "Bureau",
        ShortcutLocation.StartMenu => "Menu Démarrer",
        ShortcutLocation.Startup => "Démarrage",
        _ => null,
    };

    /// <summary>Choisit la cible dans l'image montée.</summary>
    [RelayCommand(CanExecute = nameof(HasImage))]
    private void PickTarget()
    {
        if (PickInImage("Cible", Programs) is not { } path)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_item.Name))
        {
            ShortcutName.Text = WinPath.GetFileNameWithoutExtension(path);
        }

        Target.Text = path;
    }

    /// <summary>Choisit une icône déjà dans l'image montée.</summary>
    [RelayCommand(CanExecute = nameof(HasImage))]
    private void PickIcon()
    {
        if (PickInImage("Icône", ImageIcons) is { } path)
        {
            Icon.Text = path;
        }
    }

    private string? PickInImage(string title, string filter)
    {
        if (Services.Session.Mounted?.MountDirectory is not { } root || Services.Dialogs.OpenFile(title, filter, root) is not { } file)
        {
            return null;
        }

        if (!WinPath.IsUnder(file, root))
        {
            return file;
        }

        return Drive + WinPath.Normalize(file)[WinPath.TrimTrailingSeparator(WinPath.Normalize(root)).Length..].TrimStart('\\');
    }

    private void BrowseIcon()
    {
        if (Services.Dialogs.OpenFile("Icône", Icons, Services.Paths.PresetDirectory) is { Length: > 0 } file)
        {
            Icon.Text = Services.Icons.Add(file);
        }
    }
}
