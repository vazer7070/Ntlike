using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Devices;
using Ntlike.App.ViewModels.Linux.Look;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Ce que la page « Bureau » lit dans l'image.</summary>
public sealed record LinuxDesktopContent(LinuxDesktopInventory Desktop, IReadOnlyList<LinuxDconfKey> Keys, IReadOnlyList<LinuxNamedItem> Printers);

/// <summary>Environnement de bureau et imprimantes (<c>linux.desktop</c>, <c>linux.printers</c>).</summary>
public sealed partial class LinuxDesktopViewModel : LinuxSectionViewModel<LinuxDesktopContent>
{
    private const string IconFilter = "Icônes (*.png;*.svg;*.xpm)|*.png;*.svg;*.xpm|" + AdditionServices.AllFiles;
    private const string DconfFilter = "Sauvegardes dconf (*.dconf;*.ini;*.txt;*.conf)|*.dconf;*.ini;*.txt;*.conf|" + AdditionServices.AllFiles;
    private const string FontFilter = "Polices (*.ttf;*.otf;*.ttc;*.woff2)|*.ttf;*.otf;*.ttc;*.woff2|" + AdditionServices.AllFiles;

    private const long MaxDconfSize = 16 * 1024 * 1024;

    /// <summary>Onglet des clés dconf du preset.</summary>
    private const int DconfTab = 5;

    private readonly IReadOnlyList<LinuxPictureViewModel> _pictures;
    private IReadOnlyList<Choice<string>> _applications = [];
    private IReadOnlyList<Choice<string>> _types = CommonTypes;
    private IReadOnlyList<Choice<string>> _models = GenericModels;
    private IReadOnlyList<string> _accounts = [];
    private Dictionary<string, LinuxDconfKey> _keys = [];

    /// <summary>Onglet : 0 environnement, 1 apparence, 2 épinglées, 3 applications, 4 raccourcis, 5 dconf, 6 clés de l'image, 7 imprimantes.</summary>
    [ObservableProperty]
    private int _selectedTab;

