using Ntlike.App.Services.Finish;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.App.Tests.ViewModels.Finish;

public class PresetSummaryTests
{
    [Fact]
    public void EmptyPreset_OnlyDescribesTheOutput()
    {
        var line = Assert.Single(PresetSummary.Describe(new Preset()));

        Assert.Equal((IssuePages.Output, "Image reconstruite"), (line.Page, line.Text));
    }

    [Fact]
    public void EveryArea_IsCounted_WithoutDisabledOrEmptyItems()
    {
        var preset = new Preset();
        preset.Components.RemoveAppx.AddRange(["Microsoft.BingNews", "Clipchamp.Clipchamp", " "]);
        preset.Components.RemovePaths.Add(@"Windows\Web");
        preset.Components.RemoveBundles.Add("edge");
        preset.Components.DisableTasks.Add(@"\Microsoft\Windows\Defrag\*");
        preset.Services.Remove.Add("DiagTrack");
        preset.Additions.Services.Add(new ServiceAddition { Name = "Agent" });
        preset.Additions.Shortcuts.Add(new ShortcutAddition { Name = "Portail" });
        preset.Additions.Certificates.Add(new CertificateAddition { Path = "ca.cer" });
        preset.Additions.Certificates.Add(new CertificateAddition { Path = "ancien.cer", Enabled = false });
        preset.Additions.Power.SleepTimeoutAc = 0;
        preset.Commands.Add(new BuildCommandItem { Name = "Inventaire" });
        preset.Media.RemovePaths.Add(@"sources\sxs");
        preset.Output.VirtualDisk.Enabled = true;
        preset.Deployment.Fog.Publish.Enabled = true;
        preset.Deployment.Pxe.Enabled = true;
        preset.Components.DisableFeatures.Add("SMB1Protocol");
        preset.Features.EnableFeatures.Add("NetFx3");
        preset.Updates.Packages.Add(new UpdatePackage { Path = "a.msu" });
        preset.Updates.Packages.Add(new UpdatePackage { Path = "b.msu", Enabled = false });
        preset.Updates.StartComponentCleanup = true;
        preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes" });
        preset.Registry.Tweaks.AddRange(["a", "b", "c"]);
        preset.Settings.TimeZone = "Romance Standard Time";
        preset.Settings.Files.Add(new FileCopy { Source = "a", Destination = "b" });
        preset.Unattend.Enabled = true;
        preset.Domain.Mode = DomainJoinMode.PostSetup;
        preset.Domain.Domain = "corp.contoso.local";
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip" });
        preset.Deployment.Fog.Enabled = true;
        preset.BootImage.Enabled = true;
        preset.BootImage.BypassHardwareRequirements = true;
        preset.Output.Compression = CompressionKind.Recovery;
        preset.Output.SplitImage = true;
        preset.Output.CreateIso = true;

        preset.PostSetup.Software.Add(new SoftwareItem { Name = "Outil", Snapin = SoftwareSnapin.Only });

        var lines = PresetSummary.Describe(preset).ToDictionary(l => l.Page, l => l.Text);

        Assert.Equal("1 ensemble supprimé, 2 applications supprimées", lines[IssuePages.Components]);
        Assert.Equal("1 fichier ou dossier supprimé, 1 copie de fichiers", lines[IssuePages.Files]);
        Assert.Equal("1 tâche désactivée", lines[IssuePages.Tasks]);
        Assert.Equal("1 service supprimé, 1 service ajouté", lines[IssuePages.Services]);
        Assert.Equal("1 raccourci", lines[IssuePages.Desktop]);
        Assert.Equal("1 certificat", lines[IssuePages.Network]);
        Assert.Equal("1 commande", lines[IssuePages.Commands]);
        Assert.Equal("Configuration DHCP", lines[IssuePages.Pxe]);
        Assert.Equal("1 élément retiré du support", lines[IssuePages.Media]);
        Assert.Equal("1 fonctionnalité activée, 1 fonctionnalité désactivée", lines[IssuePages.Features]);
        Assert.Equal("1 mise à jour intégrée, nettoyage du magasin de composants", lines[IssuePages.Updates]);
        Assert.Equal("1 source de pilotes ajoutée", lines[IssuePages.Drivers]);
        Assert.Equal("3 réglages appliqués", lines[IssuePages.Tweaks]);
        Assert.Equal("Fuseau horaire, alimentation", lines[IssuePages.Settings]);
        Assert.Equal("Fichier de réponses généré, écrit sur le support", lines[IssuePages.Unattend]);
        Assert.Equal("Jonction au domaine corp.contoso.local", lines[IssuePages.Domain]);
        Assert.Equal("1 logiciel installé, 1 logiciel en snapin seulement", lines[IssuePages.Software]);
        Assert.Equal("Préparation pour FOG, client FOG installé, publication sur le serveur", lines[IssuePages.Fog]);
        Assert.Equal("Image boot.wim modifiée, exigences matérielles contournées", lines[IssuePages.BootImage]);
        Assert.Equal("Image compressée en install.esd, création d'une ISO, création d'un disque virtuel", lines[IssuePages.Output]);
        Assert.DoesNotContain(IssuePages.Wds, lines.Keys);
        Assert.DoesNotContain(IssuePages.PostSetup, lines.Keys);
    }

    [Fact]
    public void Templates_AreDescribedWithoutError()
    {
        foreach (var template in PresetTemplates.List())
        {
            Assert.NotEmpty(PresetSummary.Describe(PresetTemplates.Create(template.Id)));
        }
    }
}
