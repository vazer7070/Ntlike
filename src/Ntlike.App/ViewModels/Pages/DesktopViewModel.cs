using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Bureau : images de Windows, raccourcis et polices.</summary>
public sealed partial class DesktopViewModel : AdditionPageViewModel
{
    private readonly AdditionServices _services;
    private bool _iconsEdited;

    /// <summary>Onglet : 0 images, 1 raccourcis, 2 polices.</summary>
    [ObservableProperty]
    private int _selectedTab;

    public DesktopViewModel(AdditionServices services)
        : base(services.Session)
    {
        _services = services;
        Pictures =
        [
            new("Fond d'écran", "wallpaper", a => a.Wallpaper, (a, v) => a.Wallpaper = v, [@"Windows\Web\Wallpaper\Windows\img0.jpg", @"Windows\Web\Wallpaper\Windows\img19.jpg"], services),
            new("Écran de verrouillage", "lockScreen", a => a.LockScreen, (a, v) => a.LockScreen = v, [@"Windows\Web\Screen\img100.jpg"], services),
            new("Image de compte", "userPicture", a => a.UserPicture, (a, v) => a.UserPicture = v, [@"ProgramData\Microsoft\User Account Pictures\user.png"], services),
        ];
        Shortcuts = new AdditionListViewModel(
            "Raccourcis", "Aucun raccourci", AdditionSource.Of(() => Session.Preset.Additions.Shortcuts, s => new ShortcutViewModel(s, services)), OnShortcutsChanged)
        {
            KindHeader = "Emplacement",
            ExtraHeader = "Cible",
            Actions = [new("Ajouter", new RelayCommand(() => Shortcuts!.Add([new ShortcutAddition()])))],
        };
        Fonts = new AdditionListViewModel(
            "Polices", "Aucune police", AdditionSource.Of(() => Session.Preset.Additions.Fonts, f => new FontViewModel(f, services)), OnChanged)
        {
            NameHeader = "Police",
            KindHeader = "Source",
            Actions = [new("Ajouter", new RelayCommand(() => Fonts!.Add([string.Empty]))), new("Fichiers…", AddFontFilesCommand), new("Dossier…", AddFontFolderCommand)],
            AddPaths = AddFonts,
        };
        Lists = [Shortcuts, Fonts];
        foreach (var picture in Pictures)
        {
            Attach(picture);
        }

        Load();
    }

    public override string Title => "Bureau";

    public override string Glyph => "\uE7F4";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 50;

    public IReadOnlyList<PictureViewModel> Pictures { get; }

    /// <summary>L'utilisateur ne peut pas changer les images.</summary>
    public bool Enforce
    {
        get => Session.Preset.Settings.Appearance.Enforce;
        set
        {
            if (Session.Preset.Settings.Appearance.Enforce != value)
            {
                Session.Preset.Settings.Appearance.Enforce = value;
                OnPropertyChanged();
                OnChanged();
            }
        }
    }

    public AdditionListViewModel Shortcuts { get; }

    public AdditionListViewModel Fonts { get; }

    protected override IReadOnlyList<AdditionListViewModel> Lists { get; }

    protected override IReadOnlyList<InspectedViewModel> Singles => Pictures;

    public override void OnDeactivated()
    {
        base.OnDeactivated();

        // Pas pendant la saisie : effacer un caractère du chemin perdrait la copie de l'icône.
        if (_iconsEdited && _services.Icons.RemoveUnused(Session.Preset.Additions.Shortcuts.Select(s => s?.Icon)))
        {
            OnChanged();
        }

        _iconsEdited = false;
    }

    protected override void Load()
    {
        base.Load();
        _iconsEdited = false;
        foreach (var picture in Pictures)
        {
            picture.Reload();
        }

        OnPropertyChanged(nameof(Enforce));
    }

    private void OnShortcutsChanged()
    {
        _iconsEdited = true;
        OnChanged();
    }

    [RelayCommand]
    private void AddFontFiles() => Fonts.Add(_services.OpenFiles("Polices", FontViewModel.Filter));

    [RelayCommand]
    private void AddFontFolder()
    {
        if (_services.OpenFolder("Dossier de polices") is { } folder)
        {
            Fonts.Add([folder]);
        }
    }

    private void AddFonts(IReadOnlyList<string> paths) => Fonts.Add(paths.Select(_services.Paths.ToPortablePath));
}
