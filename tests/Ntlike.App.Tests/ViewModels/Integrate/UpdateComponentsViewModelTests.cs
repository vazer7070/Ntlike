using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Integrate;

/// <summary>Onglet « Composants » de la page Mises à jour, éditions d'un paquet, support terminé.</summary>
public sealed class UpdateComponentsViewModelTests : IDisposable
{
    private readonly IntegrateHost _host = new();
    private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("ntlike-travail-");

    private UpdateOptions Updates => _host.Session.Preset.Updates;

    public void Dispose()
    {
        _host.Dispose();
        _workspace.Delete(recursive: true);
    }

    private async Task<UpdatesViewModel> OpenAsync()
    {
        _host.Session.Settings.WorkspaceRoot = _workspace.FullName;
        var page = _host.Page<UpdatesViewModel>();
        page.AnalysisDelay = TimeSpan.Zero;
        await page.OnActivatedAsync();
        await page.Extras.Reading;
        return page;
    }

    [Fact]
    public void EachChoice_GoesToThePreset_AndNothingIsChosenByDefault() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        var extras = page.Extras;
        Assert.All(extras.Components, c => Assert.False(c.IsChecked));
        Assert.False(extras.DefenderInImage || extras.DefenderAtFirstStart || extras.KeepServicedImage || page.ResetBaseAtFirstStart || _host.Session.IsDirty);

        extras.Components.Single(c => c.Label == "PowerShell 7").IsChecked = true;
        extras.Components[0].IsChecked = true;
        Assert.Equal([WindowsComponent.AppInstaller, WindowsComponent.PowerShell], Updates.Components);
        Assert.True(_host.Session.IsDirty);
        Assert.Equal("dans l'image", extras.Components[0].Place);
        extras.Components[0].IsChecked = false;
        Assert.Equal([WindowsComponent.PowerShell], Updates.Components);

        extras.DefenderInImage = true;
        extras.DefenderAtFirstStart = true;
        extras.KeepServicedImage = true;
        page.ResetBaseAtFirstStart = true;
        Assert.True(Updates is { KeepServicedImage: true, ResetBaseAtFirstStart: true, Defender: { InImage: true, AtFirstStart: true, Kit: null, Installer: null } });
    });

    [Fact]
    public void AnotherPreset_IsShown() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        var preset = new Preset();
        preset.Updates.Components.Add(WindowsComponent.Terminal);
        preset.Updates.Defender.InImage = true;
        preset.Updates.Defender.Kit = @"D:\kit.zip";
        _host.Session.LoadPreset(preset, IntegrateHost.PresetPath);

        Assert.Equal(["Terminal Windows"], page.Extras.Components.Where(c => c.IsChecked).Select(c => c.Label));
        Assert.True(page.Extras.DefenderInImage);
        Assert.Equal(@"D:\kit.zip", page.Extras.Kit.Text);
        Assert.False(_host.Session.IsDirty);
    });

    [Fact]
    public void KeptFiles_AreShown_ThenDeletedAfterConfirmation() => UiThread.Run(async () =>
    {
        var folder = _workspace.CreateSubdirectory("Images").CreateSubdirectory("Gardees").FullName;
        var kept = Path.Combine(folder, $"poste-6-{new string('a', 32)}.wim");
        await File.WriteAllBytesAsync(kept, new byte[2_000_000]);
        var extras = (await OpenAsync()).Extras;
        Assert.StartsWith("Éditions gardées 2 Mo", extras.StorageText);

        _host.Dialogs.ConfirmAnswer = false;
        await extras.ClearCommand.ExecuteAsync(null);
        Assert.True(File.Exists(kept));

        _host.Dialogs.ConfirmAnswer = true;
        await extras.ClearCommand.ExecuteAsync(null);
        await extras.Reading;
        Assert.False(File.Exists(kept));
        Assert.Null(extras.StorageText);
        Assert.False(extras.ClearCommand.CanExecute(null));
    });

    [Fact]
    public void TheEditionsOfAPackage_AreWrittenWhenTheyAreCorrect() => UiThread.Run(async () =>
    {
        Updates.Packages.Add(new UpdatePackage { Path = @"D:\MAJ\a.msu" });
        var page = await OpenAsync();
        var item = page.Packages.Single();
        Assert.Equal(("Toutes", string.Empty), (item.Editions, item.EditionsText));

        item.EditionsText = "6; Enterprise* ";
        Assert.Equal(["6", "Enterprise*"], item.Model.Editions);
        Assert.Equal("6, Enterprise*", item.Editions);

        item.EditionsText = "6, Windows 11 Pro";
        Assert.NotNull(item.EditionsError);
        Assert.Equal(["6", "Enterprise*"], item.Model.Editions);

        item.EditionsText = string.Empty;
        Assert.Null(item.EditionsError);
        Assert.Empty(item.Model.Editions);
    });

    [Fact]
    public void AnEndedSupport_IsShown() => UiThread.Run(async () =>
    {
        _host.WithEdition();
        var online = (await OpenAsync()).Online;
        online.Time = new Fixed(new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero));
        Assert.Null(online.SupportText);
        (_host.Session.SelectedEdition!.Build, _host.Session.SelectedEdition.InstalledBuild) = (19041, 19045);
        Assert.Contains("(ESU) ne s'intègrent pas à une image", online.SupportText);
        Assert.Contains("14/10/2025", online.SupportAdvice);
    });

    private sealed class Fixed(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