    public LinuxDesktopViewModel(AdditionServices services, LinuxContents contents, IPlanInputs inputs, ActivityLog log)
        : base(services, contents, inputs, log, "linux.desktop")
    {
        Environment = Fields.Suggest("environment", "Environnement à installer", () => Desktop.Environment, v => Desktop.Environment = v, "Celui de l'image");
        RemoveEnvironments = Fields.Names("removeEnvironments", new RowNames("Environnements à retirer", () => Desktop.RemoveEnvironments, OnChanged) { Placeholder = "gnome" });
        DefaultSession = Fields.Suggest("session", "Session par défaut", () => Desktop.Session, v => Desktop.Session = v, "Celle de l'environnement");
        AutoLogin = Fields.Suggest("autoLogin", "Ouvrir sans mot de passe la session de", () => Desktop.AutoLogin, v => Desktop.AutoLogin = v, "Personne");
        SkipWelcome = Fields.Check("skipWelcome", "Passer l'assistant de première session", () => Desktop.SkipWelcome, v => Desktop.SkipWelcome = v);
        Wallpaper = Picture("wallpaper", "Fond d'écran", () => Desktop.Wallpaper, v => Desktop.Wallpaper = v, "Inchangé");
        LockScreen = Picture("lockScreen", "Écran de verrouillage", () => Desktop.LockScreen, v => Desktop.LockScreen = v, "Celui du fond d'écran");
        LoginScreen = Picture("loginScreen", "Écran de connexion", () => Desktop.LoginScreen, v => Desktop.LoginScreen = v, "Inchangé");
        UserPicture = Picture("userPicture", "Image des comptes", () => Desktop.UserPicture, v => Desktop.UserPicture = v, "Aucune");
        _pictures = [Wallpaper, LockScreen, LoginScreen, UserPicture];
        Boot = new LinuxBootLookViewModel(services, contents, inputs, OnChanged);
        Theme = Fields.Suggest("theme", "Thème des fenêtres", () => Desktop.Theme, v => Desktop.Theme = v, "Inchangé");
        IconTheme = Fields.Suggest("iconTheme", "Thème des icônes", () => Desktop.IconTheme, v => Desktop.IconTheme = v, "Inchangé");
        ReplaceFavorites = Fields.Check("favorites", "Remplacer les applications épinglées", () => Desktop.Favorites is not null, v =>
        {
            Desktop.Favorites = v ? CurrentFavorites() : null;
            Favorites!.Load();
        });
        Favorites = Fields.Names("favorites", new RowNames("Applications épinglées", () => Desktop.Favorites, OnChanged) { Placeholder = "firefox.desktop", CanMove = true });
        Fonts = Fields.Names("fonts", new RowNames("Polices", () => Desktop.Fonts, OnChanged)
        {
            Placeholder = @"{preset}\polices",
            Actions = [Fields.BrowseFiles("Polices à ajouter", FontFilter, () => Fonts!), Fields.BrowseFolder("Dossier de polices", () => Fonts!)],
        }, f => f.Length > 0);
        DefaultApplications = new AdditionListViewModel("Applications", "Aucune application", ApplicationSource.For(services), OnChanged)
        {
            CanDisable = false,
            NameHeader = "Type",
            KindHeader = "Application",
            Actions = [new("Ajouter", new RelayCommand(() => DefaultApplications!.Add([new LinuxDefaultApplication()])))],
        };
        Shortcuts = new AdditionListViewModel("Raccourcis", "Aucun raccourci", ShortcutSource.For(services), OnChanged)
        {
            CanDisable = false,
            KindHeader = "Cible",
            Actions = [new("Ajouter", new RelayCommand(() => Shortcuts!.Add([new LinuxShortcut()])))],
        };
        Autostart = new LinuxRemovalsViewModel(
            "Programmes à ne plus lancer", Fields.Group("removeAutostart", () => Autostart?.Load()), () => Desktop.RemoveAutostart, OnChanged) { Normalize = LinuxDesktopModule.ApplicationId };
        Dconf = new AdditionListViewModel("dconf", "Aucune clé", DconfSource.For(services), OnChanged)
        {
            CanDisable = false,
            NameHeader = "Clé",
            KindHeader = "Valeur",
            Actions = [new("Ajouter", new RelayCommand(() => Dconf!.Add([new LinuxDconfValue()]))), new("Importer…", ImportDconfCommand, "Sauvegarde de dconf dump")],
        };
        Catalog = new LinuxDconfCatalogViewModel(AddKeys);
        Printers = new AdditionListViewModel(
            "Imprimantes", "Aucune imprimante", AdditionSource.Of(() => Session.Preset.Linux.Printers, p => CreatePrinter(p, services)), () => OnChanged(Printers!))
        {
            CanDisable = false,
            KindHeader = "Adresse",
            ExtraHeader = "Pilote",
            Actions = [new("Ajouter", new RelayCommand(() => Printers!.Add([new LinuxPrinterOptions()])))],
            Templates = LinuxPrinterViewModel.Templates,
            TemplatesText = "Modèles",
        };
        Lists = [DefaultApplications, Shortcuts, Dconf, Printers];
        Environment.Choices = Environments([]);
        RemoveEnvironments.Choices = Environments([]);
        Load();
    }

    public override string Title => "Bureau";

    public override string Glyph => "\uE7F4";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 50;

    public override PageSystems Systems => PageSystems.Linux;

    public RowSuggestion Environment { get; }

    public RowNames RemoveEnvironments { get; }

    public RowSuggestion DefaultSession { get; }

    public RowSuggestion AutoLogin { get; }

    public RowCheck SkipWelcome { get; }

    public LinuxPictureViewModel Wallpaper { get; }

    public LinuxPictureViewModel LockScreen { get; }

    public LinuxPictureViewModel LoginScreen { get; }

    public LinuxPictureViewModel UserPicture { get; }

    /// <summary>Images du démarrage.</summary>
    public LinuxBootLookViewModel Boot { get; }

    public RowSuggestion Theme { get; }

    public RowSuggestion IconTheme { get; }

    /// <summary>Apparence : 0 inchangée, 1 claire, 2 sombre.</summary>
    public int Appearance
    {
        get => Desktop.Dark switch { null => 0, false => 1, true => 2 };
        set
        {
            if (value >= 0 && value != Appearance)
            {
                Desktop.Dark = value switch { 1 => false, 2 => true, _ => null };
                OnPropertyChanged();
                OnChanged();
            }
        }
    }

    public RowCheck ReplaceFavorites { get; }

    public RowNames Favorites { get; }

    public AdditionListViewModel DefaultApplications { get; }

    public AdditionListViewModel Shortcuts { get; }

    /// <summary>Programmes que l'image lance à chaque session ; cochés, ils ne le sont plus.</summary>
    public LinuxRemovalsViewModel Autostart { get; }

