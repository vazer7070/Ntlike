using Ntlike.App.Services.Unattend;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Onglets de « Fichier de réponses » et modes de « Domaine ».</summary>
internal sealed class UnattendScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(UnattendViewModel), typeof(DomainViewModel)];

    public IEnumerable<GuiScenario> Scenarios =>
    [
        Tab("reponses-general", 0, DomainJoinMode.Unattend),
        Tab("reponses-disque", 1, DomainJoinMode.PostSetup),
        Tab("reponses-disque-regle", 1, DomainJoinMode.Unattend, static disk =>
        {
            disk.Layout = DiskLayoutChoice.UefiGptWithRecovery;
            disk.TargetDisk.Choice = TargetDiskChoice.Only;
            disk.TargetDisk.Models.Text = "Samsung*; Micron*";
            disk.TargetDisk.MinSizeGb.Text = "600";
            disk.TargetDisk.MaxSizeGb.Text = "200";
            disk.TargetDisk.AllowUsb = true;
            disk.TargetDisk.IsExpanded = true;
        }),
        Tab("reponses-disque-numero", 1, DomainJoinMode.Unattend, static disk => disk.Layout = DiskLayoutChoice.UefiGpt),
        Tab("reponses-comptes", 2, DomainJoinMode.OfflineBlob),
        Tab("reponses-systeme", 3, DomainJoinMode.Workgroup),
        Tab("reponses-commandes", 4, DomainJoinMode.FogClient),
        Tab("reponses-xml", UnattendViewModel.FragmentsTab, DomainJoinMode.PostSetup),
        new("reponses-autres", static (host, dism) =>
        {
            host.Session.LoadPreset(PresetImporter.Read(System.Text.Encoding.UTF8.GetBytes(ExchangeWindowTests.AnswerFile), "autounattend.xml").Preset, @"D:\Presets\salle-204.ntlike.json");
            SampleImage.Mount(host, dism);
            var page = host.Main.Pages.OfType<UnattendViewModel>().Single();
            page.SelectedTab = UnattendViewModel.FragmentsTab;
            page.Fragments.Selected = page.Fragments.Items.FirstOrDefault(i => i.Attention is null);
        }),
        Tab("reponses-apercu", UnattendViewModel.PreviewTab, DomainJoinMode.Unattend),
        new("reponses-nom", static (host, dism) =>
        {
            var preset = CreatePreset(DomainJoinMode.Unattend);
            preset.Unattend.ComputerName = "UC{MAC:12}";
            preset.Unattend.ComputerNameAddress = ComputerNameAddress.FogHost;
            preset.Unattend.ComputerNameFallback = ComputerNameFallback.None;
            preset.Unattend.ComputerNameIgnoredAddresses.AddRange(["00:50:B6", "A4:BB:6D"]);
            preset.Domain.CheckExistingAccount = true;
            host.Session.LoadPreset(preset, @"D:\Presets\postes-atelier.ntlike.json");
            SampleImage.Mount(host, dism);
        }),
        new("reponses-nom-demande", static (host, dism) =>
        {
            var preset = CreatePreset(DomainJoinMode.Unattend);
            preset.Unattend.ComputerNameMode = ComputerNameMode.Prompt;
            host.Session.LoadPreset(preset, @"D:\Presets\postes-atelier.ntlike.json");
            SampleImage.Mount(host, dism);
        }),
        new("reponses-erreurs", static (host, dism) =>
        {
            var preset = new Preset();
            preset.Unattend.Enabled = true;
            preset.Unattend.UILanguage = "francais";
            preset.Unattend.ProductKey = "XXXXX";
            preset.Unattend.EditionIndex = 42;
            preset.Unattend.ComputerNameMode = ComputerNameMode.Pattern;
            preset.Unattend.ComputerName = "POSTE DE L'ATELIER/{SERIAL}";
            preset.Unattend.ComputerNameIgnoredAddresses.Add("dock");
            preset.Unattend.LocalAccounts.Add(new() { Name = "Poste/1", Password = SecretValue.FromPlain("x") });
            preset.Unattend.HidePasswords = false;
            preset.Unattend.DisableUac = true;
            preset.Unattend.SpecializeCommands.Add(new() { WillReboot = "Parfois" });
            preset.Domain.Mode = DomainJoinMode.Unattend;
            preset.Domain.Domain = "contoso";
            preset.Domain.OrganizationalUnit = "Postes/Atelier";
            preset.Domain.UnsecureJoin = true;
            host.Session.LoadPreset(preset, null);
            SampleImage.Mount(host, dism);
        }),
    ];

    private static GuiScenario Tab(string name, int tab, DomainJoinMode mode, Action<DiskSectionViewModel>? edit = null) => new(name, (host, dism) =>
    {
        host.Session.LoadPreset(CreatePreset(mode), @"D:\Presets\postes-atelier.ntlike.json");
        SampleImage.Mount(host, dism);
        var page = host.Main.Pages.OfType<UnattendViewModel>().Single();
        page.SelectedTab = tab;
        page.Commands.Selected = page.Commands.Items.FirstOrDefault();
        page.Fragments.Selected = page.Fragments.Items.LastOrDefault();
        if (mode == DomainJoinMode.PostSetup)
        {
            page.Disk.Layout = DiskLayoutChoice.Manual;
        }

        edit?.Invoke(page.Disk);

        host.Main.Pages.OfType<DomainViewModel>().Single().TestOutcome = mode == DomainJoinMode.Unattend
            ? new TestOutcome(true, "dc1.corp.contoso.local répond (LDAP, 2 ms)")
            : new TestOutcome(false, "Aucun contrôleur de domaine dans le DNS.");
    });

    private static Preset CreatePreset(DomainJoinMode mode)
    {
        var preset = new Preset { Name = "Postes d'atelier" };
        var unattend = preset.Unattend;
        unattend.Enabled = mode != DomainJoinMode.OfflineBlob;
        unattend.ComputerNameMode = ComputerNameMode.Pattern;
        unattend.ComputerName = "AT-{SERIAL:8}";
        unattend.DiskLayout = DiskLayoutKind.UefiGptWithRecovery;
        unattend.LocalAccounts.AddRange(
        [
            new() { Name = "Technicien", DisplayName = "Support atelier", Description = "Maintenance", Password = SecretValue.PromptAtBuild() },
            new() { Name = "Operateur", IsAdministrator = false },
        ]);
        unattend.AutoLogon.Enabled = true;
        unattend.AutoLogon.Password = SecretValue.FromEnvironment("MDP_ATELIER");
        unattend.WinPECommands.Add(new() { CommandLine = "cmd /c wpeutil UpdateBootInfo" });
        unattend.SpecializeCommands.Add(new() { CommandLine = "cmd /c powercfg /setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", Description = "Performances élevées", WillReboot = "Never" });
        unattend.FirstLogonCommands.Add(new() { CommandLine = "cmd /c start https://intranet.contoso.local/bienvenue" });
        unattend.Fragments.AddRange(
        [
            new() { Name = "Pare-feu", Pass = UnattendPass.Specialize, Enabled = false, Xml = "<component name=\"Networking-MPSSVC-Svc\">\r\n  <DomainProfile_EnableFirewall>true</DomainProfile_EnableFirewall>\r\n</component>" },
            new() { Name = "Page d'accueil", Pass = UnattendPass.Specialize, Xml = "<component name=\"Microsoft-Windows-IE-InternetExplorer\">\r\n  <Home_Page>https://intranet.contoso.local</Home_Page>\r\n</componen>" },
        ]);
        preset.Domain.Mode = mode;
        preset.Domain.Domain = "corp.contoso.local";
        preset.Domain.Username = "svc-jonction";
        preset.Domain.Password = SecretValue.PromptAtBuild();
        preset.Domain.Workgroup = "ATELIER";
        preset.Domain.OrganizationalUnit = mode == DomainJoinMode.OfflineBlob ? null : "OU=Postes,DC=corp,DC=contoso,DC=local";
        preset.Domain.OfflineBlobFile = @"{preset}\AT-0001.txt";
        preset.Domain.LocalAdministrators.AddRange(["CORP\\Support atelier", "CORP\\Administrateurs postes"]);
        return preset;
    }
}
