using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Onglet « Général » : langue, édition, clé, nom de l'ordinateur et déroulement de l'installation.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Unattend.GeneralSectionView</c>.</remarks>
public sealed partial class GeneralSectionViewModel : SectionViewModel
{
    private const string ByIndex = "index";

    private const string ByName = "name";

    private readonly IDialogService _dialogs;

    /// <summary>Critère choisi dans la liste sans valeur encore saisie.</summary>
    private string? _pendingEdition;

    private IReadOnlyList<Choice<string>> _editions = [];

    public GeneralSectionViewModel(ProjectSession session, SecretStore secrets, IDialogService dialogs, Action changed)
        : base(session, secrets, changed)
    {
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        Languages =
        [
            new(Text("unattend.uiLanguage", "Langue d'affichage", () => Options.UILanguage, v => Options.UILanguage = v ?? string.Empty), InternationalChoices.DisplayLanguages, InternationalChoices.DescribeLocale),
            new(Text("unattend.inputLocale", "Clavier", () => Options.InputLocale, v => Options.InputLocale = v ?? string.Empty, "Plusieurs claviers : séparez-les par « ; »"), InternationalChoices.Keyboards, InternationalChoices.DescribeInputLocale),
            new(Text("unattend.userLocale", "Formats régionaux", () => Options.UserLocale, v => Options.UserLocale = v ?? string.Empty), InternationalChoices.Regions, InternationalChoices.DescribeLocale),
            new(Text("unattend.systemLocale", "Programmes non Unicode", () => Options.SystemLocale, v => Options.SystemLocale = v ?? string.Empty), InternationalChoices.Regions, InternationalChoices.DescribeLocale),
            new(Text("unattend.timeZone", "Fuseau horaire", () => Options.TimeZone, v => Options.TimeZone = v ?? string.Empty), InternationalChoices.TimeZones, InternationalChoices.DescribeTimeZone, InternationalChoices.SuggestTimeZone),
        ];
        EditionIndex = Bind("unattend.editionIndex", new TextFieldViewModel("Index", () => Options.EditionIndex?.ToString(CultureInfo.InvariantCulture), SetEditionIndex, OnEdited));
        EditionName = Text("unattend.editionName", "Nom de l'édition", () => Options.EditionName, SetEditionName, "Nom dans install.wim");
        ProductKey = new(
            Text("unattend.productKey", "Clé de produit", () => Options.ProductKey, v => Options.ProductKey = v?.ToUpperInvariant()),
            UnattendText.ProductKeys,
            UnattendText.DescribeKey);
        CustomFile = Bind("unattend.customAnswerFile", new TextFieldViewModel("Fichier existant", () => Options.CustomAnswerFile, SetCustomFile, OnEdited)
        {
            Placeholder = "Aucun : créé à partir de cette page",
            ActionText = "Parcourir…",
            ActionCommand = new RelayCommand(BrowseCustomFile),
        });
        ComputerName = new ComputerNameViewModel(session, secrets, OnEdited);
        Drivers = new PathListEditorViewModel(() => Options.WinPEDriverPaths, OnEdited, dialogs, () => Paths.PresetDirectory)
        {
            Header = "Pilotes chargés par l'installation",
            AllowFiles = false,
            DialogTitle = "Dossier de pilotes",
            EmptyText = "Aucun dossier",
        };
        ArchitectureIssue = Slot("unattend.architecture");
        BypassHardwareIssue = Slot("unattend.bypassHardwareRequirements");
        OnReload(() =>
        {
            _pendingEdition = null;
            Drivers.Reload();
            RefreshEditions();
        });
        RefreshEditions();
    }

    /// <summary>Langue, clavier, formats, programmes non Unicode, fuseau horaire.</summary>
    public IReadOnlyList<SuggestedFieldViewModel> Languages { get; }

    /// <summary>« Automatique », les éditions de la source, puis la saisie d'un index ou d'un nom.</summary>
    public IReadOnlyList<Choice<string>> Editions => _editions;

    public string Edition
    {
        get
        {
            if (_pendingEdition is { } pending)
            {
                return pending;
            }

            if (Options.EditionIndex is { } index)
            {
                var key = KeyOf(index);
                return _editions.Any(e => e.Value == key) ? key : ByIndex;
            }

            return string.IsNullOrWhiteSpace(Options.EditionName) ? string.Empty : ByName;
        }

        set
        {
            // Une liste dont les éléments changent efface sa sélection : ce n'est pas un choix.
            if (value is null || value == Edition)
            {
                return;
            }

            _pendingEdition = null;
            switch (value)
            {
                case ByIndex or ByName:
                    _pendingEdition = value;
                    RefreshEditionFields();
                    return;

                case "":
                    SetEdition(null, null);
                    break;

                default:
                    SetEdition(int.Parse(value[1..], CultureInfo.InvariantCulture), null);
                    break;
            }
        }
    }

