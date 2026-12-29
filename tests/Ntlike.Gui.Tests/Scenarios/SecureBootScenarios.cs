using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Secure Boot » remplie, et l'onglet de cet ordinateur.</summary>
internal sealed class SecureBootScenarios : IGuiScenarioSource
{
    private const string Iso = @"D:\ISO\Win11_25H2_French_x64.iso";

    public IReadOnlyList<Type> Pages => [typeof(SecureBootViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        new("secureboot-supports", static (host, _) => Fill(host, 0)),
        new("secureboot-ordinateurs", static (host, _) => Fill(host, 1)),
    ];

    private static void Fill(TestHost host, int tab)
    {
        host.BootAudits.Audits[Iso] = FakeBootAudits.WindowsIso(Iso) with { Problems = ["install.esd : compression solide, non lue"] };
        host.BootAudits.Audits["tftp://192.0.2.10"] = FakeBootAudits.PxeServer("tftp://192.0.2.10");
        host.Session.LoadPreset(new Preset
        {
            Name = "Poste comptabilité",
            Output = { CreateIso = true, IsoBootCertificate = IsoBootCertificate.Pca2011 },
            Deployment = { Pxe = { ServerAddress = "192.0.2.10" }, Network = { Enabled = true, KitImageSource = NetworkKitImageSource.MediaBootImage, UseBootEx = true } },
            SecureBoot = { Revoke2011 = true },
            PostSetup = { Report = { Enabled = true, Folder = @"\\srv\rapports" } },
        }, @"D:\Presets\poste-comptabilite.ntlike.json");
        host.Session.Settings.SecureBootCertificates.Add(@"D:\Cles\site-contoso.cer");
        host.Session.SourcePath = Iso;
        var page = host.Get<SecureBootViewModel>();
        _ = page.OnActivatedAsync();
        foreach (var source in new[] { Iso, "tftp://192.0.2.10" })
        {
            page.Source = source;
            page.CheckCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        }

        page.Fleet = new SecureBootFleet { Models = 5, Only2011 = ["Latitude 5420", "OptiPlex 7080", "HP EliteBook 840 G7"], Revoked2011 = ["ThinkPad T14 Gen 5"] };
        page.SelectedTab = tab;
    }
}
