using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Images à importer dans WDS et façon de le faire.</summary>
public sealed partial class WdsImportViewModel : WdsFormViewModel
{
    private readonly IDialogService _dialogs;
    private readonly WdsNetworkKitPlans _plans;
    private bool _isChangingGroups;

    public WdsImportViewModel(ProjectSession session, IDialogService dialogs, WdsNetworkKitPlans plans)
        : base(session, "enabled", "importInstallImage", "attachUnattend", "attachUnattendSecrets", "importBootImage", "runImport", "useRemoting", "includeBiosClients")
    {
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        ImageGroup = Text("Groupe", "imageGroup", () => Wds.ImageGroup, v => Wds.ImageGroup = v ?? string.Empty);
        ImageGroup.PropertyChanged += (_, _) => OnPropertyChanged(nameof(GroupText));
        InstallImageName = Text("Nom", "installImageName", () => Wds.InstallImageName, v => Wds.InstallImageName = v);
        InstallImageDescription = Text("Description", "installImageDescription", () => Wds.InstallImageDescription, v => Wds.InstallImageDescription = v);
        InstallImageIndex = OptionalNumber("Édition", "installImageIndex", () => Wds.InstallImageIndex, v => Wds.InstallImageIndex = v, "Première traitée");
        BootImagePath = Text("Fichier", "bootImagePath", () => Wds.BootImagePath, v => Wds.BootImagePath = v is null ? null : IntegrationPaths.Clean(v), "WinPE du kit réseau", BrowseBootImageCommand);
        BootImageName = Text("Nom", "bootImageName", () => Wds.BootImageName, v => Wds.BootImageName = v, "NTLike WinPE (x64)");
        StagingPath = Text("Dossier de transit", "stagingPath", () => Wds.StagingPath, v => Wds.StagingPath = v ?? string.Empty, @"C:\NTLikeStaging");
        RefreshContext();
    }

    public bool ImportInstallImage
    {
        get => Wds.ImportInstallImage;
        set => Set(Wds.ImportInstallImage, value, v => Wds.ImportInstallImage = v);
    }

    public TextFieldViewModel ImageGroup { get; }

    /// <summary>
    /// Texte du groupe pour la liste modifiable : elle le vide elle-même quand ses propositions changent, ce qui n'est pas une
    /// saisie.
    /// </summary>
    public string GroupText
    {
        get => ImageGroup.Text;
        set
        {
            if (!_isChangingGroups)
            {
                ImageGroup.Text = value;
            }
        }
    }

    /// <summary>Groupes lus sur le serveur.</summary>
    public IReadOnlyList<string> Groups { get; private set; } = [];

    public TextFieldViewModel InstallImageName { get; }

    public TextFieldViewModel InstallImageDescription { get; }

    public TextFieldViewModel InstallImageIndex { get; }

    /// <summary>Nom de l'édition importée, s'il est connu.</summary>
    public string? EditionName { get; private set; }

    public bool AttachUnattend
    {
        get => Wds.AttachUnattend;
        set => Set(Wds.AttachUnattend, value, v => Wds.AttachUnattend = v);
    }

    public bool AttachUnattendSecrets
    {
        get => Wds.AttachUnattendSecrets;
        set => Set(Wds.AttachUnattendSecrets, value, v => Wds.AttachUnattendSecrets = v);
    }

    public bool ImportBootImage
    {
        get => Wds.ImportBootImage;
        set => Set(Wds.ImportBootImage, value, v => Wds.ImportBootImage = v);
    }

    public TextFieldViewModel BootImagePath { get; }

    public TextFieldViewModel BootImageName { get; }

    public bool IncludeBiosClients
    {
        get => Wds.IncludeBiosClients;
        set => Set(Wds.IncludeBiosClients, value, v => Wds.IncludeBiosClients = v);
    }

    public bool UseRemoting
    {
        get => Wds.UseRemoting;
        set => Set(Wds.UseRemoting, value, v => Wds.UseRemoting = v);
    }

    public TextFieldViewModel StagingPath { get; }

    public bool RunImport
    {
        get => Wds.RunImport;
        set => Set(Wds.RunImport, value, v => Wds.RunImport = v);
    }

    private WdsOptions Wds => Session.Preset.Deployment.Wds;

    public override void Reload()
    {
        base.Reload();
        RefreshContext();
    }

    /// <summary>Valeurs par défaut et édition, d'après le projet.</summary>
    public void RefreshContext()
    {
        InstallImageName.Placeholder = Session.Preset.Name;
        InstallImageDescription.Placeholder = $"Image NTLike ({Session.Preset.Name})";
        var image = _plans.DescribeImage();
        var index = Wds.InstallImageIndex
            ?? Session.SelectedIndexes.Order().Select(image.FinalIndexOf).FirstOrDefault(i => i is not null);
        EditionName = image.Editions.FirstOrDefault(e => e.FinalIndex == index)?.Name;
        OnPropertyChanged(nameof(EditionName));
    }

    /// <summary>Remplace les groupes proposés.</summary>
    internal void SetGroups(IReadOnlyList<string> groups)
    {
        _isChangingGroups = true;
        Groups = groups;
        OnPropertyChanged(nameof(Groups));
        _isChangingGroups = false;
        OnPropertyChanged(nameof(GroupText));
    }

    [RelayCommand]
    private void BrowseBootImage()
    {
        if (_dialogs.OpenFile("Image de démarrage", "Image WIM (*.wim)|*.wim") is { Length: > 0 } file)
        {
            BootImagePath.Text = IntegrationPaths.FromSession(Session).MakePortable(file);
        }
    }
}
