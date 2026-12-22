using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// Page « Paramètres système » : langue, formats régionaux, clavier et fuseau horaire, applications par défaut, menu Démarrer,
/// informations du fabricant et fichiers à copier dans l'image. Écrit la section <c>settings</c> du preset.
/// </summary>
public sealed partial class SettingsViewModel : PageViewModel, ICheckedInputOwner
{
    /// <summary>Commande à lancer sur un poste de référence pour produire le fichier d'associations.</summary>
    public const string ExportAssociationsCommand = @"dism /Online /Export-DefaultAppAssociations:C:\associations.xml";

    private const string Prefix = "settings.";
    private const string FilesPrefix = "settings.files[";

    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private readonly IMessenger _messenger;
    private readonly PresetPathResolver _paths;
    private readonly PresetSectionValidator _validator;
    private readonly SystemSettingsInspector _inspector;
    private readonly Dictionary<InternationalFieldViewModel, string> _internationalPaths;
    private readonly Dictionary<SettingPathViewModel, string> _inputPaths;
    private readonly Lock _checksLock = new();
    private bool _isActive;
    private bool _isLoading;
    private int _pendingChecks;

    public SettingsViewModel(
        ProjectSession session,
        IDialogService dialogs,
        IClipboardService clipboard,
        IMessenger messenger,
        PresetPathResolver paths,
        PresetSectionValidator validator,
        SystemSettingsInspector inspector)
        : base(session)
    {
        _dialogs = dialogs;
        _clipboard = clipboard;
        _messenger = messenger;
        _paths = paths;
        _validator = validator;
        _inspector = inspector;

        AllIntl = Field(
            "Tout en une fois",
            "Langue d'interface, formats, clavier et programmes non Unicode. Les lignes suivantes, si elles sont remplies, priment.",
            InternationalChoices.DisplayLanguages,
            (s, v) => s.AllIntl = v,
            InternationalChoices.DescribeLocale);
        UILanguage = Field(
            "Langue d'interface",
            "Menus et messages de Windows. La langue doit être présente dans l'image.",
            InternationalChoices.DisplayLanguages,
            (s, v) => s.UILanguage = v,
            InternationalChoices.DescribeLocale);
        UserLocale = Field(
            "Formats régionaux",
            "Dates, nombres et monnaie des nouveaux comptes.",
            InternationalChoices.Regions,
            (s, v) => s.UserLocale = v,
            InternationalChoices.DescribeLocale);
        SystemLocale = Field(
            "Programmes non Unicode",
            "Langue du système pour les anciennes applications (accents).",
            InternationalChoices.Regions,
            (s, v) => s.SystemLocale = v,
            InternationalChoices.DescribeLocale);
        InputLocale = Field(
            "Clavier",
            "Langue:clavier, par exemple 040c:0000040c pour le français AZERTY, ou un nom de langue (fr-FR). Plusieurs valeurs : séparez-les par « ; ».",
            InternationalChoices.Keyboards,
            (s, v) => s.InputLocale = v,
            InternationalChoices.DescribeInputLocale);
        TimeZone = Field(
            "Fuseau horaire",
            "Identifiant Windows : Romance Standard Time pour Paris, Bruxelles et Madrid. Saisissez une ville pour le trouver.",
            InternationalChoices.TimeZones,
            (s, v) => s.TimeZone = v,
            InternationalChoices.DescribeTimeZone,
            InternationalChoices.SuggestTimeZone);
        _internationalPaths = new()
        {
            [AllIntl] = Prefix + "allIntl",
            [UILanguage] = Prefix + "uiLanguage",
            [UserLocale] = Prefix + "userLocale",
            [SystemLocale] = Prefix + "systemLocale",
            [InputLocale] = Prefix + "inputLocale",
            [TimeZone] = Prefix + "timeZone",
        };

        DefaultAppAssociations = Input(
            "Associations d'applications par défaut",
            @"ex. {preset}\associations.xml",
            "Export d'associations (*.xml)|*.xml|Tous les fichiers (*.*)|*.*",
            (s, v) => s.DefaultAppAssociations = v,
            _inspector.CheckAssociationsAsync);
        StartLayout = Input(
            "Disposition du menu Démarrer",
            @"ex. {preset}\LayoutModification.json",
            "Disposition du menu Démarrer (*.json;*.xml)|*.json;*.xml|Tous les fichiers (*.*)|*.*",
            (s, v) => s.StartLayout = v,
            _inspector.CheckStartLayoutAsync);
        OemFolder = Input(
            "Dossier $OEM$",
            @"ex. {preset}\$OEM$",
            filter: null,
            (s, v) => s.OemFolder = v,
            _inspector.CheckOemFolderAsync);
        OemLogo = Input(
            "Logo du fabricant",
            @"ex. {preset}\logo.bmp",
            "Images BMP (*.bmp)|*.bmp|Tous les fichiers (*.*)|*.*",
            (_, v) => WriteOem(o => o.LogoPath = v),
            _inspector.CheckOemLogoAsync);
        _inputPaths = new()
        {
            [DefaultAppAssociations] = Prefix + "defaultAppAssociations",
            [StartLayout] = Prefix + "startLayout",
            [OemFolder] = Prefix + "oemFolder",
            [OemLogo] = Prefix + "oem.logoPath",
        };

        session.PresetReplaced += (_, _) => Reload();
        session.PropertyChanged += OnSessionPropertyChanged;
        Reload();
    }

