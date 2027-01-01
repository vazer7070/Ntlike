using Ntlike.App.Services.Deploy;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.ViewModels.Deploy;

public sealed class NetworkKitPageTests
{
    /// <summary>Une propriété ajoutée à la section et oubliée par la page fait échouer ce test.</summary>
    [Fact]
    public void EveryPropertyOfThePresetIsEditable()
    {
        using var host = new WdsHost();
        var page = host.KitPage;
        var s = page.Settings;
        Assert.Equal((NavGroup.Deploy, 40), (page.Group, page.Order));
        page.Enabled = true;
        s.SharePath.Text = @"\\srv\kit$";
        s.ShareUser.Text = @"CONTOSO\lecture";
        s.SharePassword.Input = "MotDePasse1";
        s.EmbedSharePassword = !s.EmbedSharePassword;
        s.PublishToShare = !s.PublishToShare;
        s.StageImage = !s.StageImage;
        s.ImageFileName.Text = @"Images\poste.wim";
        s.ImageIndex.Text = "6";
        s.DiskLayout = DiskLayoutKind.BiosMbrWithRecovery;
        s.AutoDetectFirmware = !s.AutoDetectFirmware;
        s.DiskId.Text = "1";
        s.TargetDisk.Choice = TargetDiskChoice.Smallest;
        s.TargetDisk.Models.Text = "Samsung*; Micron* ; samsung*";
        s.TargetDisk.SerialNumbers.Text = "S64D";
        s.TargetDisk.MinSizeGb.Text = "200";
        s.TargetDisk.MaxSizeGb.Text = "600";
        s.TargetDisk.AllowUsb = true;
        s.TargetDisk.UsedDisk = UsedDiskAction.EmptyOnly;
        s.TargetDisk.KeepOtherPartitions = true;
        s.ConfirmBeforeWipe = !s.ConfirmBeforeWipe;
        s.AutoReboot = !s.AutoReboot;
        s.KitImageSource = NetworkKitImageSource.MediaBootImage;
        s.KeyboardLayout.Text = "0409:00000409";
        s.NetworkTimeoutSeconds.Text = "300";
        s.BootFiles = DiskLoader.IfTrusted;
        Assert.Equal((true, false), (host.Kit.UseBootEx, host.Kit.ForceBootEx));
        s.BootFiles = DiskLoader.New;
        s.BootCertificate = IsoBootCertificate.Both;
        s.DriversByModel = !s.DriversByModel;
        s.CollectHardware = !s.CollectHardware;
        s.OtherComponents.Text = "WinPE-RNDIS";

        PresetProperties.AssertAllChanged(new NetworkDeployOptions(), host.Kit);
        PresetProperties.AssertAllChanged(new TargetDiskOptions(), host.Kit.TargetDisk);
        Assert.Equal(["Samsung*", "Micron*"], host.Kit.TargetDisk.Models);
        Assert.Equal(SecretStorage.Protected, host.Kit.SharePassword!.Storage);
        Assert.True(host.Session.IsDirty);
        Assert.NotNull(s.KeyboardName);

        host.Session.LoadPreset(new Preset(), null);
        Assert.False(page.Enabled);
        Assert.Equal(new NetworkDeployOptions().SharePath, s.SharePath.Text);
        Assert.Equal(string.Empty, s.OtherComponents.Text);
        Assert.Equal(WdsSecretKind.None, s.SharePassword.Kind);
        Assert.False(host.Session.IsDirty);
    }

    [Fact]
    public void TheDiskNumberIsShownOnlyWhenItIsTheRule_AndAnEmptyRangeIsRefused()
    {
        using var host = new WdsHost();
        var page = host.KitPage;
        page.Enabled = true;
        var disk = page.Settings.TargetDisk;
        Assert.Equal((true, false), (page.Settings.DiskId.IsVisible, disk.IsExpanded));

        disk.Choice = TargetDiskChoice.Only;
        Assert.False(page.Settings.DiskId.IsVisible);
        disk.MinSizeGb.Text = "500";
        disk.MaxSizeGb.Text = "250";
        Assert.Contains("plage vide", disk.MinSizeGb.Issue!.Message, StringComparison.Ordinal);
        disk.MinSizeGb.Text = "0";
        Assert.Equal(500, host.Kit.TargetDisk.MinSizeGb);
        disk.MinSizeGb.Text = "";
        Assert.Null(host.Kit.TargetDisk.MinSizeGb);
        Assert.Null(disk.MinSizeGb.Issue);

        var preset = new Preset();
        preset.Deployment.Network.TargetDisk = new() { Models = ["Samsung*"] };
        host.Session.LoadPreset(preset, null);
        Assert.Equal((true, true, "Samsung*"), (page.Settings.DiskId.IsVisible, disk.IsExpanded, disk.Models.Text));
    }

