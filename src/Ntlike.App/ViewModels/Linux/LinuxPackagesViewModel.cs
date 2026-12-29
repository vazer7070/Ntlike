using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Packages;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Paquets, snaps et applications Flatpak retirés et ajoutés (<c>linux.packages</c>, <c>linux.snaps</c>, <c>linux.flatpaks</c>).</summary>
public sealed partial class LinuxPackagesViewModel : PageViewModel
{
    private readonly LinuxPackageChoices _choices;

    /// <summary>Onglet : 0 paquets, 1 groupes, 2 noms et motifs, 3 ajouts, 4 snaps, 5 Flatpak.</summary>
    [ObservableProperty]
    private int _selectedTab;

    public LinuxPackagesViewModel(LinuxPackageChoices choices, LinuxContents contents, AdditionServices services, LinuxSectionChecker checker, LinuxAvailablePackages available)
        : base(services.Session)
    {
        _choices = choices ?? throw new ArgumentNullException(nameof(choices));
        Contents = contents ?? throw new ArgumentNullException(nameof(contents));
        Installed = new LinuxInstalledViewModel(choices);
        Groups = new LinuxRemovalGroupsViewModel(choices);
        Lists = new LinuxPackageListsViewModel(choices);
        Additions = new LinuxPackageAdditionsViewModel(choices, services, checker, available);
        Snaps = new LinuxSnapsViewModel(choices, services);
        Flatpaks = new LinuxFlatpaksViewModel(choices, services);
        contents.PropertyChanged += (_, _) => OnPropertyChanged(nameof(HasSeveralTargets));
    }

    public override string Title => "Paquets";

    public override string Glyph => "\uEA86";

    public override NavGroup Group => NavGroup.Remove;

    public override int Order => 10;

    public override PageSystems Systems => PageSystems.Linux;

    public override bool ShowItem(string path, string text)
    {
        switch (path)
        {
            case "linux.packages.removeGroups":
                (SelectedTab, Groups.Filter, Groups.SearchText) = (1, LinuxGroupFilter.All, text);
                return true;
            case "linux.packages.installGroups":
                (SelectedTab, Additions.SearchText) = (3, text);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Systèmes de l'image.</summary>
    public LinuxContents Contents { get; }

    public bool HasSeveralTargets => Contents.Targets.Count > 1;

    public LinuxInstalledViewModel Installed { get; }

    public LinuxRemovalGroupsViewModel Groups { get; }

    public LinuxPackageListsViewModel Lists { get; }

    public LinuxPackageAdditionsViewModel Additions { get; }

    public LinuxSnapsViewModel Snaps { get; }

    public LinuxFlatpaksViewModel Flatpaks { get; }

    /// <summary>Fin des lectures et des calculs en cours.</summary>
    internal Task Completion => Task.WhenAll(_choices.Completion, Installed.Completion, Groups.Completion, Additions.Names.Checking);

    public override Task OnActivatedAsync() => Task.WhenAll(_choices.ActivateAsync(), Additions.Names.ActivateAsync());

    public override void OnDeactivated()
    {
        _choices.Deactivate();
        Additions.Names.Deactivate();
    }
}