    /// <summary>« Programmes lancés par l'image (3 arrêtés) ».</summary>
    public string AutostartHeader => Desktop.RemoveAutostart.Count switch { 0 => "Programmes lancés par l'image", 1 => "Programmes lancés par l'image (1 arrêté)", var n => $"Programmes lancés par l'image ({n} arrêtés)" };

    public RowNames Fonts { get; }

    public AdditionListViewModel Dconf { get; }

    public LinuxDconfCatalogViewModel Catalog { get; }

    public AdditionListViewModel Printers { get; }

    internal override Task Inspection => Task.WhenAll([base.Inspection, Boot.Inspection, .. _pictures.Select(p => p.Reading)]);

    protected override IReadOnlyList<AdditionListViewModel> Lists { get; }

    private LinuxDesktopOptions Desktop => Session.Preset.Linux.Desktop;

    private static IReadOnlyList<Choice<string>> CommonTypes { get; } =
    [
        new("x-scheme-handler/https", "x-scheme-handler/https", "Liens web"),
        new("x-scheme-handler/http", "x-scheme-handler/http", "Liens web"),
        new("text/html", "text/html", "Pages web"),
        new("x-scheme-handler/mailto", "x-scheme-handler/mailto", "Adresses de messagerie"),
        new("inode/directory", "inode/directory", "Dossiers"),
        new("application/pdf", "application/pdf", "PDF"),
        new("text/plain", "text/plain", "Texte"),
        new("image/png", "image/png", "Images PNG"),
        new("image/jpeg", "image/jpeg", "Images JPEG"),
        new("video/mp4", "video/mp4", "Vidéos MP4"),
        new("audio/mpeg", "audio/mpeg", "Musique MP3"),
    ];

    /// <summary>Pilotes que CUPS a toujours.</summary>
    private static IReadOnlyList<Choice<string>> GenericModels { get; } =
    [
        new("raw", "raw", "Sans pilote : le serveur ou l'application convertit"),
        new("Generic PostScript Printer", "Generic PostScript Printer", "PostScript"),
        new("Generic PCL Laser Printer", "Generic PCL Laser Printer", "PCL"),
    ];

    private RowSource<LinuxDefaultApplication> ApplicationSource => new(
        "desktop.defaultApplications", l => l.Desktop.DefaultApplications, a => a.Type, a => NameOf(a.Application), null,
        (row, item) =>
        {
            row.Suggest("type", "Type", () => item.Type, v => item.Type = v ?? string.Empty, "application/pdf").Choices = _types;
            row.Suggest("application", "Application", () => item.Application, v => item.Application = v ?? string.Empty, "org.gnome.Papers.desktop").Choices = _applications;
        });

    private static RowSource<LinuxShortcut> ShortcutSource { get; } = new(
        "desktop.shortcuts", l => l.Desktop.Shortcuts, s => s.Name, s => s.Target, null,
        (row, shortcut) =>
        {
            row.Text("name", "Nom", () => shortcut.Name, v => shortcut.Name = v ?? string.Empty, "Intranet");
            row.Text("target", "Commande, dossier ou adresse", () => shortcut.Target, v => shortcut.Target = v ?? string.Empty, "https://intranet.entreprise.fr");
            row.HostFile("icon", "Icône", () => shortcut.Icon, v => shortcut.Icon = v, IconFilter, inImage: i => !LinuxDesktopModule.IsHostFile(i), placeholder: "Automatique");
            row.Check("Sur le bureau", () => shortcut.OnDesktop, v => shortcut.OnDesktop = v);
            row.Check("Dans le menu", () => shortcut.InMenu, v => shortcut.InMenu = v);
            row.Check("À l'ouverture de session", () => shortcut.AtLogin, v => shortcut.AtLogin = v);
            row.Check("Dans un terminal", () => shortcut.Terminal, v => shortcut.Terminal = v);
        });

    private RowSource<LinuxDconfValue> DconfSource => new(
        "desktop.dconf", l => l.Desktop.Dconf, d => d.Key, d => d.Value, null,
        (row, item) =>
        {
            RowSuggestion? value = null;
            row.Text(
                "key", "Clé", () => item.Key,
                v =>
                {
                    item.Key = v ?? string.Empty;
                    value!.Choices = ValuesOf(item.Key);
                },
                "/org/gnome/desktop/interface/clock-show-seconds");
            value = row.Suggest("value", "Valeur", () => item.Value, v => item.Value = v ?? string.Empty, "true, 'texte', uint32 5");
            value.Choices = ValuesOf(item.Key);
            row.Check("Verrouillée pour l'utilisateur", () => item.Locked, v => item.Locked = v);
            row.Check("Pour l'écran de connexion", () => item.LoginScreen, v => item.LoginScreen = v, "GDM seulement");
        });

