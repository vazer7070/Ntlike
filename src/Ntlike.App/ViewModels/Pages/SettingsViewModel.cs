using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Imaging;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Dossier du menu Démarrer, montré ou non aux nouveaux comptes.</summary>
public sealed partial class StartFolderItem(StartFolder folder, Func<List<StartFolder>> folders, Action edited) : ObservableObject
{
    public string Label { get; } = PresetNames.Of(folder) ?? folder.ToString();

    public bool IsChecked
    {
        get => folders().Contains(folder);
        set
        {
            if (value == IsChecked)
            {
                return;
            }

            var list = folders();
            list.RemoveAll(f => f == folder);
            if (value)
            {
                list.Add(folder);
                list.Sort();
            }

            OnPropertyChanged();
            edited();
        }
    }

    internal void Refresh() => OnPropertyChanged(nameof(IsChecked));
}

/// <summary>
/// Page « Paramètres système » : nom de l'ordinateur et propriétaire (section <c>unattend</c>), édition et clé de produit, langue,
/// clavier et fuseau horaire, applications par défaut, menu Démarrer et informations du fabricant (section <c>settings</c>),
/// alimentation (<c>additions.power</c>). Les fichiers à copier sont sur la page « Fichiers ».
/// </summary>
public sealed partial class SettingsViewModel : PageViewModel, ICheckedInputOwner
{
    private const string Prefix = "settings.";
    private const string PowerPrefix = "additions.power.";
    private const string UnattendPrefix = "unattend.computerName";

    /// <summary>Durée la plus longue que <c>powercfg</c> convertit en secondes.</summary>
    private const int MaxMinutes = 71_582_788;

    private static readonly InternationalChoice[] DurationChoices =
    [
        new("0", "Jamais"), new("5", "5 min"), new("10", "10 min"), new("15", "15 min"), new("30", "30 min"), new("60", "1 h"), new("120", "2 h"), new("240", "4 h"),
    ];

    private readonly IDialogService _dialogs;
    private readonly IMessenger _messenger;
    private readonly PresetPathResolver _paths;
    private readonly PresetSectionValidator _validator;
    private readonly SystemSettingsInspector _inspector;
    private readonly EditionChoices _editions;
    private readonly Dictionary<ChoiceFieldViewModel, string> _fieldPaths;
    private readonly Dictionary<SettingPathViewModel, string> _inputPaths;
    private readonly LatestTask _readingEditions = new();
    private readonly Lock _checksLock = new();
    private IReadOnlyList<string>? _targetEditions;
    private bool _isActive;
    private bool _isLoading;
    private int _pendingChecks;