    public override string Title => "Paramètres système";

    public override string? Subtitle => "Langue, fuseau horaire, applications par défaut, informations du fabricant et fichiers à copier dans l'image.";

    public override string Glyph => "\uE770";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 40;

    // ----- Langue, région et fuseau horaire -----

    /// <summary><c>dism /Set-AllIntl</c>.</summary>
    public InternationalFieldViewModel AllIntl { get; }

    public InternationalFieldViewModel UILanguage { get; }

    public InternationalFieldViewModel UserLocale { get; }

    public InternationalFieldViewModel SystemLocale { get; }

    public InternationalFieldViewModel InputLocale { get; }

    public InternationalFieldViewModel TimeZone { get; }

    /// <summary>Langues installées dans l'édition visée, ou explication si elles ne sont pas connues.</summary>
    public string LanguagesText => TargetEdition.Of(Session) switch
    {
        null => "Aucune édition choisie : la présence de la langue d'interface dans l'image n'est pas vérifiée.",
        { Languages.Count: > 0 } edition =>
            $"Langues présentes dans {TargetName} : {string.Join(", ", edition.Languages.Select(l => InternationalChoices.DescribeLocale(l) is { } name ? $"{name} [{l}]" : l))}.",
        _ => $"Langues de {TargetName} inconnues : la présence de la langue d'interface n'est pas vérifiée.",
    };

    /// <summary>Le preset produit un fichier de réponses, dont les paramètres internationaux priment pendant l'installation.</summary>
    public bool HasAnswerFile => Session.Preset.Unattend is { Enabled: true };

    // ----- Applications par défaut et menu Démarrer -----

    public SettingPathViewModel DefaultAppAssociations { get; }

    public SettingPathViewModel StartLayout { get; }

    /// <summary>Commande d'export affichée dans la page (voir <see cref="CopyExportCommandCommand"/>).</summary>
    public string ExportCommandText => ExportAssociationsCommand;

    // ----- Informations du fabricant -----

    [ObservableProperty]
    private string _manufacturer = string.Empty;

    [ObservableProperty]
    private string _model = string.Empty;

    [ObservableProperty]
    private string _supportPhone = string.Empty;

    [ObservableProperty]
    private string _supportHours = string.Empty;

    [ObservableProperty]
    private string _supportUrl = string.Empty;

    /// <summary>Problème de l'adresse du support, ou null.</summary>
    [ObservableProperty]
    private string? _supportUrlProblem;

    public SettingPathViewModel OemLogo { get; }

    public bool HasOemInformation => Session.Preset.Settings.Oem is not null;

    // ----- Fichiers à copier -----

    public ObservableCollection<FileCopyViewModel> Files { get; } = [];

    public bool HasFiles => Files.Count > 0;

    public SettingPathViewModel OemFolder { get; }

    // ----- Ensemble de la page -----

    /// <summary>Paramètres en erreur, qui bloqueraient la construction, ou null.</summary>
    public string? ProblemsText
    {
        get
        {
            var labels = _internationalPaths.Keys.Where(f => f.HasError).Select(f => f.Label)
                .Concat(Inputs.Where(i => i.HasError).Select(i => i.Label))
                .Distinct()
                .ToList();
            return labels.Count == 0 ? null : $"À corriger avant de construire l'image : {string.Join(", ", labels.Select(l => char.ToLowerInvariant(l[0]) + l[1..]))}.";
        }
    }

    /// <summary>Contrôles en cours, ou terminés.</summary>
    internal Task Checks => Task.WhenAll(Inputs.Select(i => i.Completion));

    /// <summary>Pause avant de contrôler une saisie : les fichiers ne sont pas relus à chaque touche.</summary>
    internal TimeSpan CheckDelay { get; set; } = TimeSpan.FromMilliseconds(400);

    /// <summary>Les fichiers, l'édition visée ou le fichier de réponses ont pu changer depuis la dernière visite.</summary>
    public override Task OnActivatedAsync()
    {
        _isActive = true;
        OnPropertyChanged(nameof(HasAnswerFile));
        Validate();
        StartChecks();
        return Checks;
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        foreach (var input in Inputs)
        {
            input.StopCheck();
        }
    }

