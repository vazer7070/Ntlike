using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Finish;

public class BootImageViewModelTests
{
    [Fact]
    public void Page_HasItsPlaceInTheNavigation()
    {
        using var host = new TestHost();
        var page = host.Get<BootImageViewModel>();

        Assert.Equal("Images de démarrage", page.Title);
        Assert.Equal(NavGroup.Finish, page.Group);
        Assert.Equal(10, page.Order);
        Assert.Contains("LabConfig\n", page.BypassDetail, StringComparison.Ordinal);
        Assert.Contains("BypassTPMCheck = 1", page.BypassDetail, StringComparison.Ordinal);
    }

    [Fact]
    public void Options_AreReadFromThePreset_AndWrittenAtOnce()
    {
        using var host = new TestHost();
        var page = host.Get<BootImageViewModel>();
        var options = host.Session.Preset.BootImage;
        var (setup, winPE, winRE) = (page.Targets[0], page.Targets[1], page.Targets[2]);
        Assert.All(page.Targets, t => Assert.False(t.IsProcessed));

        // Choisir un index n'ajoute pas l'autre.
        setup.IsProcessed = true;
        Assert.True(options is { Enabled: true, ProcessSetup: true, ProcessWinPE: false });
        Assert.True(host.Session.IsDirty);

        host.Session.IsDirty = false;
        setup.IsProcessed = true;
        Assert.False(host.Session.IsDirty);

        winPE.IsProcessed = true;
        winRE.IsProcessed = true;
        Assert.True(options is { Enabled: true, ProcessSetup: true, ProcessWinPE: true, ServiceWinRE: true });
        Assert.True(host.Session.IsDirty);

        setup.IsProcessed = false;
        Assert.True(options is { Enabled: true, ProcessSetup: false, ProcessWinPE: true });
        winPE.IsProcessed = false;
        winRE.IsProcessed = false;
        Assert.True(options is { Enabled: false, ServiceWinRE: false });
    }

    [Fact]
    public void PresetReplaced_ReloadsEverything()
    {
        using var host = new TestHost();
        var page = host.Get<BootImageViewModel>();
        var changed = new List<string?>();
        page.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        var preset = new Preset { BootImage = { Enabled = true, ServiceWinRE = true, BypassHardwareRequirements = true } };
        preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes", Targets = ImageTargets.All });
        host.Session.LoadPreset(preset, null);

        Assert.Contains(string.Empty, changed);
        Assert.True(page.BypassHardwareRequirements);
        Assert.False(host.Session.IsDirty);
        Assert.All(page.Targets, t => Assert.Equal((1, true), (t.DriverSources, t.IsProcessed)));

        // L'ancien preset n'est plus modifié.
        page.Targets[1].IsProcessed = false;
        Assert.False(preset.BootImage.ProcessWinPE);
    }

    [Fact]
    public void Bypass_AsksForConfirmation_AndRevertsWhenRefused()
    {
        using var host = new TestHost();
        host.Session.Settings.ConfirmRiskyRemovals = true;
        var page = host.Get<BootImageViewModel>();
        var changed = new List<string?>();
        page.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        host.Dialogs.ConfirmAnswer = false;

        page.BypassHardwareRequirements = true;

        Assert.False(host.Session.Preset.BootImage.BypassHardwareRequirements);
        Assert.False(host.Session.IsDirty);
        Assert.Contains(nameof(BootImageViewModel.BypassHardwareRequirements), changed);
        Assert.Contains("Microsoft", Assert.Single(host.Dialogs.Messages).Message);

        host.Dialogs.ConfirmAnswer = true;
        page.BypassHardwareRequirements = true;
        Assert.True(host.Session.Preset.BootImage.BypassHardwareRequirements);

        // Désactiver, ou activer sans l'option de confirmation, ne demande rien.
        host.Dialogs.Messages.Clear();
        page.BypassHardwareRequirements = false;
        host.Get<AppSettings>().ConfirmRiskyRemovals = false;
        page.BypassHardwareRequirements = true;
        Assert.Empty(host.Dialogs.Messages);
        Assert.True(host.Session.Preset.BootImage.BypassHardwareRequirements);
    }

    [Fact]
    public void Bypass_WithoutTheSetupImage_IsSignalled_AndFixedInOneClick()
    {
        using var host = new TestHost();
        var page = host.Get<BootImageViewModel>();
        page.BypassHardwareRequirements = true;
        Assert.True(page.IsBypassIgnored);

        page.ProcessSetupImageCommand.Execute(null);

        var options = host.Session.Preset.BootImage;
        Assert.False(page.IsBypassIgnored);
        Assert.True(options is { Enabled: true, ProcessSetup: true });

        // boot.wim n'était pas traité : l'index 1, inutile ici, n'est pas ajouté d'office.
        Assert.False(options.ProcessWinPE);
    }

