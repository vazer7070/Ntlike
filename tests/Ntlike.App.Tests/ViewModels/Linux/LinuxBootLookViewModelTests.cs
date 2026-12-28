using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>Images du démarrage, dans la page « Bureau ».</summary>
public sealed class LinuxBootLookViewModelTests
{
    [Fact]
    public void Pictures_and_themes_are_written_and_checked() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        bench.Inputs.AddBytes(@"C:\Presets\fond.bmp", [0x42, 0x4D, .. new byte[12], 40, 0, 0, 0, 0, 5, 0, 0, 0xD0, 2, 0, 0, 1, 0, 24, 0]);
        var page = await bench.OpenAsync<LinuxDesktopViewModel>();
        var look = page.Boot;
        Assert.False(bench.TakeDirty());

        bench.Host.Dialogs.FilesToOpen.Enqueue(@"C:\Presets\fond.bmp");
        look.Background.File.Field.ActionCommand!.Execute(null);
        look.Logo.File.Field.Text = "logo.svg";
        look.MenuTheme.Text = "/usr/share/themes/societe";
        bench.Host.Dialogs.FoldersToOpen.Enqueue(@"C:\Presets\ecran");
        look.SplashThemeFolder.Command.Execute(null);
        Assert.True(bench.TakeDirty());
        await page.Inspection;

        var boot = bench.Linux.Boot;
        Assert.Equal((@"{preset}\fond.bmp", "logo.svg", "/usr/share/themes/societe", @"{preset}\ecran"), (boot.Background, boot.Logo, boot.MenuTheme, boot.SplashTheme));
        Assert.Equal("1280 × 720", look.Background.Caption);
        Assert.Null(look.Background.File.Field.Issue);
        Assert.Equal("Format d'image non lu\u00A0: logo.svg", look.Logo.File.Field.Issue?.Message);
        Assert.Null(look.MenuTheme.Issue);
        Assert.Equal((IssueSeverity.Error, "Fichier introuvable."), (look.SplashTheme.Issue?.Severity, look.SplashTheme.Issue?.Message));

        look.Logo.ClearCommand.Execute(null);
        Assert.Null(boot.Logo);

        bench.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
        Assert.Equal((string.Empty, string.Empty), (look.Background.File.Field.Text, look.SplashTheme.Text));
        Assert.False(bench.TakeDirty());
    });
}