    public SettingsViewModel(
        ProjectSession session,
        IDialogService dialogs,
        IMessenger messenger,
        PresetPathResolver paths,
        PresetSectionValidator validator,
        SystemSettingsInspector inspector,
        EditionChoices editions)
        : base(session)
    {
        _dialogs = dialogs;
        _messenger = messenger;
        _paths = paths;
        _validator = validator;
        _inspector = inspector;
        _editions = editions;

        Edition = Field("Nouvelle édition", null, EditionChoices.Editions(null), (s, v) =>
        {
            s.Edition = v;
            RefreshEditionChoices();
        }, EditionChoices.DescribeEdition);
        ProductKey = Field("Clé de produit", null, EditionChoices.Keys(null, null, null), (s, v) => s.ProductKey = v, EditionChoices.DescribeKey);
        AllIntl = Field(
            "Tout en une fois",
            "Langue d'interface, formats, clavier et programmes non Unicode",
            InternationalChoices.DisplayLanguages,
            (s, v) => s.AllIntl = v,
            InternationalChoices.DescribeLocale);
        UILanguage = Field("Langue d'interface", null, InternationalChoices.DisplayLanguages, (s, v) => s.UILanguage = v, InternationalChoices.DescribeLocale);
        UserLocale = Field("Formats régionaux", null, InternationalChoices.Regions, (s, v) => s.UserLocale = v, InternationalChoices.DescribeLocale);
        SystemLocale = Field("Programmes non Unicode", null, InternationalChoices.Regions, (s, v) => s.SystemLocale = v, InternationalChoices.DescribeLocale);
        InputLocale = Field(
            "Clavier",
            "Langue:clavier (040c:0000040c) ou langue (fr-FR) ; plusieurs valeurs séparées par « ; »",
            InternationalChoices.Keyboards,
            (s, v) => s.InputLocale = v,
            InternationalChoices.DescribeInputLocale);
        TimeZone = Field(
            "Fuseau horaire",
            "Identifiant Windows, ou une ville",
            InternationalChoices.TimeZones,
            (s, v) => s.TimeZone = v,
            InternationalChoices.DescribeTimeZone,
            InternationalChoices.SuggestTimeZone);
        DisplayTimeoutAc = Duration("Écran, sur secteur", (p, m) => p.DisplayTimeoutAc = m);
        DisplayTimeoutDc = Duration("Écran, sur batterie", (p, m) => p.DisplayTimeoutDc = m);
        SleepTimeoutAc = Duration("Veille, sur secteur", (p, m) => p.SleepTimeoutAc = m);
        SleepTimeoutDc = Duration("Veille, sur batterie", (p, m) => p.SleepTimeoutDc = m);
        _fieldPaths = new()
        {
            [Edition] = Prefix + "edition",
            [ProductKey] = Prefix + "productKey",
            [AllIntl] = Prefix + "allIntl",
            [UILanguage] = Prefix + "uiLanguage",
            [UserLocale] = Prefix + "userLocale",
            [SystemLocale] = Prefix + "systemLocale",
            [InputLocale] = Prefix + "inputLocale",
            [TimeZone] = Prefix + "timeZone",
            [DisplayTimeoutAc] = PowerPrefix + "displayTimeoutAc",
            [DisplayTimeoutDc] = PowerPrefix + "displayTimeoutDc",
            [SleepTimeoutAc] = PowerPrefix + "sleepTimeoutAc",
            [SleepTimeoutDc] = PowerPrefix + "sleepTimeoutDc",
        };

        DefaultAppAssociations = Input(
            "Associations de fichiers",
            @"{preset}\associations.xml",
            "Associations (*.xml)|*.xml|Tous les fichiers (*.*)|*.*",
            v => Settings.DefaultAppAssociations = v,
            _inspector.CheckAssociationsAsync);
        StartLayout = Input(
            "Menu Démarrer",
            @"{preset}\LayoutModification.json",
            "Disposition du menu Démarrer (*.json;*.xml)|*.json;*.xml|Tous les fichiers (*.*)|*.*",
            v => Settings.StartLayout = v,
            _inspector.CheckStartLayoutAsync);
        StartFolders = [.. Enum.GetValues<StartFolder>().Select(f => new StartFolderItem(f, () => Settings.StartFolders, AfterEdit))];
        OemLogo = Input(
            "Logo",
            @"{preset}\logo.bmp",
            "Images BMP (*.bmp)|*.bmp|Tous les fichiers (*.*)|*.*",
            v => WriteOem(o => o.LogoPath = v),
            _inspector.CheckOemLogoAsync);
        PowerPlanFile = Input(
            "Mode exporté",
            @"{preset}\mode.pow",
            "Modes de gestion de l'alimentation (*.pow)|*.pow|Tous les fichiers (*.*)|*.*",
            v => WritePower(p => p.PlanFile = v),
            _inspector.CheckFileAsync);
        _inputPaths = new()
        {
            [DefaultAppAssociations] = Prefix + "defaultAppAssociations",
            [StartLayout] = Prefix + "startLayout",
            [OemLogo] = Prefix + "oem.logoPath",
            [PowerPlanFile] = PowerPrefix + "planFile",
        };

        ReloadWithPreset(Reload);
        session.PropertyChanged += OnSessionPropertyChanged;
        session.Contents.Invalidated += (_, _) => ReadEditions();
        Reload();
    }

    public override string Title => "Paramètres système";

    public override string Glyph => "\uE770";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 40;

    // ----- Ordinateur -----

    public static IReadOnlyList<Choice<ComputerNameMode>> NameModeChoices { get; } = Choices.ForEnum<ComputerNameMode>(m => m switch
    {
        ComputerNameMode.Random => "Aléatoire",
        ComputerNameMode.Fixed => "Fixe",
        ComputerNameMode.Prompt => "Demandé à l'installation",
        ComputerNameMode.Pattern => "Modèle",
        _ => null,
    });

