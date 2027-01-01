using Ntlike.App.Services.Deploy;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Pages « WDS » et « Kit réseau » : serveur lu, réglages complets, puis réglages en erreur.</summary>
internal sealed class WdsScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(WdsViewModel), typeof(NetworkKitViewModel)];

    public IEnumerable<GuiScenario> Scenarios =>
    [
        new("wds", static (host, dism) =>
        {
            var preset = CreatePreset();
            host.Session.LoadPreset(preset, @"C:\NTLike\postes-atelier.ntlike.json");
            SampleImage.Mount(host, dism);
            AddShare(host, WdsNetworkKitPlansFolder(host));
            var page = host.Main.Pages.OfType<WdsViewModel>().Single();
            page.Server.Show(CreateStatus());
            page.Server.SelectedInstall = page.Server.InstallImages[0];
            page.Server.SelectedBoot = page.Server.BootImages[0];
            page.Scripts.ImageFile.Text = @"D:\Images\poste.wim";
        }),
        new("wds-erreurs", static (host, dism) =>
        {
            var preset = new Preset { Name = "Postes d'atelier" };
            var wds = preset.Deployment.Wds;
            (wds.Enabled, wds.ImageGroup, wds.InstallImageIndex, wds.ConfigureClientUnattend) = (true, "Groupe/interdit", 0, true);
            (wds.AllowHandsFreeOverride, wds.BootImagePath, wds.StagingPath) = (true, "boot.iso", "transit");
            var kit = preset.Deployment.Network;
            (kit.Enabled, kit.SharePath, kit.EmbedSharePassword, kit.ConfirmBeforeWipe) = (true, "partage", true, false);
            (kit.ImageIndex, kit.DiskId, kit.KeyboardLayout, kit.ImageFileName) = (0, -1, "clavier", @"..\install.wim");
            host.Session.LoadPreset(preset, null);
            SampleImage.Mount(host, dism);
            var page = host.Main.Pages.OfType<WdsViewModel>().Single();
            page.Server.Show(new WdsServerStatus { Computer = "SRV-WDS", System = "Windows Server 2025 Standard", Build = "26100.32700" });
            (page.Server.MulticastTime, page.Server.Output) = ("demain", "Erreur : le serveur n'est pas initialisé.\r\nCode 0xC1030104");
        }),
    ];

    private static string WdsNetworkKitPlansFolder(TestHost host) => host.Get<WdsNetworkKitPlans>().KitShareDirectory;

    private static void AddShare(TestHost host, string share)
    {
        var files = (FakeFileSystem)host.Get<IFileSystem>();
        foreach (var name in new[] { @"Common\vmd\iaStorVD.inf", @"OptiPlex 7090\net\e1d.inf", @"OptiPlex 7090\audio\hda.inf", @"HP EliteBook 840 14 inch G9 Notebook PC\wifi\netwtw.inf" })
        {
            files.AddFile($@"{share}\Drivers\{name}");
        }

        new NetworkKitShare(files, share).WriteMenu(
        [
            new("Poste de l'atelier", @"Images\atelier.wim", 1, @"Unattend\atelier.xml"),
            new("Windows Server 2025", @"Images\serveur.wim", 4, string.Empty),
        ]);
    }

    private static WdsServerStatus CreateStatus() => new()
    {
        Computer = "SRV-WDS",
        System = "Windows Server 2022 Standard",
        Build = "20348.4529",
        Installed = true,
        Service = "Running",
        StartType = "Automatic",
        RootFolder = @"D:\RemoteInstall",
        ModuleAvailable = true,
        HasDhcpServer = true,
        ListensOnDhcpPort = true,
        Groups = ["Postes de travail", "Serveurs"],
        InstallImages =
        [
            new("Postes de travail", "Windows 11 Entreprise 24H2", "install.wim", null, "10.0.26100.1742", true),
            new("Postes de travail", "Windows 11 Professionnel 24H2 pour les postes de l'atelier de production", "install-(2).wim", null, "10.0.26100.1742", false),
            new("Serveurs", "Windows Server 2025 Standard", "srv2025.wim", null, "10.0.26100.1742", true),
        ],
        BootImages =
        [
            new(null, "NTLike WinPE (x64)", "boot.wim", "x64", "10.0.26100.1", true),
            new(null, "NTLike WinPE (arm64)", "boot.wim", "arm64", "10.0.26100.1", false),
        ],
    };

    private static Preset CreatePreset()
    {
        var preset = new Preset { Name = "Postes d'atelier" };
        var wds = preset.Deployment.Wds;
        (wds.Enabled, wds.Server, wds.UseRemoting, wds.ImageGroup) = (true, "srv-wds.contoso.fr", true, "Postes de travail");
        (wds.InstallImageName, wds.InstallImageIndex, wds.AttachUnattend) = ("Windows 11 Entreprise 24H2", 1, true);
        (wds.ConfigureClientUnattend, wds.ClientDomain, wds.ClientUsername, wds.ClientPassword) = (true, "CONTOSO", "wds-client", SecretValue.PromptAtBuild());
        var kit = preset.Deployment.Network;
        (kit.Enabled, kit.SharePath, kit.ShareUser, kit.SharePassword) = (true, @"\\srv-wds\NTLikeDeploy$", @"CONTOSO\deploiement", SecretValue.PromptAtBuild());
        (kit.ImageFileName, kit.PublishToShare) = (@"Images\atelier.wim", true);
        kit.WinPEOptionalComponents.Add("WinPE-RNDIS");
        kit.TargetDisk = new() { Choice = TargetDiskChoice.NvmeThenSsd, Models = ["Samsung*", "Micron*"], MinSizeGb = 200, UsedDisk = UsedDiskAction.Ask };
        return preset;
    }
}