    [Fact]
    public void ComponentsAreKnownBoxesPlusFreeNames()
    {
        var preset = new Preset();
        preset.Deployment.Network.WinPEOptionalComponents = ["WinPE-WMI", "Perso-Un"];
        using var host = new WdsHost(preset);
        var settings = host.KitPage.Settings;
        Assert.Equal(["WinPE-WMI"], settings.Components.Where(c => c.IsSelected).Select(c => c.Name));
        Assert.Equal("Perso-Un", settings.OtherComponents.Text);

        settings.Components.Single(c => c.Label == "HTA").IsSelected = true;
        settings.Components.Single(c => c.Label == "WMI").IsSelected = false;
        settings.OtherComponents.Text = "Perso-Deux; WinPE-NetFx ; perso-deux";
        Assert.Equal(["WinPE-HTA", "Perso-Deux", "WinPE-NetFx"], host.Kit.WinPEOptionalComponents);
        Assert.True(settings.Components.Single(c => c.Label == "NetFx").IsSelected);
    }

    [Fact]
    public void RemarksAppearOnlyWhenTheKitIsEnabled()
    {
        using var host = new WdsHost();
        var page = host.KitPage;
        page.Settings.SharePath.Text = "partage";
        Assert.Null(page.Settings.SharePath.Issue);
        page.Enabled = true;
        Assert.NotNull(page.Settings.SharePath.Issue);
        Assert.Equal("partage", host.Kit.SharePath);
        page.Settings.SharePath.Text = @"\\srv\kit$";
        Assert.Null(page.Settings.SharePath.Issue);
    }

    [Fact]
    public void DriversAreListedAddedAndRemovedByModel() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        host.Files.AddFile(WdsHost.Share + @"\Drivers\Common\vmd\vmd.inf").AddFile(@"D:\Pilotes\Dell\net\e1d.inf").AddFile(@"D:\Pilotes\Dell\net\e1d.sys");
        var page = host.KitPage;
        await page.OnActivatedAsync();
        page.SelectedTab = 1;
        await page.Share.Completion;
        Assert.Equal([new NetworkKitDriverFolder("Common", 1)], page.Share.Drivers);

        page.Share.Model = @"a\b";
        Assert.False(page.Share.AddDriversCommand.CanExecute(null));
        page.Share.Model = "OptiPlex 7090";
        host.Dialogs.FoldersToOpen.Enqueue(@"D:\Pilotes\Dell");
        await page.Share.AddDriversCommand.ExecuteAsync(null);
        Assert.Equal([new("Common", 1), new("OptiPlex 7090", 1)], page.Share.Drivers);
        Assert.Contains(WdsHost.Share + @"\Drivers\OptiPlex 7090\Dell\net\e1d.sys", host.Files.Files.Keys);

        page.Share.SelectedDrivers = page.Share.Drivers[1];
        host.Dialogs.ConfirmAnswer = false;
        await page.Share.RemoveDriversCommand.ExecuteAsync(null);
        Assert.Equal(2, page.Share.Drivers.Count);
        host.Dialogs.ConfirmAnswer = true;
        page.Share.SelectedDrivers = page.Share.Drivers[1];
        await page.Share.RemoveDriversCommand.ExecuteAsync(null);
        Assert.Single(page.Share.Drivers);

