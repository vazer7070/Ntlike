using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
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
        Assert.Equal(5, page.BypassValues.Count);
        Assert.Contains("BypassTPMCheck = 1", page.BypassValues);
        Assert.EndsWith("LabConfig", page.BypassKey, StringComparison.Ordinal);
    }

    [Fact]
    public void Options_AreReadFromThePreset_AndWrittenAtOnce()
    {
        using var host = new TestHost();
        var page = host.Get<BootImageViewModel>();
        var options = host.Session.Preset.BootImage;
        Assert.False(page.ProcessBootImage);
        Assert.True(page.ProcessWinPE);
        Assert.True(page.ProcessSetup);

        page.ProcessBootImage = true;
        Assert.True(options.Enabled);
        Assert.True(host.Session.IsDirty);

        host.Session.IsDirty = false;
        page.ProcessBootImage = true;
        Assert.False(host.Session.IsDirty);

        page.ProcessWinPE = false;
        page.ProcessSetup = false;
        page.ServiceWinRE = true;
        Assert.False(options.ProcessWinPE);
        Assert.False(options.ProcessSetup);
        Assert.True(options.ServiceWinRE);
        Assert.True(host.Session.IsDirty);
        Assert.True(page.HasNoIndex);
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
        Assert.True(page.ProcessBootImage);
        Assert.True(page.ServiceWinRE);
        Assert.True(page.BypassHardwareRequirements);
        Assert.False(host.Session.IsDirty);
        Assert.All(page.Targets, t => Assert.Equal((1, true), (t.DriverSources, t.IsProcessed)));

        // L'ancien preset n'est plus modifié.
        page.ProcessWinPE = false;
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
        Assert.Contains("Microsoft ne prend pas en charge", Assert.Single(host.Dialogs.Messages).Message);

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
    public async Task Targets_CountEnabledItems_AndSignalIgnoredOnes()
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
        Assert.Equal(("2 sources", "Aucune"), (setup.DriversText, setup.UpdatesText));
        Assert.Equal(("1 retrait", "2 mises à jour"), (winRE.DriversText, winRE.UpdatesText));
        Assert.All(page.Targets, t => Assert.True(t.IsIgnored));
        Assert.Equal("Non traitée : éléments ignorés", setup.StatusText);

        page.ProcessCommand.Execute(winRE);
        page.ProcessCommand.Execute(setup);
        page.ProcessCommand.Execute(winPE);

        Assert.True(preset.BootImage is { Enabled: true, ProcessSetup: true, ProcessWinPE: true, ServiceWinRE: true });
        Assert.All(page.Targets, t => Assert.Equal("Traitée", t.StatusText));
        Assert.True(host.Session.IsDirty);
    }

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
        page.ProcessBootImage = true;

        host.Session.SourcePath = source;

        Assert.Equal(unavailable, page.IsBootImageUnavailable);
        page.ProcessBootImage = false;
        Assert.False(page.IsBootImageUnavailable);
    }

    [Fact]
    public void Links_OpenTheOtherPages_AndNotesFollowThem()
    {
        using var host = new TestHost();
        var page = host.Get<BootImageViewModel>();
        var visited = new List<string>();
        host.Messenger.Register<NavigateToPageNamedRequest>(this, (_, m) => visited.Add(m.PageTypeName));

        page.GoToCommand.Execute("DriversViewModel");
        page.GoToCommand.Execute("UpdatesViewModel");
        page.GoToCommand.Execute(null);
        Assert.Equal(["DriversViewModel", "UpdatesViewModel"], visited);

        Assert.Contains("est reconstruit", page.RebuildText);
        host.Session.Preset.Output.RebuildImage = false;
        Assert.Contains("ne sera pas reconstruit", page.RebuildText);

        host.Session.Preset.Unattend.BypassHardwareRequirements = true;
        Assert.False(page.IsBypassedByAnswerFile);
        host.Session.Preset.Unattend.Enabled = true;
        Assert.True(page.IsBypassedByAnswerFile);
    }
}