    public override Task OnActivatedAsync()
    {
        foreach (var picture in _pictures)
        {
            picture.IsActive = true;
            _ = picture.ReadAsync();
        }

        Boot.Activate();
        return base.OnActivatedAsync();
    }

    public override void OnDeactivated()
    {
        base.OnDeactivated();
        foreach (var picture in _pictures)
        {
            picture.IsActive = false;
            picture.Cancel();
        }

        Boot.Deactivate();
    }

    protected override void Load()
    {
        base.Load();
        Boot.Load();
        OnPropertyChanged(nameof(Appearance));
        OnPropertyChanged(nameof(AutostartHeader));
        RefreshPreset();
    }

    protected override void OnChanged()
    {
        base.OnChanged();
        Boot.Check(EditDelay);
        OnPropertyChanged(nameof(AutostartHeader));
        Catalog.Mark(Desktop.Dconf.Select(d => d.Key));
    }

    private protected override LinuxDesktopContent Read(ILinuxRoot root, CancellationToken cancellationToken) =>
        new(LinuxDesktopInventory.Read(root, cancellationToken: cancellationToken), LinuxDconfCatalog.Read(root, cancellationToken), LinuxPrinterInventory.Read(root, cancellationToken));

    private protected override void Show(LinuxDesktopContent? content)
    {
        var desktop = content?.Desktop ?? new LinuxDesktopInventory();
        _keys = (content?.Keys ?? []).ToDictionary(k => k.Key, StringComparer.Ordinal);
        _applications = Named(desktop.Applications);
        _types = [.. CommonTypes, .. desktop.MimeTypes.Where(t => !CommonTypes.Any(c => c.Value == t)).Select(t => new Choice<string>(t, t))];
        Environment.Choices = Environments(desktop.Environments);
        RemoveEnvironments.Choices = Environments(desktop.Environments);
        DefaultSession.Choices = Named(desktop.Sessions);
        _accounts = desktop.Accounts;
        Theme.Choices = Values(desktop.Themes);
        IconTheme.Choices = Values(desktop.IconThemes);
        Favorites.Choices = _applications;
        Autostart.Show(desktop.Autostart.Select(a => (a.Id, (string?)a.Name)).ToList());
        Suggest(DefaultApplications, 0, _types);
        Suggest(DefaultApplications, 1, _applications);
        foreach (var row in Dconf.Items.OfType<LinuxRowViewModel>())
        {
            row.Fields.OfType<RowSuggestion>().Single().Choices = ValuesOf(((LinuxDconfValue)row.Model).Key);
        }

        _models = [.. GenericModels, .. (content?.Printers ?? []).Where(p => !GenericModels.Any(g => g.Value == p.Id)).Select(p => new Choice<string>(p.Id, p.Id, p.Name))];
        foreach (var printer in Printers.Items.OfType<LinuxPrinterViewModel>())
        {
            printer.Driver.Choices = _models;
        }

        Catalog.Show(content?.Keys ?? [], Desktop.Dconf.Select(d => d.Key));
        Wallpaper.Original = PictureOf("/org/gnome/desktop/background/picture-uri");
        LockScreen.Original = PictureOf("/org/gnome/desktop/screensaver/picture-uri");
        foreach (var picture in _pictures)
        {
            picture.File.Choices = desktop.Backgrounds.Select(b => new Choice<string>(b, b[(b.LastIndexOf('/') + 1)..], b[..b.LastIndexOf('/')])).ToList();
            _ = picture.ReadAsync();
        }

        RefreshPreset();
    }

