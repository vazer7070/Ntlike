using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Registration;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Onglet « Abonnement », chez chaque éditeur.</summary>
internal sealed class LinuxSubscriptionScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxRepositoriesViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        Create("abonnement-ubuntu", "ubuntu", LinuxFamily.Debian, "24.04.4", static o =>
        {
            o.Key = SecretValue.PromptAtBuild();
            o.Enable.AddRange(["esm-infra", "livepatch"]);
        }),
        Create("abonnement-redhat", "rhel", LinuxFamily.RedHat, "10.1", static o =>
        {
            o.Key = SecretValue.FromPlain("parc-postes");
            o.Server = "satellite.exemple.fr";
            o.Enable.Add("codeready-builder-for-rhel-10-x86_64-rpms");
        }),
        Create("abonnement-suse", "sles", LinuxFamily.Suse, "15.7", static o =>
        {
            o.Key = SecretValue.FromEnvironment("CODE_SUSE");
            o.Email = "linux@exemple.fr";
            o.Enable.Add("PackageHub");
            o.Disable.Add("PackageHub");
        }),
        Create("abonnement-debian", "debian", LinuxFamily.Debian, "13", static o => o.Key = SecretValue.PromptAtBuild()),
    ];

    private static GuiScenario Create(string name, string distribution, LinuxFamily family, string version, Action<LinuxRegistrationOptions> configure) => new(name, (host, _) =>
    {
        var preset = new Preset { Name = "Postes", System = PresetSystem.Linux };
        configure(preset.Linux.Registration);
        host.Session.LoadPreset(preset, null);
        host.Session.LinuxImage = LinuxSamples.UbuntuDesktop() with { Distribution = distribution, Family = family, Version = version, Name = distribution };
        host.Session.SourcePath = @"D:\ISO\image.iso";
        host.Main.Pages.OfType<LinuxRepositoriesViewModel>().Single().SelectedTab = 4;
    })
    {
        Services = static services => services.AddSingleton<ILinuxRootReader>(new FakeLinuxRootReader(_ => LinuxRootSamples.UbuntuDesktop())),
    };
}

/// <summary>Recherche dans les dépôts et noms introuvables, sur « Paquets » et « Logiciels ».</summary>
internal sealed class LinuxPackageSearchScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(LinuxPackagesViewModel), typeof(LinuxSoftwareViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        Create("recherche-ouverte", isOpen: true, _ => { }),
        Create("recherche-noms", isOpen: false, _ => { }),
        Create("recherche-lecture", isOpen: true, static host => host.Repositories.Gate = Task.Delay(Timeout.Infinite)) with { StaysBusy = true },
        Create("recherche-echec", isOpen: true, static host => host.Repositories.Failure = "E: Failed to fetch http://archive.ubuntu.com/ubuntu/dists/noble/InRelease  Temporary failure resolving 'archive.ubuntu.com'") with { LogsErrors = true },
    ];

    private static GuiScenario Create(string name, bool isOpen, Action<TestHost> configure) => new(name, (host, _) =>
    {
        configure(host);
        for (var i = 1; i <= 400; i++)
        {
            host.Repositories.Packages.Add($"libexemple-{i:000}\t{i % 7}.{i % 13}-1build{i % 3}\tuniverse/libs\t{i * 91_237L}\texemple de bibliothèque partagée, partie {i} d'un ensemble de quatre cents paquets");
        }

        var preset = new Preset { Name = "Postes", System = PresetSystem.Linux };
        preset.Linux.Packages.Install.AddRange(["htop", "libreofice-writer", "nginx=1.28.*", "agent-interne-de-supervision"]);
        preset.Linux.Software.Items.AddRange(
        [
            new LinuxSoftwareItem { Name = "Lecteur vidéo", Kind = LinuxSoftwareKind.Package, Source = "vlcc" },
            new LinuxSoftwareItem { Name = "htop", Kind = LinuxSoftwareKind.Package, Source = "htop" },
        ]);
        host.Session.LoadPreset(preset, null);
        host.Session.LinuxImage = LinuxSamples.UbuntuDesktop();
        host.Session.SourcePath = @"D:\ISO\ubuntu-24.04.5-desktop-amd64.iso";
        var packages = host.Main.Pages.OfType<LinuxPackagesViewModel>().Single();
        packages.SelectedTab = 3;
        var software = host.Main.Pages.OfType<LinuxSoftwareViewModel>().Single();
        software.Origin = LinuxSoftwareOrigin.Package;
        software.List.Selected = software.List.Items[0];
        packages.Additions.Names.SearchCommand.Execute(null);
        software.SearchPackagesCommand.Execute(null);
        if (isOpen)
        {
            packages.Additions.Search.Rows.CollectionChanged += (_, _) =>
            {
                foreach (var row in packages.Additions.Search.Rows.Skip(1).Take(2))
                {
                    row.IsChecked = true;
                }
            };
        }
        else
        {
            packages.Additions.Search.Source.Changed += (_, _) =>
            {
                packages.Additions.Search.IsOpen = false;
                software.Search.IsOpen = false;
            };
        }
    })
    {
        Services = static services => services.AddSingleton<ILinuxRootReader>(new FakeLinuxRootReader(_ => LinuxRootSamples.UbuntuDesktop())),
    };
}
