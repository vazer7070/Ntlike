using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Linux.Devices;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Onglets « Imprimantes » et « Partages » d'une image Linux : remplis, puis avec des erreurs.</summary>
internal sealed class LinuxDevicesScenarios : IGuiScenarioSource
{
    private const int PrintersTab = 7;
    private const int SharesTab = 3;

    public IReadOnlyList<Type> Pages => [typeof(LinuxDesktopViewModel), typeof(LinuxNetworkViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("linux-peripheriques", static (host, _) => Open(host, Filled())),
        new("linux-peripheriques-erreurs", static (host, _) => Open(host, Wrong())),
    ];

    private static void Open(TestHost host, Preset preset)
    {
        LinuxFilesScenarios.Open(host, preset);
        host.Get<LinuxDesktopViewModel>().SelectedTab = PrintersTab;
        host.Get<LinuxNetworkViewModel>().SelectedTab = SharesTab;
    }

    private static Preset Filled()
    {
        var preset = LinuxSystemSample.Preset();
        preset.Linux.Printers.AddRange(
        [
            new()
            {
                Name = "Accueil", Address = @"\\impression\accueil", Model = "HP LaserJet 4250", Packages = ["hplip", "printer-driver-postscript-hp"], Location = "Hall, étage 2", Description = "Imprimante de l'accueil",
                PaperSize = "A4", TwoSided = LinuxPrinterSides.LongEdge, Color = false, Options = ["InputSlot=Tray2", "job-sheets-default=none,none"], IsDefault = true, Allow = ["alice", "@utilisateurs du domaine"],
                SignIn = LinuxPrinterSignIn.Account, Account = @"EXEMPLE\impression", Password = SecretValue.PromptAtBuild(),
            },
            new() { Name = "Atelier", Address = "192.168.1.20" },
            new() { Name = "Plans", Address = "socket://traceur.contoso.com:9100", Model = "raw", Shared = true },
        ]);
        preset.Linux.Shares.AddRange(
        [
            new()
            {
                Source = @"\\fichiers\Données", Folder = "/srv/donnees", Name = "Données communes", SignIn = LinuxShareSignIn.Account, Account = @"EXEMPLE\partages", Password = SecretValue.PromptAtBuild(), Group = "compta",
                Version = "3.1.1", Options = "soft", ReadOnly = true,
            },
            new() { Source = "nas:/export/echange" },
            new() { Source = "//fichiers/personnel", Opening = LinuxShareOpening.Bookmark, Name = "Mes documents" },
        ]);
        return preset;
    }

    private static Preset Wrong()
    {
        var preset = LinuxSystemSample.Preset();
        preset.Linux.Printers.AddRange(
        [
            new()
            {
                Name = "Imprimante accueil", Address = "socket://192.168.1.20", PpdFile = @"{preset}\absent.ppd", Model = "raw", Options = ["Tray2"], IsDefault = true, Allow = ["alice"], Deny = ["@stagiaires"],
                SignIn = LinuxPrinterSignIn.Account,
            },
            new() { Name = "Atelier", Address = "lpd://", IsDefault = true, SignIn = LinuxPrinterSignIn.Kerberos },
        ]);
        preset.Linux.Shares.AddRange(
        [
            new() { Source = "fichiers/commun", SignIn = LinuxShareSignIn.Account },
            new() { Source = "//fichiers/commun", Folder = "srv", SignIn = LinuxShareSignIn.Kerberos, Version = "dernière", Group = "a,b" },
        ]);
        return preset;
    }
}