    /// <summary>Relit le preset (chargement, nouveau preset).</summary>
    public void Reload()
    {
        var settings = Settings;
        _isLoading = true;
        try
        {
            AllIntl.Load(settings.AllIntl);
            UILanguage.Load(settings.UILanguage);
            UserLocale.Load(settings.UserLocale);
            SystemLocale.Load(settings.SystemLocale);
            InputLocale.Load(settings.InputLocale);
            TimeZone.Load(settings.TimeZone);
            DefaultAppAssociations.Load(settings.DefaultAppAssociations);
            StartLayout.Load(settings.StartLayout);
            OemFolder.Load(settings.OemFolder);
            LoadOem(settings.Oem);
        }
        finally
        {
            _isLoading = false;
        }

        foreach (var file in Files)
        {
            file.StopCheck();
        }

        Files.Clear();
        foreach (var copy in settings.Files.Where(f => f is not null))
        {
            Files.Add(CreateCopy(copy));
        }

        StatusMessage = null;
        OnPropertyChanged(nameof(HasFiles));
        OnPropertyChanged(nameof(HasAnswerFile));
        Validate();
        StartChecks();
    }

    [RelayCommand]
    private void GoToAnswerFile() => _messenger.Send(new NavigateToPageNamedRequest("UnattendViewModel"));

    [RelayCommand]
    private void CopyExportCommand()
    {
        _clipboard.SetText(ExportAssociationsCommand);
        StatusMessage = "Commande copiée.";
    }

    /// <summary>Efface toutes les informations du fabricant.</summary>
    [RelayCommand(CanExecute = nameof(HasOemInformation))]
    private void ClearOem()
    {
        Settings.Oem = null;
        _isLoading = true;
        try
        {
            LoadOem(null);
        }
        finally
        {
            _isLoading = false;
        }

        AfterEdit();
        StartCheck(OemLogo, TimeSpan.Zero);
    }

    // ----- Fichiers à copier : commandes -----

    /// <summary>Choisit un ou plusieurs fichiers à copier.</summary>
    [RelayCommand]
    private void AddFiles() =>
        AddCopies(_dialogs.OpenFiles("Fichiers à copier dans l'image", "Tous les fichiers (*.*)|*.*", _paths.PresetDirectory));

    /// <summary>Choisit un dossier à copier.</summary>
    [RelayCommand]
    private void AddFolder()
    {
        if (_dialogs.OpenFolder("Dossier à copier dans l'image", _paths.PresetDirectory) is { } folder)
        {
            AddCopies([folder]);
        }
    }

    [RelayCommand]
    private void RemoveFile(FileCopyViewModel? file)
    {
        if (file is null || !Files.Remove(file))
        {
            return;
        }

        file.StopCheck();
        Settings.Files.Remove(file.Copy);
        OnPropertyChanged(nameof(HasFiles));
        AfterEdit();
    }

    private void AddCopies(IReadOnlyList<string> sources)
    {
        if (sources.Count == 0)
        {
            return;
        }

        // Une série de fichiers va le plus souvent au même endroit : le dossier de la copie précédente est repris.
        var folder = Files.LastOrDefault()?.Copy.Destination is { } last && last.TrimEnd().EndsWith(WinPath.Separator) ? last : string.Empty;
        foreach (var source in sources)
        {
            var copy = new FileCopy { Source = _paths.ToPortablePath(source), Destination = folder };
            Settings.Files.Add(copy);
            var row = CreateCopy(copy);
            Files.Add(row);
            StartCheck(row, TimeSpan.Zero);
        }

        OnPropertyChanged(nameof(HasFiles));
        AfterEdit();
    }

    private FileCopyViewModel CreateCopy(FileCopy copy) => new(this, copy, Session, _dialogs, _paths, _inspector);

    // ----- Contrôles -----

    void ICheckedInputOwner.OnInputEdited(CheckedInput input)
    {
        AfterEdit();
        StartCheck(input, CheckDelay);
    }

    void ICheckedInputOwner.BeginCheck() => CountChecks(1);

    void ICheckedInputOwner.EndCheck()
    {
        CountChecks(-1);
        OnPropertyChanged(nameof(ProblemsText));
    }

    /// <summary>Les contrôles se terminent en parallèle quand il n'y a pas de fil d'interface (tests, ligne de commande).</summary>
    private void CountChecks(int change)
    {
        lock (_checksLock)
        {
            _pendingChecks += change;
            IsBusy = _pendingChecks > 0;
        }
    }

