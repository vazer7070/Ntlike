using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Linux.Source;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>Ouverture d'une image Linux et choix de ses systèmes sur la page « Source ».</summary>
public sealed class LinuxSourceTests : IDisposable
{
    private const string Iso = @"D:\ISO\ubuntu-26.04.1-live-server-amd64.iso";

    private readonly TestHost _host;
    private Func<string, LinuxImageInfo?> _read = _ => null;

    public LinuxSourceTests() => _host = new TestHost(s => s.AddSingleton<LinuxImageRead>((path, _, _) => _read(path)));

    private LinuxImageOptions Options => _host.Session.Preset.Linux.Image;

    private LinuxImageChoicesViewModel Page => _host.Get<LinuxImageChoicesViewModel>();

    public void Dispose() => _host.Dispose();

    [Fact]
    public void An_image_opens_from_the_page_and_closes() => UiThread.Run(async () =>
    {
        _read = path => path == Iso ? LinuxSamples.UbuntuServer() : null;
        var page = _host.Get<SourceViewModel>();
        _host.Dialogs.FilesToOpen.Enqueue(Iso);

        await page.ChooseFileCommand.ExecuteAsync(null);

        Assert.Equal(PresetSystem.Linux, _host.Session.Preset.System);
        Assert.Equal(Iso, _host.Session.SourcePath);
        Assert.Equal([Iso], page.RecentSources);
        Assert.True(page.HasSource);
        Assert.Equal("ISO", page.TotalSizeText);
        Assert.Null(page.HostBanner);
        Assert.Equal(
            [("Système", "Ubuntu Server 26.04.1 LTS (resolute)"), ("Architecture", "amd64"), ("Installeur", "Subiquity (autoinstall)"), ("Date", "26/08/2026"), ("Volume", "Ubuntu-Server 26.04.1 LTS amd64")],
            page.Linux.Facts.Select(f => (f.Label, f.Value)));
        Assert.EndsWith("2 systèmes", _host.Main.SourceText, StringComparison.Ordinal);

        await page.CloseSourceCommand.ExecuteAsync(null);

        Assert.Null(_host.Session.LinuxImage);
        Assert.Null(_host.Session.SourcePath);
        Assert.Empty(page.Linux.Facts);
        Assert.Equal(PresetSystem.Linux, _host.Session.Preset.System);
    });

    [Theory]
    [InlineData(true, "Image incomplète : ubuntu-26.04.1-live-server-amd64.iso")]
    [InlineData(false, "Image illisible : ubuntu-26.04.1-live-server-amd64.iso")]
    public void A_damaged_image_is_explained(bool truncated, string expected) => UiThread.Run(async () =>
    {
        _read = _ => throw (truncated ? new EndOfStreamException() : new InvalidDataException("Table abîmée."));

        await _host.Get<SourceViewModel>().OpenPathCommand.ExecuteAsync(Iso);

        Assert.Contains(expected, Assert.Single(_host.Dialogs.Messages).Message, StringComparison.Ordinal);
        Assert.Null(_host.Session.LinuxImage);
        Assert.Equal(PresetSystem.Windows, _host.Session.Preset.System);
    });

    [Fact]
    public void A_cancellation_received_as_the_reading_ends_stops_the_opening() => UiThread.Run(async () =>
    {
        var page = _host.Get<SourceViewModel>();
        _read = _ =>
        {
            page.Operation.CancelCommand.Execute(null);
            return LinuxSamples.UbuntuServer();
        };

        await page.OpenPathCommand.ExecuteAsync(Iso);

        Assert.Null(_host.Session.LinuxImage);
        Assert.Null(_host.Session.SourcePath);
        Assert.Empty(_host.Dialogs.Messages);
        Assert.False(page.Operation.IsRunning);
    });

    [Fact]
    public void Windows_images_are_not_probed() => UiThread.Run(async () =>
    {
        _read = _ => throw new InvalidOperationException();
        Assert.False(LinuxSource.CanRead(@"D:\install.wim"));
        Assert.True(LinuxSource.CanRead(@"D:\sans-extension"));
        _read = _ => throw new FileNotFoundException();
        Assert.Null(await _host.Get<LinuxSource>().ReadAsync(Iso));
    });

