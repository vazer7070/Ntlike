using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux.Boot;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Planning;

namespace Ntlike.App.ViewModels.Linux.Look;

/// <summary>Images du menu et de l'écran de démarrage (<c>linux.boot</c>), dans l'onglet « Apparence » de la page « Bureau ».</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Look.LinuxBootLookView</c>. Elles valent aussi pour un serveur sans bureau.</remarks>
public sealed class LinuxBootLookViewModel
{
    private const string PictureFilter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tga;*.psd)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tga;*.psd|" + AdditionServices.AllFiles;
    private const string ArchiveFilter = "*.zip;*.tar;*.tar.gz;*.tgz;*.tar.xz;*.txz;*.tar.bz2;*.tar.zst";

    private readonly AdditionServices _services;
    private readonly LinuxFieldSet _fields;
    private readonly LinuxPictureViewModel[] _pictures;

    internal LinuxBootLookViewModel(AdditionServices services, LinuxContents contents, IPlanInputs inputs, Action changed)
    {
        _services = services;
        _fields = new LinuxFieldSet(services, inputs, "linux.boot", changed);
        Background = Picture("background", "Fond du menu de démarrage", () => Boot.Background, v => Boot.Background = v, contents);
        Logo = Picture("logo", "Logo de démarrage", () => Boot.Logo, v => Boot.Logo = v, contents);
        _pictures = [Background, Logo];
        MenuTheme = Theme("menuTheme", "Thème du menu (GRUB)", () => Boot.MenuTheme, v => Boot.MenuTheme = v, "theme.txt");
        MenuThemeFolder = Folder(MenuTheme);
        SplashTheme = Theme("splashTheme", "Thème de démarrage (Plymouth)", () => Boot.SplashTheme, v => Boot.SplashTheme = v, "*.plymouth");
        SplashThemeFolder = Folder(SplashTheme);
    }

    public LinuxPictureViewModel Background { get; }

    public LinuxPictureViewModel Logo { get; }

    public TextFieldViewModel MenuTheme { get; }

    public RowLink MenuThemeFolder { get; }

    public TextFieldViewModel SplashTheme { get; }

    public RowLink SplashThemeFolder { get; }

    /// <summary>Fin du contrôle et de la lecture des miniatures.</summary>
    internal Task Inspection => Task.WhenAll([_fields.Checking, .. _pictures.Select(p => p.Reading)]);

    private LinuxBootOptions Boot => _services.Session.Preset.Linux.Boot;

    internal void Activate()
    {
        foreach (var picture in _pictures)
        {
            picture.IsActive = true;
            _ = picture.ReadAsync();
        }

        _ = _fields.CheckAsync(TimeSpan.Zero);
    }

    internal void Deactivate()
    {
        _fields.Cancel();
        foreach (var picture in _pictures)
        {
            picture.IsActive = false;
            picture.Cancel();
        }
    }

    /// <summary>Relit le preset.</summary>
    internal void Load() => _fields.Load();

    internal void Check(TimeSpan delay) => _ = _fields.CheckAsync(delay);

    private LinuxPictureViewModel Picture(string property, string label, Func<string?> read, Action<string?> write, LinuxContents contents) =>
        new(_fields.File(property, label, read, write, PictureFilter, "Inchangé", LinuxDesktopModule.IsInImage), _services, contents);

    private TextFieldViewModel Theme(string property, string label, Func<string?> read, Action<string?> write, string file) =>
        _fields.File(property, label, read, write, $"Thèmes ({file};{ArchiveFilter})|{file};{ArchiveFilter}|{AdditionServices.AllFiles}", "Inchangé", LinuxDesktopModule.IsInImage);

    private RowLink Folder(TextFieldViewModel field) => new("Choisir un dossier…", new RelayCommand(() =>
    {
        if (_services.OpenFolder(field.Label, field.Text) is { } folder)
        {
            field.Text = folder;
        }
    }));
}