    private IEnumerable<CheckedInput> Inputs => [DefaultAppAssociations, StartLayout, OemLogo, .. Files, OemFolder];

    private SystemSettingsOptions Settings => Session.Preset.Settings;

    private string TargetName => TargetEdition.Describe(Session) ?? "l'édition visée";

    private void StartChecks()
    {
        foreach (var input in Inputs)
        {
            StartCheck(input, TimeSpan.Zero);
        }
    }

    /// <summary>Contrôle une saisie ; rien n'est lu tant que la page n'est pas affichée.</summary>
    private void StartCheck(CheckedInput input, TimeSpan delay)
    {
        if (_isActive)
        {
            input.StartCheck(delay);
        }
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(ProjectSession.SelectedEdition) or nameof(ProjectSession.Mounted)))
        {
            return;
        }

        // La langue installée, la build (menu Démarrer) et le dossier de montage (destinations) dépendent de l'édition.
        OnPropertyChanged(nameof(LanguagesText));
        foreach (var file in Files)
        {
            file.NotifyImageChanged();
        }

        Validate();
        StartChecks();
    }

    private void AfterEdit()
    {
        Session.MarkDirty();
        StatusMessage = null;
        Validate();
    }

    /// <summary>Recalcule les messages de tous les champs d'après la validation du preset.</summary>
    private void Validate()
    {
        var issues = _validator.Validate(Prefix).ToLookup(i => i.Path!, StringComparer.Ordinal);
        foreach (var (field, path) in _internationalPaths)
        {
            field.Messages = field == AllIntl || field == UILanguage
                ? [.. issues[path], .. _inspector.CheckInstalledLanguage(PresetPathResolver.Clean(field.Value))]
                : [.. issues[path]];
        }

        foreach (var (input, path) in _inputPaths)
        {
            input.SetPresetIssues([.. issues[path]]);
        }

        foreach (var file in Files)
        {
            var path = $"{FilesPrefix}{Settings.Files.IndexOf(file.Copy)}]";
            file.SetPresetIssues([.. issues.Where(g => g.Key.StartsWith(path, StringComparison.Ordinal)).SelectMany(g => g)]);
        }

        SupportUrlProblem = issues[Prefix + "oem.supportUrl"].FirstOrDefault()?.Message;
        OnPropertyChanged(nameof(HasOemInformation));
        OnPropertyChanged(nameof(ProblemsText));
        ClearOemCommand.NotifyCanExecuteChanged();
    }

    // ----- Écriture du preset -----

    private InternationalFieldViewModel Field(
        string label,
        string hint,
        IReadOnlyList<InternationalChoice> choices,
        Action<SystemSettingsOptions, string?> write,
        Func<string, string?> describe,
        Func<string, InternationalChoice?>? suggest = null) =>
        new(label, hint, choices, value =>
        {
            write(Settings, value);
            AfterEdit();
        }, describe, suggest);

    private SettingPathViewModel Input(
        string label,
        string example,
        string? filter,
        Action<SystemSettingsOptions, string?> write,
        Func<string, CancellationToken, Task<SettingCheck>> check) =>
        new(this, label, example, filter, _dialogs, _paths, value => write(Settings, value), check);

    partial void OnManufacturerChanged(string value) => WriteOem(o => o.Manufacturer = Clean(value));

    partial void OnModelChanged(string value) => WriteOem(o => o.Model = Clean(value));

    partial void OnSupportPhoneChanged(string value) => WriteOem(o => o.SupportPhone = Clean(value));

    partial void OnSupportHoursChanged(string value) => WriteOem(o => o.SupportHours = Clean(value));

    partial void OnSupportUrlChanged(string value) => WriteOem(o => o.SupportUrl = Clean(value));

    /// <summary>Écrit une information du fabricant ; la section disparaît du preset quand elle est vide.</summary>
    private void WriteOem(Action<OemInformation> write)
    {
        if (_isLoading)
        {
            return;
        }

        var oem = Settings.Oem ?? new OemInformation();
        write(oem);
        var isEmpty = new[] { oem.Manufacturer, oem.Model, oem.SupportPhone, oem.SupportHours, oem.SupportUrl, oem.LogoPath }.All(string.IsNullOrWhiteSpace);
        Settings.Oem = isEmpty ? null : oem;
        AfterEdit();
    }

    private void LoadOem(OemInformation? oem)
    {
        Manufacturer = oem?.Manufacturer ?? string.Empty;
        Model = oem?.Model ?? string.Empty;
        SupportPhone = oem?.SupportPhone ?? string.Empty;
        SupportHours = oem?.SupportHours ?? string.Empty;
        SupportUrl = oem?.SupportUrl ?? string.Empty;
        OemLogo.Load(oem?.LogoPath);
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