    public TextFieldViewModel EditionIndex { get; }

    public TextFieldViewModel EditionName { get; }

    public SuggestedFieldViewModel ProductKey { get; }

    public bool AutoProductKey
    {
        get => Options.AutoProductKey;
        set => Write(Options.AutoProductKey, value, v => Options.AutoProductKey = v);
    }

    public ComputerNameViewModel ComputerName { get; }

    public TextFieldViewModel CustomFile { get; }

    public IReadOnlyList<Choice<ImageArchitecture?>> Architectures => UnattendText.Architectures;

    public ImageArchitecture? Architecture
    {
        get => Options.Architecture is ImageArchitecture.Unknown ? null : Options.Architecture;
        set => Write(Options.Architecture, value, v => Options.Architecture = v);
    }

    public IssueSlot ArchitectureIssue { get; }

    public bool AcceptEula
    {
        get => Options.AcceptEula;
        set => Write(Options.AcceptEula, value, v => Options.AcceptEula = v);
    }

    public bool BypassHardwareRequirements
    {
        get => Options.BypassHardwareRequirements;
        set => Write(Options.BypassHardwareRequirements, value, v => Options.BypassHardwareRequirements = v);
    }

    public IssueSlot BypassHardwareIssue { get; }

    public bool DisableDynamicUpdate
    {
        get => Options.DisableDynamicUpdate;
        set => Write(Options.DisableDynamicUpdate, value, v => Options.DisableDynamicUpdate = v);
    }

    /// <summary>Dossiers de pilotes chargés pendant l'installation.</summary>
    public PathListEditorViewModel Drivers { get; }

    private IntegrationPaths Paths => IntegrationPaths.FromSession(Session);

    /// <summary>Éditions de la source changées.</summary>
    public void RefreshEditions()
    {
        _editions =
        [
            new(string.Empty, "Automatique"),
            .. Session.Editions.Select(e => new Choice<string>(KeyOf(e.Index), $"{e.Index.ToString(CultureInfo.InvariantCulture)}. {(string.IsNullOrWhiteSpace(e.Name) ? e.EditionId : e.Name.Trim())}")),
            new(ByIndex, "Par son index"),
            new(ByName, "Par son nom"),
        ];
        OnPropertyChanged(nameof(Editions));
        RefreshEditionFields();
    }

    private static string KeyOf(int index) => "#" + index.ToString(CultureInfo.InvariantCulture);

    private void RefreshEditionFields()
    {
        var edition = Edition;
        EditionIndex.IsVisible = edition == ByIndex;

        // Un preset écrit à la main peut contenir les deux critères : le second reste visible, avec sa remarque.
        EditionName.IsVisible = edition == ByName || !string.IsNullOrWhiteSpace(Options.EditionName);
        OnPropertyChanged(nameof(Edition));
    }

    private void SetEdition(int? index, string? name)
    {
        Options.EditionIndex = index;
        Options.EditionName = name;
        EditionIndex.Reload();
        EditionName.Reload();
        OnEdited();
        RefreshEditionFields();
    }

    private string? SetEditionIndex(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            _pendingEdition = ByIndex;
            Options.EditionIndex = null;
            return null;
        }

        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index < 1)
        {
            return "Nombre entier attendu, 1 au moins.";
        }

        // Le champ reste affiché même si l'index saisi est celui d'une édition de la liste.
        _pendingEdition = ByIndex;
        Options.EditionIndex = index;
        if (!string.IsNullOrWhiteSpace(Options.EditionName))
        {
            Options.EditionName = null;
            EditionName.Reload();
        }

        return null;
    }

    private void SetEditionName(string? name)
    {
        _pendingEdition = ByName;
        Options.EditionName = name;
        if (name is not null && Options.EditionIndex is not null)
        {
            // L'index l'emporterait sur le nom saisi.
            Options.EditionIndex = null;
            EditionIndex.Reload();
            EditionIndex.IsVisible = false;
            OnPropertyChanged(nameof(Edition));
        }
    }

    private string? SetCustomFile(string text)
    {
        var path = IntegrationPaths.Clean(text);
        Options.CustomAnswerFile = path.Length == 0 ? null : path;
        return null;
    }

    private void BrowseCustomFile()
    {
        var current = Paths.Resolve(Options.CustomAnswerFile);
        if (_dialogs.OpenFile("Fichier de réponses", UnattendText.XmlFilter, current is null ? Paths.PresetDirectory : WinPath.GetDirectoryName(current)) is { Length: > 0 } file)
        {
            CustomFile.Text = Paths.MakePortable(file);
        }
    }
}