    public IReadOnlyList<Choice<ComputerNameMode>> NameModes => NameModeChoices;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasComputerName), nameof(ComputerNameExample), nameof(ComputerNameLabel))]
    private ComputerNameMode _nameMode;

    [ObservableProperty]
    private string _computerName = string.Empty;

    /// <summary>Le mode choisi demande un nom ou un modèle, ou peut en proposer un.</summary>
    public bool HasComputerName => NameMode != ComputerNameMode.Random;

    public string ComputerNameLabel => NameMode == ComputerNameMode.Prompt ? "Nom proposé" : "Nom de l'ordinateur";

    public string ComputerNameExample => NameMode switch
    {
        ComputerNameMode.Pattern => "PC-{SERIAL:8}, LAB-{MAC:6}, WS-{RANDOM:5}",
        ComputerNameMode.Prompt => "Nom proposé : PC-{SERIAL:8}",
        _ => "PC-ACCUEIL",
    };

    [ObservableProperty]
    private ValidationIssue? _computerNameIssue;

    [ObservableProperty]
    private string _owner = string.Empty;

    [ObservableProperty]
    private string _organization = string.Empty;

    /// <summary>Le nom et le propriétaire ne sont pas appliqués : le fichier de réponses qui les porte est désactivé.</summary>
    public bool NeedsAnswerFile => !HasAnswerFile && (NameMode != ComputerNameMode.Random || Owner.Length > 0 || Organization.Length > 0);

    // ----- Édition -----

    public ChoiceFieldViewModel Edition { get; }

    public ChoiceFieldViewModel ProductKey { get; }

    /// <summary>Édition de l'image, ou null.</summary>
    public string? CurrentEdition => TargetEdition.Of(Session)?.EditionId is { Length: > 0 } id ? $"Image : {id}" : null;

    // ----- Langue, région et fuseau horaire -----

    /// <summary><c>dism /Set-AllIntl</c>.</summary>
    public ChoiceFieldViewModel AllIntl { get; }

    public ChoiceFieldViewModel UILanguage { get; }

    public ChoiceFieldViewModel UserLocale { get; }

    public ChoiceFieldViewModel SystemLocale { get; }

    public ChoiceFieldViewModel InputLocale { get; }

    public ChoiceFieldViewModel TimeZone { get; }

    /// <summary>Langues installées dans l'édition visée, ou null si elles ne sont pas connues.</summary>
    public string? LanguagesText => TargetEdition.Of(Session) is { Languages.Count: > 0 } edition ? $"Image : {string.Join(", ", edition.Languages)}" : null;

    /// <summary>Le preset produit un fichier de réponses.</summary>
    public bool HasAnswerFile => Session.Preset.Unattend is { Enabled: true };

    /// <summary>Des paramètres de cette page sont remplacés par ceux du fichier de réponses pendant l'installation.</summary>
    public bool IsOverridden => HasAnswerFile && new[] { AllIntl, UILanguage, UserLocale, SystemLocale, InputLocale, TimeZone }.Any(f => f.Value.Length > 0);

    // ----- Applications par défaut et menu Démarrer -----

    public SettingPathViewModel DefaultAppAssociations { get; }

    public SettingPathViewModel StartLayout { get; }

    /// <summary>Dossiers du menu Démarrer de Windows 11.</summary>
    public IReadOnlyList<StartFolderItem> StartFolders { get; }

    // ----- Alimentation -----

    public static IReadOnlyList<Choice<PowerPlanKind>> PowerPlanChoices { get; } = Choices.ForEnum<PowerPlanKind>(p => p switch
    {
        PowerPlanKind.Keep => "Inchangé",
        PowerPlanKind.Balanced => "Utilisation normale",
        PowerPlanKind.HighPerformance => "Performances élevées",
        PowerPlanKind.PowerSaver => "Économies d'énergie",
        PowerPlanKind.Ultimate => "Performances optimales",
        _ => null,
    });

    public static IReadOnlyList<Choice<bool?>> HibernateChoices { get; } = [new(null, "Inchangée"), new(true, "Activée"), new(false, "Désactivée")];

    public IReadOnlyList<Choice<PowerPlanKind>> PowerPlans => PowerPlanChoices;

    public IReadOnlyList<Choice<bool?>> HibernateModes => HibernateChoices;

    [ObservableProperty]
    private PowerPlanKind _powerPlan;

    public SettingPathViewModel PowerPlanFile { get; }

    public ChoiceFieldViewModel DisplayTimeoutAc { get; }

    public ChoiceFieldViewModel DisplayTimeoutDc { get; }

    public ChoiceFieldViewModel SleepTimeoutAc { get; }

    public ChoiceFieldViewModel SleepTimeoutDc { get; }

    [ObservableProperty]
    private Choice<bool?>? _hibernate = HibernateChoices[0];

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
    private string _supportProvider = string.Empty;

    [ObservableProperty]
    private string _supportAppUrl = string.Empty;

    [ObservableProperty]
    private string _supportUrl = string.Empty;

    /// <summary>Problème de l'adresse du support, ou null.</summary>
    [ObservableProperty]
    private string? _supportUrlProblem;

    public SettingPathViewModel OemLogo { get; }

    // ----- Ensemble de la page -----

    /// <summary>Paramètres en erreur, qui bloqueraient la construction, ou null.</summary>
    public string? ProblemsText
    {
        get
        {
            var labels = _fieldPaths.Keys.Where(f => f.HasError).Select(f => f.Label)
                .Concat(Inputs.Where(i => i.HasError).Select(i => i.Label))
                .Concat(ComputerNameIssue is { Severity: IssueSeverity.Error } && HasAnswerFile ? ["Nom de l'ordinateur"] : [])
                .ToList();
            return labels.Count == 0 ? null : $"À corriger : {string.Join(" ; ", labels)}";
        }
    }

    /// <summary>Contrôles et lecture des éditions en cours, ou terminés.</summary>
    internal Task Checks => Task.WhenAll(Inputs.Select(i => i.Completion).Append(_readingEditions.Completion));

    /// <summary>Pause avant de contrôler une saisie : les fichiers ne sont pas relus à chaque touche.</summary>
    internal TimeSpan CheckDelay { get; set; } = TimeSpan.FromMilliseconds(400);

    /// <summary>Les fichiers, l'édition visée ou le fichier de réponses ont pu changer depuis la dernière visite.</summary>
    public override Task OnActivatedAsync()
    {
        _isActive = true;
        LoadComputer();
        Validate();
        StartChecks();
        ReadEditions();
        return Checks;
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        _readingEditions.Cancel();
        foreach (var input in Inputs)
        {
            input.StopCheck();
        }
    }

    /// <summary>Relit le preset (chargement, nouveau preset).</summary>
    public void Reload()
    {
        var settings = Settings;
        Edition.Load(settings.Edition);
        ProductKey.Load(settings.ProductKey);
        AllIntl.Load(settings.AllIntl);
        UILanguage.Load(settings.UILanguage);
        UserLocale.Load(settings.UserLocale);
        SystemLocale.Load(settings.SystemLocale);
        InputLocale.Load(settings.InputLocale);
        TimeZone.Load(settings.TimeZone);
        DefaultAppAssociations.Load(settings.DefaultAppAssociations);
        StartLayout.Load(settings.StartLayout);
        foreach (var folder in StartFolders)
        {
            folder.Refresh();
        }

        LoadComputer();
        Loading(() =>
        {
            LoadOem(settings.Oem);
            LoadPower(Session.Preset.Additions.Power);
        });
        RefreshEditionChoices();
        Validate();
        StartChecks();
    }

    [RelayCommand]
    private void GoToAnswerFile() => _messenger.Send(new NavigateToPageNamedRequest("UnattendViewModel"));

    /// <summary>Active le fichier de réponses, qui porte le nom de l'ordinateur et le propriétaire.</summary>
    [RelayCommand]
    private void EnableAnswerFile()
    {
        Session.Preset.Unattend.Enabled = true;
        AfterEdit();
    }

    // ----- Éditions possibles -----

    /// <summary>Demande à DISM les éditions vers lesquelles l'image montée peut être convertie.</summary>
    private void ReadEditions()
    {
        _targetEditions = null;
        if (_isActive && Session.IsMounted)
        {
            _ = _readingEditions.Start(ReadEditionsAsync);
        }
        else
        {
            _readingEditions.Cancel();
            RefreshEditionChoices();
        }
    }

    private async Task ReadEditionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var targets = await _editions.ReadTargetsAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _targetEditions = targets;
            RefreshEditionChoices();
            Validate();
        }
        catch (Exception ex) when (ex is DismException or IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            // Sans la réponse de DISM, la liste reste celle du catalogue.
            RefreshEditionChoices();
        }
    }

    private void RefreshEditionChoices()
    {
        var target = TargetEdition.Of(Session);
        Edition.SetChoices(_targetEditions is { } targets
            ? [.. targets.Select(t => new InternationalChoice(t, EditionChoices.DescribeEdition(t) ?? string.Empty))]
            : EditionChoices.Editions(target?.IsServer));
        ProductKey.SetChoices(EditionChoices.Keys(target?.IsServer, Clean(Edition.Value) ?? target?.EditionId, target?.Build));
        OnPropertyChanged(nameof(CurrentEdition));
    }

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

    private IEnumerable<CheckedInput> Inputs => [DefaultAppAssociations, StartLayout, PowerPlanFile, OemLogo];

    private SystemSettingsOptions Settings => Session.Preset.Settings;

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

        // La langue installée, la build (menu Démarrer) et les éditions possibles dépendent de l'édition visée.
        OnPropertyChanged(nameof(LanguagesText));
        ReadEditions();
        RefreshEditionChoices();
        Validate();
        StartChecks();
    }

    private void AfterEdit()
    {
        Session.MarkDirty();
        Validate();
    }

    /// <summary>Recalcule les messages de tous les champs d'après la validation du preset.</summary>
    private void Validate()
    {
        var issues = _validator.Validate(Prefix).Concat(_validator.Validate(PowerPrefix)).ToLookup(i => i.Path!, StringComparer.Ordinal);
        foreach (var (field, path) in _fieldPaths)
        {
            field.Messages = [.. issues[path], .. OwnIssues(field, issues[path].Any())];
        }

        foreach (var (input, path) in _inputPaths)
        {
            input.SetPresetIssues([.. issues[path]]);
        }

        ComputerNameIssue = _validator.Validate(UnattendPrefix).OrderByDescending(i => i.Severity).FirstOrDefault();
        SupportUrlProblem = issues[Prefix + "oem.supportUrl"].FirstOrDefault()?.Message;
        OnPropertyChanged(nameof(HasAnswerFile));
        OnPropertyChanged(nameof(NeedsAnswerFile));
        OnPropertyChanged(nameof(IsOverridden));
        OnPropertyChanged(nameof(ProblemsText));
    }

    /// <summary>Remarques qui dépendent de l'image, et formes que le preset ne sait pas garder.</summary>
    private IEnumerable<ValidationIssue> OwnIssues(ChoiceFieldViewModel field, bool isReported)
    {
        var value = Clean(field.Value);
        if (value is null)
        {
            return [];
        }

        if (field == AllIntl || field == UILanguage)
        {
            return _inspector.CheckInstalledLanguage(value);
        }

        if (field == ProductKey && !isReported && UnattendValidation.CheckProductKey(value) is not null)
        {
            return [Issue(IssueSeverity.Error, "Forme attendue : XXXXX-XXXXX-XXXXX-XXXXX-XXXXX.")];
        }

        if (field == Edition && !isReported && !value.All(char.IsAsciiLetterOrDigit))
        {
            return [Issue(IssueSeverity.Error, "Identifiant attendu, par exemple Professional.")];
        }

        if (field == Edition && _targetEditions is { } targets
            && !targets.Append(TargetEdition.Of(Session)?.EditionId).Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            return [Issue(IssueSeverity.Warning, "DISM ne propose pas cette édition pour l'image montée.")];
        }

        return _fieldPaths[field].StartsWith(PowerPrefix, StringComparison.Ordinal) && ParseMinutes(value) is null
            ? [Issue(IssueSeverity.Error, "Nombre de minutes attendu.")]
            : [];
    }

    private static ValidationIssue Issue(IssueSeverity severity, string message) => new(severity, string.Empty, message);

    // ----- Écriture du preset -----

    private ChoiceFieldViewModel Field(
        string label,
        string? hint,
        IReadOnlyList<InternationalChoice> choices,
        Action<SystemSettingsOptions, string?> write,
        Func<string, string?> describe,
        Func<string, InternationalChoice?>? suggest = null) =>
        new(label, hint, choices, value =>
        {
            write(Settings, value);
            AfterEdit();
        }, describe, suggest);

    /// <summary>Une saisie qui n'est pas un nombre de minutes n'est pas écrite : le preset n'a pas de forme pour elle.</summary>
    private ChoiceFieldViewModel Duration(string label, Action<PowerOptions, int?> write) =>
        new(label, "Minutes ; 0 : jamais ; vide : inchangé", DurationChoices, value => WritePower(p => write(p, ParseMinutes(value))), DescribeMinutes);

    private SettingPathViewModel Input(
        string label,
        string example,
        string? filter,
        Action<string?> write,
        Func<string, CancellationToken, Task<SettingCheck>> check) =>
        new(this, label, example, filter, _dialogs, _paths, write, check);

    partial void OnNameModeChanged(ComputerNameMode value) => WriteUnattend(u => u.ComputerNameMode = value);

    partial void OnComputerNameChanged(string value) => WriteUnattend(u => u.ComputerName = Clean(value));

    partial void OnOwnerChanged(string value) => WriteUnattend(u => u.RegisteredOwner = Clean(value));

    partial void OnOrganizationChanged(string value) => WriteUnattend(u => u.RegisteredOrganization = Clean(value));

    private void WriteUnattend(Action<UnattendOptions> write)
    {
        if (!_isLoading)
        {
            write(Session.Preset.Unattend);
            AfterEdit();
        }
    }

    partial void OnPowerPlanChanged(PowerPlanKind value) => WritePower(p => p.Plan = value);

    partial void OnHibernateChanged(Choice<bool?>? value) => WritePower(p => p.Hibernate = value?.Value);

    private void WritePower(Action<PowerOptions> write)
    {
        if (_isLoading)
        {
            return;
        }

        write(Session.Preset.Additions.Power ??= new PowerOptions());
        AfterEdit();
    }

    partial void OnManufacturerChanged(string value) => WriteOem(o => o.Manufacturer = Clean(value));

    partial void OnModelChanged(string value) => WriteOem(o => o.Model = Clean(value));

    partial void OnSupportPhoneChanged(string value) => WriteOem(o => o.SupportPhone = Clean(value));

    partial void OnSupportHoursChanged(string value) => WriteOem(o => o.SupportHours = Clean(value));

    partial void OnSupportProviderChanged(string value) => WriteOem(o => o.SupportProvider = Clean(value));

    partial void OnSupportAppUrlChanged(string value) => WriteOem(o => o.SupportAppUrl = Clean(value));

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
        var isEmpty = new[] { oem.Manufacturer, oem.Model, oem.SupportPhone, oem.SupportHours, oem.SupportUrl, oem.SupportProvider, oem.SupportAppUrl, oem.LogoPath }.All(string.IsNullOrWhiteSpace);
        Settings.Oem = isEmpty ? null : oem;
        AfterEdit();
    }

    // ----- Lecture du preset -----

    private void LoadComputer() => Loading(() =>
    {
        var unattend = Session.Preset.Unattend;
        NameMode = unattend.ComputerNameMode;
        ComputerName = unattend.ComputerName ?? string.Empty;
        Owner = unattend.RegisteredOwner ?? string.Empty;
        Organization = unattend.RegisteredOrganization ?? string.Empty;
    });

    private void LoadPower(PowerOptions? power)
    {
        PowerPlan = power?.Plan ?? PowerPlanKind.Keep;
        PowerPlanFile.Load(power?.PlanFile);
        DisplayTimeoutAc.Load(Text(power?.DisplayTimeoutAc));
        DisplayTimeoutDc.Load(Text(power?.DisplayTimeoutDc));
        SleepTimeoutAc.Load(Text(power?.SleepTimeoutAc));
        SleepTimeoutDc.Load(Text(power?.SleepTimeoutDc));
        Hibernate = HibernateChoices.First(c => c.Value == power?.Hibernate);

        static string? Text(int? minutes) => minutes?.ToString(CultureInfo.InvariantCulture);
    }

    private void LoadOem(OemInformation? oem)
    {
        Manufacturer = oem?.Manufacturer ?? string.Empty;
        Model = oem?.Model ?? string.Empty;
        SupportPhone = oem?.SupportPhone ?? string.Empty;
        SupportHours = oem?.SupportHours ?? string.Empty;
        SupportProvider = oem?.SupportProvider ?? string.Empty;
        SupportAppUrl = oem?.SupportAppUrl ?? string.Empty;
        SupportUrl = oem?.SupportUrl ?? string.Empty;
        OemLogo.Load(oem?.LogoPath);
    }

    private void Loading(Action load)
    {
        _isLoading = true;
        try
        {
            load();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private static int? ParseMinutes(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) && minutes <= MaxMinutes ? minutes : null;

    private static string? DescribeMinutes(string text) => ParseMinutes(text) switch
    {
        null => null,
        0 => "Jamais",
        < 60 and var m => $"{m} min",
        var m => m % 60 == 0 ? $"{m / 60} h" : $"{m / 60} h {m % 60} min",
    };

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