    /// <summary>Comptes de l'image et comptes que le preset crée.</summary>
    private void RefreshPreset()
    {
        AutoLogin.Choices = Values(_accounts.Concat(Session.Preset.Linux.Identity.Accounts.Where(a => !a.System).Select(a => a.Name)).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal));
        Catalog.Mark(Desktop.Dconf.Select(d => d.Key));
    }

    /// <summary>Environnements connus, ceux de l'image signalés.</summary>
    private static IReadOnlyList<Choice<string>> Environments(IReadOnlyList<string> present) =>
        LinuxDesktopModule.Environments.Select(e => new Choice<string>(e.Id, e.Name, present.Contains(e.Id) ? "Dans l'image" : null)).ToList();

    private static IReadOnlyList<Choice<string>> Named(IReadOnlyList<LinuxNamedItem> items) => items.Select(i => new Choice<string>(i.Id, i.Name, i.Id)).ToList();

    private static IReadOnlyList<Choice<string>> Values(IEnumerable<string> values) => values.Select(v => new Choice<string>(v, v)).ToList();

    private string NameOf(string application) => _applications.FirstOrDefault(a => a.Value == LinuxDesktopModule.ApplicationId(application))?.Label ?? application;

    private IReadOnlyList<Choice<string>> ValuesOf(string key) => _keys.GetValueOrDefault(key) switch
    {
        null => [],
        { Values.Count: > 0 } known => Values(known.Values),
        { Default: "true" or "false" } => Values(["true", "false"]),
        { Default.Length: > 0 } known => [new Choice<string>(known.Default, known.Default, "Valeur de la distribution")],
        _ => [],
    };

    /// <summary>Applications que la distribution épingle dans GNOME.</summary>
    private List<string> CurrentFavorites() =>
        _keys.GetValueOrDefault("/org/gnome/shell/favorite-apps") is { } key ? Quoted().Matches(key.Default).Select(m => m.Groups["text"].Value).ToList() : [];

    private string? PictureOf(string key) =>
        _keys.GetValueOrDefault(key)?.Default.Trim('\'', '"') is { } uri && uri.StartsWith("file:///", StringComparison.Ordinal) ? Uri.UnescapeDataString(uri["file://".Length..]) : null;

    private LinuxPrinterViewModel CreatePrinter(LinuxPrinterOptions printer, AdditionServices services)
    {
        var row = new LinuxPrinterViewModel(printer, services);
        row.Driver.Choices = _models;
        return row;
    }

    private LinuxPictureViewModel Picture(string property, string label, Func<string?> read, Action<string?> write, string placeholder) =>
        new(Fields.File(property, label, read, write, LinuxPictureViewModel.Filter, placeholder, LinuxDesktopModule.IsInImage), Services, Contents);

    /// <summary>Ajoute des clés de l'image avec leur valeur actuelle, ou montre celle que le preset fixe déjà.</summary>
    private void AddKeys(IReadOnlyList<LinuxDconfRow> rows)
    {
        var known = Desktop.Dconf.Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
        Dconf.Add(rows.Where(r => !known.Contains(r.Key)).Select(r => new LinuxDconfValue { Key = r.Key, Value = r.Default }));
        if (rows.All(r => known.Contains(r.Key)))
        {
            Dconf.Selected = Dconf.Rows.FirstOrDefault(r => ((LinuxDconfValue)r.Model).Key == rows[0].Key) ?? Dconf.Selected;
        }

        SelectedTab = DconfTab;
    }

    /// <summary>Ajoute les clés d'une sauvegarde de <c>dconf dump</c> ; une clé que le preset fixe déjà prend la valeur de la sauvegarde.</summary>
    [RelayCommand]
    private async Task ImportDconfAsync()
    {
        const string title = "Importer une sauvegarde dconf";
        if (Services.Dialogs.OpenFile(title, DconfFilter, Services.Paths.PresetDirectory) is not { Length: > 0 } path)
        {
            return;
        }

        var content = await Services.Inspector.ReadAsync(path, MaxDconfSize, CancellationToken.None);
        var text = content is null ? string.Empty : PlanInputText.Decode(content);
        var dump = LinuxDconfText.ReadDump(text);
        if (dump.Values.Count == 0)
        {
            Services.Dialogs.ShowError(title, content is null ? "Lecture impossible." : "Aucune clé dans ce fichier.");
            return;
        }

        if (dump.IsPartial)
        {
            if (Services.Dialogs.PromptText(title, "Chemin donné à dconf dump", dump.FindRoot(_keys.Keys) ?? "/") is not { } root)
            {
                return;
            }

            dump = LinuxDconfText.ReadDump(text, root);
        }

        var known = Desktop.Dconf.Where(d => !d.LoginScreen).ToLookup(d => d.Key, StringComparer.Ordinal);
        foreach (var value in dump.Values)
        {
            foreach (var item in known[value.Key])
            {
                item.Value = value.Value;
            }
        }

        Dconf.Load();
        Dconf.Add(dump.Values.Where(v => !known.Contains(v.Key)));
        OnChanged();
        if (dump.Unread.Count > 0)
        {
            Services.Dialogs.ShowWarning(title, "Lignes non lues :\n" + string.Join('\n', dump.Unread.Take(10)));
        }
    }

    [GeneratedRegex("'(?<text>[^']+)'")]
    private static partial Regex Quoted();
}
