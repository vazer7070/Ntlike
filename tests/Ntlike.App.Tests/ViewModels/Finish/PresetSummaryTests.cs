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

        var lines = PresetSummary.Describe(preset).ToDictionary(l => l.Page, l => l.Text);

        Assert.Equal("2 applications supprimées", lines[IssuePages.Apps]);
        Assert.Equal("1 fichier ou dossier supprimé", lines[IssuePages.Files]);
        Assert.Equal("1 fonctionnalité activée, 1 fonctionnalité désactivée", lines[IssuePages.Features]);
        Assert.Equal("1 mise à jour intégrée, nettoyage du magasin de composants", lines[IssuePages.Updates]);
        Assert.Equal("1 source de pilotes ajoutée", lines[IssuePages.Drivers]);
        Assert.Equal("3 réglages appliqués", lines[IssuePages.Tweaks]);
        Assert.Equal("Fuseau horaire, 1 copie de fichiers", lines[IssuePages.Settings]);
        Assert.Equal("Fichier de réponses généré, écrit sur le support", lines[IssuePages.Unattend]);
        Assert.Equal("Jonction au domaine corp.contoso.local", lines[IssuePages.Domain]);
        Assert.Equal("1 logiciel installé", lines[IssuePages.Software]);
        Assert.Equal("Préparation pour FOG, client FOG installé", lines[IssuePages.Fog]);
        Assert.Equal("Image boot.wim modifiée, exigences matérielles contournées", lines[IssuePages.BootImage]);
        Assert.Equal("Image compressée en install.esd, création d'une ISO", lines[IssuePages.Output]);
        Assert.DoesNotContain(IssuePages.Capabilities, lines.Keys);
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