    [Fact]
    public void The_command_line_and_a_drop_open_an_image() => UiThread.Run(async () =>
    {
        _read = _ => LinuxSamples.UbuntuServer();

        _host.Main.OpenStartupFile(["poste.wsl"]);
        await _host.Get<SourceViewModel>().OpenPathCommand.ExecutionTask!;
        Assert.NotNull(_host.Session.LinuxImage);
        Assert.IsType<SourceViewModel>(_host.Main.SelectedPage);

        _host.Session.LinuxImage = null;
        _host.Get<HomeViewModel>().Drop([Iso]);
        await _host.Get<SourceViewModel>().OpenPathCommand.ExecutionTask!;
        Assert.NotNull(_host.Session.LinuxImage);
    });

    [Theory]
    [InlineData("*.iso")]
    [InlineData("*.qcow2")]
    [InlineData("*.wsl")]
    [InlineData("*.squashfs")]
    [InlineData("*.wim")]
    public void The_file_filter_shows_every_kind_at_once(string pattern)
    {
        var parts = SourceClassifier.FileFilter.Split('|');
        Assert.Equal(0, parts.Length % 2);
        Assert.Contains(pattern, parts[1].Split(';'));
    }

    [Fact]
    public void Unchecking_a_variant_keeps_the_others()
    {
        Open(LinuxSamples.UbuntuServer());
        Assert.All(Page.Variants, v => Assert.True(v.IsChecked));

        Page.Variants[0].IsChecked = false;
        Assert.Equal(["ubuntu-server"], Options.Variants);
        Assert.True(_host.Session.IsDirty);
        Assert.Equal(["ubuntu-server"], _host.Get<LinuxContents>().Targets.Select(t => t.Id));

        Page.Variants[1].IsChecked = false;
        Assert.Equal([LinuxTargets.None], Options.Variants);
        Assert.Empty(_host.Get<LinuxContents>().Targets);

        Page.Variants[0].IsChecked = true;
        Page.Variants[1].IsChecked = true;
        Assert.Empty(Options.Variants);
    }

    [Fact]
    public void Languages_are_chosen_and_the_last_one_stays()
    {
        Open(LinuxSamples.UbuntuDesktop());
        var count = Page.Languages.Count;
        Assert.Contains(Page.Languages, l => l.Name == "Français");

        foreach (var language in Page.Languages.Where(l => l.Id != "fr").ToList())
        {
            language.IsChecked = false;
        }

        Assert.Equal(["fr"], Options.Languages);
        var french = Page.Languages.Single(l => l.Id == "fr");
        french.IsChecked = false;
        Assert.True(french.IsChecked);
        Assert.Equal(["fr"], Options.Languages);
        Assert.Equal(count, Page.Languages.Count);
        Assert.StartsWith("Retirer les autres (", Page.RemoveOthersText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_choice_the_image_does_not_have_can_be_removed()
    {
        Open(LinuxSamples.UbuntuServer(), o => o.Variants.AddRange(["ubuntu-server", "kubuntu"]));
        var unknown = Assert.Single(Page.Variants, v => !v.IsInImage);
        Assert.True(unknown.IsChecked);

        unknown.IsChecked = false;

        Assert.Equal(["ubuntu-server"], Options.Variants);
        Assert.DoesNotContain(Page.Variants, v => !v.IsInImage);
    }

    [Fact]
    public void Without_an_image_the_choices_are_typed()
    {
        _host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
        Assert.True(Page.IsFree && Page.HasChoices);

        Page.VariantsText = " ubuntu-server ; none, ubuntu-server";
        Page.LanguagesText = "fr";
        Page.ModifyLive = true;

        Assert.Equal(["ubuntu-server", "none"], Options.Variants);
        Assert.Equal(["fr"], Options.Languages);
        Assert.True(Options.ModifyLive);
        Assert.False(_host.Session.Preset.Linux.Image.RemoveOthers);
    }

    [Fact]
    public void The_system_shown_by_the_pages_is_chosen_only_when_there_are_several()
    {
        Open(LinuxSamples.UbuntuServer());
        var picker = Page.Targets;
        Assert.True(picker.IsVisible);
        picker.Target = picker.Targets[1];
        picker.Target = null;
        Assert.Equal("ubuntu-server", _host.Get<LinuxContents>().Target!.Id);

        Page.Variants[0].IsChecked = false;
        Assert.False(picker.IsVisible);

        Open(LinuxSamples.DebianInstaller());
        Assert.False(Page.HasChoices);
    }

    private void Open(LinuxImageInfo image, Action<LinuxImageOptions>? configure = null)
    {
        var preset = new Preset { System = PresetSystem.Linux };
        configure?.Invoke(preset.Linux.Image);
        _host.Session.LoadPreset(preset, null);
        _host.Session.LinuxImage = image;
        _host.Session.SourcePath = Iso;
    }
}