        page.Share.OpenDriversCommand.Execute(null);
        Assert.Equal([WdsHost.Share + @"\Drivers"], host.Shell.Folders);
        host.Shell.Failure = "Dossier introuvable.";
        page.Share.OpenDriversCommand.Execute(null);
        Assert.Contains(host.Dialogs.Messages, m => m.Kind == "error" && m.Message == "Dossier introuvable.");
    });

    [Fact]
    public void TheMenuIsEditedThenSavedOnTheChosenShare() => UiThread.Run(async () =>
    {
        var preset = new Preset();
        preset.Deployment.Network.SharePath = @"\\srv\kit$";
        using var host = new WdsHost(preset);
        var share = host.KitPage.Share;
        share.IsPublished = true;
        await share.Completion;
        Assert.Equal(@"\\srv\kit$", share.Folder);
        Assert.False(share.SaveMenuCommand.CanExecute(null));

        share.AddEntryCommand.Execute(null);
        share.SelectedEntry!.Title = "Poste d'été";
        host.Dialogs.FilesToOpen.Enqueue(@"\\srv\kit$\Images\été.wim");
        share.BrowseImageCommand.Execute(null);
        Assert.NotNull(share.MenuWarning);
        share.SelectedEntry.File = @"Images\ete.wim";
        Assert.Null(share.MenuWarning);
        host.Dialogs.FilesToOpen.Enqueue(@"D:\ailleurs.xml");
        share.BrowseAnswerFileCommand.Execute(null);
        Assert.Contains(host.Dialogs.Messages, m => m.Kind == "error");
        share.SelectedEntry.Index = "2";

        await share.SaveMenuCommand.ExecuteAsync(null);
        Assert.EndsWith("Poste d'ete|Images\\ete.wim|2\r\n", host.Files.Files[@"\\srv\kit$\Scripts\menu-local.txt"], StringComparison.Ordinal);
        Assert.False(share.IsMenuModified);
        Assert.Equal("Poste d'ete", share.Entries.Single().Title);
    });

    [Fact]
    public void AnUnsavedMenuIsNotLostSilently() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        var share = host.KitPage.Share;
        share.AddEntryCommand.Execute(null);
        await share.RefreshCommand.ExecuteAsync(null);
        Assert.Single(share.Entries);

        host.Dialogs.ConfirmAnswer = false;
        share.IsPublished = true;
        await share.ReloadMenuCommand.ExecuteAsync(null);
        Assert.False(share.IsPublished);
        Assert.Single(share.Entries);

        host.Dialogs.ConfirmAnswer = true;
        await share.ReloadMenuCommand.ExecuteAsync(null);
        Assert.Empty(share.Entries);
    });

    [Fact]
    public void TheMenuIsSortedByTheIndexAsANumber()
    {
        NetworkKitMenuRow[] rows = [new() { Index = "10" }, new() { Index = "2" }, new() { Index = " 1 " }];

        Assert.Equal([" 1 ", "2", "10"], rows.OrderBy(r => r.IndexNumber).Select(r => r.Index));
    }

    [Fact]
    public void ExportWritesTheKitFilesWithoutWindows() => UiThread.Run(async () =>
    {
        using var host = new WdsHost(isWindows: false);
        host.Dialogs.FoldersToOpen.Enqueue(@"E:\Kit");
        await host.KitPage.Build.ExportCommand.ExecuteAsync(null);
        Assert.DoesNotContain(host.Dialogs.Messages, m => m.Kind == "error");
        Assert.Contains(@"E:\Kit\Share\Scripts\deploy.cmd", host.Files.Files.Keys);
        Assert.Contains("fichiers écrits", host.KitPage.Build.Result, StringComparison.Ordinal);
    });

    [Fact]
    public void BuildingNeedsWindows() => UiThread.Run(async () =>
    {
        using var host = new WdsHost(isWindows: false);
        await host.KitPage.Build.BuildCommand.ExecuteAsync(null);
        Assert.Contains(host.Dialogs.Messages, m => m.Kind == "error");
        Assert.Null(host.KitPage.Build.Result);
    });

    [Fact]
    public void BuildingTheKitCopiesTheChosenImageAndSaysWhatIsMissing() => UiThread.Run(async () =>
    {
        var preset = new Preset();
        preset.Deployment.Network.KitImageSource = NetworkKitImageSource.None;
        using var host = new WdsHost(preset);
        host.Files.AddFile(@"D:\Images\poste.wim", "image");
        var build = host.KitPage.Build;
        build.ImageFile.Text = @"D:\Images\poste.wim";
        await build.BuildCommand.ExecuteAsync(null);
        Assert.DoesNotContain(host.Dialogs.Messages, m => m.Kind == "error");
        Assert.Equal("image", host.Files.Files[WdsHost.Share + @"\Images\install.wim"]);
        Assert.Contains("WinPE non construit", build.Result, StringComparison.Ordinal);
    });

    [Fact]
    public void ThePreviewFollowsTheSettings() => UiThread.Run(async () =>
    {
        var preset = new Preset();
        var kit = preset.Deployment.Network;
        (kit.ShareUser, kit.SharePassword, kit.EmbedSharePassword) = ("lecture", SecretValue.FromPlain("Secret-Visible-1"), true);
        using var host = new WdsHost(preset);
        var page = host.KitPage;
        await page.OnActivatedAsync();
        page.SelectedTab = 3;
        await page.Build.Preview.Completion;
        Assert.All(page.Build.Preview.Files, f => Assert.DoesNotContain("Secret-Visible-1", f.Content, StringComparison.Ordinal));
        page.Settings.SharePath.Text = @"\\nouveau\kit$";
        await page.Build.Preview.Completion;
        Assert.Contains(page.Build.Preview.Files, f => f.Content.Contains(@"\\nouveau\kit$", StringComparison.Ordinal));
    });
}
