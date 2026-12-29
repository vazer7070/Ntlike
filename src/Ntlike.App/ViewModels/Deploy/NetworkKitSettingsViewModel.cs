using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Fichiers de démarrage que <c>bcdboot</c> écrit sur le disque.</summary>
public enum DiskLoader
{
    Old,
    IfTrusted,
    New,
}

/// <summary>Composant facultatif de WinPE connu de NTLike.</summary>
public sealed class NetworkKitComponent(string name, NetworkKitSettingsViewModel owner) : ObservableObject
{
    /// <summary>Nom du paquet de l'ADK.</summary>
    public string Name { get; } = name;

    /// <summary>Nom court.</summary>
    public string Label => Name["WinPE-".Length..];

    public bool IsSelected
    {
        get => owner.HasComponent(Name);
        set
        {
            if (value != IsSelected)
            {
                owner.SetComponent(Name, value);
                OnPropertyChanged();
            }
        }
    }

    internal void Refresh() => OnPropertyChanged(nameof(IsSelected));
}

/// <summary>Réglages du kit réseau : partage, image, disque, WinPE et déroulement.</summary>
public sealed partial class NetworkKitSettingsViewModel : WdsFormViewModel
{
    private static readonly string[] Known =
    [
        "WinPE-WMI", "WinPE-NetFx", "WinPE-Scripting", "WinPE-PowerShell", "WinPE-StorageWMI", "WinPE-DismCmdlets",
        "WinPE-SecureStartup", "WinPE-SecureBootCmdlets", "WinPE-PlatformId", "WinPE-HTA",
    ];

    private readonly IDialogService _dialogs;
    private readonly WdsNetworkKitPlans _plans;

    public NetworkKitSettingsViewModel(ProjectSession session, IDialogService dialogs, WdsNetworkKitPlans plans, IEnumerable<ISecretProtector> protectors)
        : base(session)
    {
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        SharePath = Text("Partage", "sharePath", () => Kit.SharePath, v => Kit.SharePath = v ?? string.Empty, @"\\serveur\NTLikeDeploy$", BrowseShareCommand);
        ShareUser = Text("Compte", "shareUser", () => Kit.ShareUser, v => Kit.ShareUser = v, "Demandé au démarrage");
        SharePassword = new WdsSecretFieldViewModel("Mot de passe", protectors, () => Kit.SharePassword, v => Kit.SharePassword = v, OnChanged);
        ImageFileName = Text("Fichier", "imageFileName", () => Kit.ImageFileName, v => Kit.ImageFileName = v, @"Images\install.wim");
        ImageIndex = Number("Index", "imageIndex", () => Kit.ImageIndex, v => Kit.ImageIndex = v, 1);
        DiskId = Number("Numéro du disque", "diskId", () => Kit.DiskId, v => Kit.DiskId = v);
        TargetDisk = new TargetDiskViewModel(() => Kit.TargetDisk, DiskId, OnChanged);
        foreach (var (name, field) in TargetDisk.Fields)
        {
            Add("targetDisk." + name, field);
        }

        KeyboardLayout = Text("Clavier", "keyboardLayout", () => Kit.KeyboardLayout, v => Kit.KeyboardLayout = v);
        NetworkTimeoutSeconds = Number("Attente du réseau", "networkTimeoutSeconds", () => Kit.NetworkTimeoutSeconds, v => Kit.NetworkTimeoutSeconds = v);
        Components = Known.Select(c => new NetworkKitComponent(c, this)).ToList();
        OtherComponents = Text("Autres composants", "winPEOptionalComponents", ReadOthers, WriteOthers, "WinPE-WiFi-Package; WinPE-RNDIS");
        KeyboardLayout.PropertyChanged += (_, _) => OnPropertyChanged(nameof(KeyboardName));
        RefreshContext();
    }

    public IReadOnlyList<Choice<DiskLayoutKind>> DiskLayouts { get; } =
    [
        new(DiskLayoutKind.UefiGptWithRecovery, "UEFI (GPT), avec récupération"),
        new(DiskLayoutKind.UefiGpt, "UEFI (GPT)"),
        new(DiskLayoutKind.BiosMbrWithRecovery, "BIOS (MBR), avec récupération"),
        new(DiskLayoutKind.BiosMbr, "BIOS (MBR)"),
        new(DiskLayoutKind.None, "Aucune"),
    ];

    public IReadOnlyList<Choice<NetworkKitImageSource>> ImageSources { get; } =
    [
        new(NetworkKitImageSource.Auto, "Automatique", "ADK s'il est installé, sinon boot.wim de la source"),
        new(NetworkKitImageSource.Adk, "ADK"),
        new(NetworkKitImageSource.MediaBootImage, "boot.wim de la source"),
        new(NetworkKitImageSource.None, "Aucune"),
    ];

    public IReadOnlyList<InternationalChoice> Keyboards => InternationalChoices.Keyboards;

    // ----- Partage -----

    public TextFieldViewModel SharePath { get; }

    public TextFieldViewModel ShareUser { get; }

    public WdsSecretFieldViewModel SharePassword { get; }

    public bool EmbedSharePassword
    {
        get => Kit.EmbedSharePassword;
        set => Set(Kit.EmbedSharePassword, value, v => Kit.EmbedSharePassword = v);
    }

    public bool PublishToShare
    {
        get => Kit.PublishToShare;
        set => Set(Kit.PublishToShare, value, v => Kit.PublishToShare = v);
    }

    // ----- Image Windows -----

    public bool StageImage
    {
        get => Kit.StageImage;
        set => Set(Kit.StageImage, value, v => Kit.StageImage = v);
    }

    public TextFieldViewModel ImageFileName { get; }