    [Fact]
    public void Targets_CountEnabledItems_AndSignalIgnoredOnes() => UiThread.Run(async () =>
    {
        using var host = new TestHost();
        var page = host.Get<BootImageViewModel>();
        var preset = host.Session.Preset;
        preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Stockage", Targets = ImageTargets.Boot | ImageTargets.Install });
        preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Reseau", Targets = ImageTargets.BootSetup });
        preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Inactif", Targets = ImageTargets.All, Enabled = false });
        preset.Drivers.RemoveDrivers.Add("ancien*.inf");
        preset.Drivers.RemoveDriverTargets = ImageTargets.WinRE;
        preset.Updates.Packages.Add(new UpdatePackage { Path = @"D:\kb1.msu", Targets = ImageTargets.WinRE });
        preset.Updates.Packages.Add(new UpdatePackage { Path = @"D:\kb2.msu", Targets = ImageTargets.WinRE | ImageTargets.BootWinPE });

        await page.OnActivatedAsync();

        var setup = page.Targets.Single(t => t.Target == ImageTargets.BootSetup);
        var winPE = page.Targets.Single(t => t.Target == ImageTargets.BootWinPE);
        var winRE = page.Targets.Single(t => t.Target == ImageTargets.WinRE);
        Assert.Equal((2, 0), (setup.DriverSources, setup.Updates));
        Assert.Equal((1, 1), (winPE.DriverSources, winPE.Updates));
        Assert.Equal((0, 1, 2), (winRE.DriverSources, winRE.DriverRemovals, winRE.Updates));
        Assert.Equal(("2 sources", "Aucune mise à jour"), (setup.DriversText, setup.UpdatesText));
        Assert.Equal(("1 retrait", "2 mises à jour"), (winRE.DriversText, winRE.UpdatesText));
        Assert.All(page.Targets, t => Assert.True(t.IsIgnored));

        foreach (var target in page.Targets)
        {
            target.IsProcessed = true;
        }

        Assert.True(preset.BootImage is { Enabled: true, ProcessSetup: true, ProcessWinPE: true, ServiceWinRE: true });
        Assert.All(page.Targets, t => Assert.False(t.IsIgnored));
        Assert.True(host.Session.IsDirty);
    });

    [Fact]
    public void PacksAndOnlineUpdates_AreShownOnTheImagesTheyReach() => UiThread.Run(async () =>
    {
        using var host = new TestHost();
        var page = host.Get<BootImageViewModel>();
        var preset = host.Session.Preset;
        preset.Drivers.Packs.Add(new DriverPackReference { Model = "Latitude 5550", Targets = ImageTargets.All });
        preset.Drivers.Packs.Add(new DriverPackReference { Model = "Latitude 5440", Targets = ImageTargets.All, Enabled = false });
        preset.Updates.Online.Enabled = true;
        await page.OnActivatedAsync();

        // Une image non traitée ne reçoit ni le pack, ignoré, ni les mises à jour en ligne, qui ne la visent pas.
        Assert.All(page.Targets, t => Assert.Equal(("1 pack", "Aucune mise à jour", true), (t.DriversText, t.UpdatesText, t.IsIgnored)));

        foreach (var target in page.Targets)
        {
            target.IsProcessed = true;
        }

        Assert.All(page.Targets, t => Assert.Equal(("1 pack", "Mises à jour en ligne", false), (t.DriversText, t.UpdatesText, t.IsIgnored)));

        preset.Updates.Online.Kinds = [UpdateKind.SafeOS];
        preset.Updates.Packages.Add(new UpdatePackage { Path = "a.msu", Targets = ImageTargets.WinRE });
        preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes", Targets = ImageTargets.WinRE });
        await page.OnActivatedAsync();
        Assert.Equal(["Aucune mise à jour", "Aucune mise à jour", "1 mise à jour, en ligne"], page.Targets.Select(t => t.UpdatesText));
        Assert.Equal("1 source, 1 pack", page.Targets[2].DriversText);
    });

    /// <summary>Toute liste du preset dont les éléments visent des images se voit sur la page.</summary>
    [Fact]
    public void EveryListWithTargets_IsShown() => UiThread.Run(async () =>
    {
        var lists = new[] { typeof(DriverOptions), typeof(UpdateOptions) }
            .SelectMany(o => o.GetProperties().Where(p => p.PropertyType.IsGenericType && p.PropertyType.GetGenericArguments()[0].GetProperty("Targets") is not null))
            .ToList();
        Assert.True(lists.Count >= 3);
        foreach (var list in lists)
        {
            using var host = new TestHost();
            var page = host.Get<BootImageViewModel>();
            var item = Activator.CreateInstance(list.PropertyType.GetGenericArguments()[0])!;
            item.GetType().GetProperty("Targets")!.SetValue(item, ImageTargets.All);
            var preset = host.Session.Preset;
            object options = list.DeclaringType == typeof(DriverOptions) ? preset.Drivers : preset.Updates;
            ((System.Collections.IList)list.GetValue(options)!).Add(item);
            await page.OnActivatedAsync();
            Assert.All(page.Targets, t => Assert.True(t.IsIgnored, list.Name + " n'apparaît pas."));
        }
    });

    [Theory]
    [InlineData(@"D:\ISO\Win11.iso", false)]
    [InlineData(@"D:\Support\Win11", false)]
    [InlineData(@"D:\Images\install.wim", true)]
    [InlineData(@"D:\Images\install.esd", true)]
    [InlineData(null, false)]
    public void ImageFileSource_HasNoBootImage(string? source, bool unavailable)
    {
        using var host = new TestHost();
        var page = host.Get<BootImageViewModel>();
        page.Targets[0].IsProcessed = true;

        host.Session.SourcePath = source;

        Assert.Equal(unavailable, page.IsBootImageUnavailable);
        page.Targets[0].IsProcessed = false;
        Assert.False(page.IsBootImageUnavailable);
    }

    [Fact]
    public void Links_OpenTheOtherPages()
    {
        using var host = new TestHost();
        var page = host.Get<BootImageViewModel>();
        var visited = new List<string>();
        host.Messenger.Register<NavigateToPageNamedRequest>(this, (_, m) => visited.Add(m.PageTypeName));

        page.GoToCommand.Execute("DriversViewModel");
        page.GoToCommand.Execute("UpdatesViewModel");
        page.GoToCommand.Execute(null);
        Assert.Equal(["DriversViewModel", "UpdatesViewModel"], visited);
    }
}
