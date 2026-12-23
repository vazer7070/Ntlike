using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Onglet « Système » : écrans du premier démarrage, réglages de Windows et généralisation par Sysprep.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Unattend.WindowsSectionView</c>.</remarks>
public sealed class WindowsSectionViewModel : SectionViewModel
{
    public WindowsSectionViewModel(ProjectSession session, SecretStore secrets, Action changed)
        : base(session, secrets, changed)
    {
        Owner = Text("unattend.registeredOwner", "Propriétaire", () => Options.RegisteredOwner, v => Options.RegisteredOwner = v);
        Organization = Text("unattend.registeredOrganization", "Organisation", () => Options.RegisteredOrganization, v => Options.RegisteredOrganization = v);
        LocalAccountScreenIssue = Slot("unattend.hideLocalAccountScreen");
        NetworkIssue = Slot("unattend.bypassNetworkRequirement");
        RemoteDesktopIssue = Slot("unattend.enableRemoteDesktop", "unattend.remoteDesktopRequireNla");
        UacIssue = Slot("unattend.disableUac");
        SysprepIssue = Slot("unattend.copyProfile", "unattend.persistAllDeviceInstalls", "unattend.doNotCleanUpNonPresentDevices", "unattend.skipRearm");
        ProtectionIssue = Slot("unattend.protectYourPc");
    }

    public bool HideEulaPage
    {
        get => Options.HideEulaPage;
        set => Write(Options.HideEulaPage, value, v => Options.HideEulaPage = v);
    }

    public bool HideOemRegistration
    {
        get => Options.HideOemRegistration;
        set => Write(Options.HideOemRegistration, value, v => Options.HideOemRegistration = v);
    }

    public bool HideOnlineAccountScreens
    {
        get => Options.HideOnlineAccountScreens;
        set => Write(Options.HideOnlineAccountScreens, value, v => Options.HideOnlineAccountScreens = v);
    }

    /// <summary>Page de connexion à un réseau ; tant que rien n'est choisi, elle est passée dès qu'un compte est fourni.</summary>
    public bool HideWirelessSetup
    {
        get => Options.HideWirelessSetup ?? UnattendAccounts.AreProvided(Options, Domain, TargetEdition.Of(Session)?.IsServer == true);
        set => Write<bool?>(HideWirelessSetup, value, v => Options.HideWirelessSetup = v);
    }

    /// <summary>À appeler quand les comptes ou l'édition visée ont pu changer.</summary>
    public void RefreshNetworkPage() => OnPropertyChanged(nameof(HideWirelessSetup));

    public bool HideLocalAccountScreen
    {
        get => Options.HideLocalAccountScreen;
        set => Write(Options.HideLocalAccountScreen, value, v => Options.HideLocalAccountScreen = v);
    }

    public IssueSlot LocalAccountScreenIssue { get; }

    public bool BypassNetworkRequirement
    {
        get => Options.BypassNetworkRequirement;
        set => Write(Options.BypassNetworkRequirement, value, v => Options.BypassNetworkRequirement = v);
    }

    public IssueSlot NetworkIssue { get; }

    public IReadOnlyList<Choice<ProtectYourPcLevel>> ProtectionLevels => UnattendText.ProtectionLevels;

    public ProtectYourPcLevel ProtectYourPc
    {
        get => Options.ProtectYourPc;
        set => Write(Options.ProtectYourPc, value, v => Options.ProtectYourPc = v);
    }

    public IssueSlot ProtectionIssue { get; }

    public TextFieldViewModel Owner { get; }

    public TextFieldViewModel Organization { get; }

    public bool EnableRemoteDesktop
    {
        get => Options.EnableRemoteDesktop;
        set => Write(Options.EnableRemoteDesktop, value, v => Options.EnableRemoteDesktop = v);
    }

    public bool RemoteDesktopRequireNla
    {
        get => Options.RemoteDesktopRequireNla;
        set => Write(Options.RemoteDesktopRequireNla, value, v => Options.RemoteDesktopRequireNla = v);
    }

    public IssueSlot RemoteDesktopIssue { get; }

    public bool DisableUac
    {
        get => Options.DisableUac;
        set => Write(Options.DisableUac, value, v => Options.DisableUac = v);
    }

    public IssueSlot UacIssue { get; }

    public bool SkipAutoActivation
    {
        get => Options.SkipAutoActivation;
        set => Write(Options.SkipAutoActivation, value, v => Options.SkipAutoActivation = v);
    }

    public bool DisableCeip
    {
        get => Options.DisableCeip;
        set => Write(Options.DisableCeip, value, v => Options.DisableCeip = v);
    }

    public bool CopyProfile
    {
        get => Options.CopyProfile;
        set => Write(Options.CopyProfile, value, v => Options.CopyProfile = v);
    }

    public bool PersistAllDeviceInstalls
    {
        get => Options.PersistAllDeviceInstalls;
        set => Write(Options.PersistAllDeviceInstalls, value, v => Options.PersistAllDeviceInstalls = v);
    }

    public bool DoNotCleanUpNonPresentDevices
    {
        get => Options.DoNotCleanUpNonPresentDevices;
        set => Write(Options.DoNotCleanUpNonPresentDevices, value, v => Options.DoNotCleanUpNonPresentDevices = v);
    }

    public bool SkipRearm
    {
        get => Options.SkipRearm;
        set => Write(Options.SkipRearm, value, v => Options.SkipRearm = v);
    }

    public IssueSlot SysprepIssue { get; }
}