    public TextFieldViewModel ImageIndex { get; }

    /// <summary>Nom de l'édition déployée, s'il est connu.</summary>
    public string? EditionName { get; private set; }

    // ----- Disque -----

    public DiskLayoutKind DiskLayout
    {
        get => Kit.DiskLayout;
        set => Set(Kit.DiskLayout, value, v => Kit.DiskLayout = v);
    }

    public bool AutoDetectFirmware
    {
        get => Kit.AutoDetectFirmware;
        set => Set(Kit.AutoDetectFirmware, value, v => Kit.AutoDetectFirmware = v);
    }

    public TextFieldViewModel DiskId { get; }

    /// <summary>Règle qui désigne le disque à effacer.</summary>
    public TargetDiskViewModel TargetDisk { get; }

    public bool ConfirmBeforeWipe
    {
        get => Kit.ConfirmBeforeWipe;
        set => Set(Kit.ConfirmBeforeWipe, value, v => Kit.ConfirmBeforeWipe = v);
    }

    public bool AutoReboot
    {
        get => Kit.AutoReboot;
        set => Set(Kit.AutoReboot, value, v => Kit.AutoReboot = v);
    }

    // ----- WinPE -----

    public NetworkKitImageSource KitImageSource
    {
        get => Kit.KitImageSource;
        set => Set(Kit.KitImageSource, value, v => Kit.KitImageSource = v);
    }

    public TextFieldViewModel KeyboardLayout { get; }

    /// <summary>Nom du clavier, ou null s'il est inconnu.</summary>
    public string? KeyboardName => string.IsNullOrWhiteSpace(Kit.KeyboardLayout)
        ? "Celui du fichier de réponses"
        : InternationalChoices.DescribeInputLocale(Kit.KeyboardLayout);

    public TextFieldViewModel NetworkTimeoutSeconds { get; }

    public IReadOnlyList<Choice<IsoBootCertificate>> KitLoaders { get; } =
    [
        new(IsoBootCertificate.Auto, "D'origine"),
        new(IsoBootCertificate.Pca2011, "2011"),
        new(IsoBootCertificate.UefiCa2023, "2023"),
        new(IsoBootCertificate.Both, "2023, et 2011 dans efi\\boot2011"),
    ];

    /// <summary>Chargeur UEFI du support et de l'ISO du kit.</summary>
    public IsoBootCertificate BootCertificate
    {
        get => Kit.BootCertificate;
        set => Set(Kit.BootCertificate, value, v => Kit.BootCertificate = v);
    }

    public IReadOnlyList<Choice<DiskLoader>> DiskLoaders { get; } =
    [
        new(DiskLoader.Old, "2011"),
        new(DiskLoader.IfTrusted, "2023 si le PC l'accepte"),
        new(DiskLoader.New, "2023"),
    ];

    /// <summary>Chargeur que le kit écrit sur le disque des PC.</summary>
    public DiskLoader BootFiles
    {
        get => !Kit.UseBootEx ? DiskLoader.Old : Kit.ForceBootEx ? DiskLoader.New : DiskLoader.IfTrusted;
        set => Set(BootFiles, value, v => (Kit.UseBootEx, Kit.ForceBootEx) = (v != DiskLoader.Old, v == DiskLoader.New));
    }

    public IReadOnlyList<NetworkKitComponent> Components { get; }

    /// <summary>Composants que NTLike ne connaît pas, séparés par « ; ».</summary>
    public TextFieldViewModel OtherComponents { get; }

    // ----- Pilotes -----

    public bool CollectHardware
    {
        get => Kit.CollectHardware;
        set => Set(Kit.CollectHardware, value, v => Kit.CollectHardware = v);
    }

    public bool DriversByModel
    {
        get => Kit.DriversByModel;
        set => Set(Kit.DriversByModel, value, v => Kit.DriversByModel = v);
    }

    private NetworkDeployOptions Kit => Session.Preset.Deployment.Network;

    public override void Reload()
    {
        base.Reload();
        SharePassword.Reload();
        TargetDisk.Reload();
        foreach (var component in Components)
        {
            component.Refresh();
        }

        RefreshContext();
    }

    /// <summary>Édition déployée, d'après le projet.</summary>
    public void RefreshContext()
    {
        EditionName = Kit.StageImage
            ? _plans.DescribeImage().Editions.FirstOrDefault(e => e.FinalIndex == Kit.ImageIndex)?.Name
            : null;
        OnPropertyChanged(nameof(EditionName));
    }

    internal bool HasComponent(string name) => Kit.WinPEOptionalComponents.Contains(name, StringComparer.OrdinalIgnoreCase);

    internal void SetComponent(string name, bool selected)
    {
        Kit.WinPEOptionalComponents.RemoveAll(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (selected)
        {
            Kit.WinPEOptionalComponents.Add(name);
        }

        OnChanged();
    }

    private string ReadOthers() => string.Join("; ", Kit.WinPEOptionalComponents.Where(c => !Known.Contains(c, StringComparer.OrdinalIgnoreCase)));

    private void WriteOthers(string? text)
    {
        Kit.WinPEOptionalComponents.RemoveAll(c => !Known.Contains(c, StringComparer.OrdinalIgnoreCase));
        foreach (var name in StringListEditorViewModel.SplitLines(text))
        {
            if (!HasComponent(name))
            {
                Kit.WinPEOptionalComponents.Add(name);
            }
        }

        foreach (var component in Components)
        {
            component.Refresh();
        }
    }

    [RelayCommand]
    private void BrowseShare()
    {
        if (_dialogs.OpenFolder("Partage du kit réseau") is { Length: > 0 } folder)
        {
            SharePath.Text = folder;
        }
    }
}
