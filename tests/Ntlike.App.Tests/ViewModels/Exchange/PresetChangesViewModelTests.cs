using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Exchange;
using Ntlike.App.Services.History;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Exchange;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Import;

namespace Ntlike.App.Tests.ViewModels.Exchange;

/// <summary>Fenêtre « Modifications » : ce que le preset change, et « Annuler » sur chaque ligne.</summary>
public sealed class PresetChangesViewModelTests : IDisposable
{
    private readonly ScriptedWindows _windows = new();
    private readonly TestHost _host;

    public PresetChangesViewModelTests() => _host = new TestHost(services => services.AddSingleton<IExchangeWindows>(_windows));

    private Preset Preset => _host.Session.Preset;

    private UndoService Undo => _host.Get<UndoService>();

    public void Dispose() => _host.Dispose();

    private void Show(Action<PresetChangesViewModel> action)
    {
        _windows.Actions.Enqueue(w => action(Assert.IsType<PresetChangesViewModel>(w)));
        _host.Main.Exchange.ShowChangesCommand.Execute(null);
        Assert.Empty(_windows.Actions);
    }

    private static DifferenceRow Row(PresetChangesViewModel window, string path) =>
        window.Differences.Parts.SelectMany(p => p.Rows).Single(r => r.Difference.Path == path);

    [Fact]
    public void ANewPreset_ChangesNothing() => Show(window =>
    {
        Assert.True(window.Differences.IsEmpty);
        Assert.False(window.RevertPageCommand.CanExecute(null));
        Assert.False(window.ShowCommand.CanExecute(null));
        Assert.False(window.HasFile);
    });

    [Fact]
    public void ALine_IsReverted_AlreadyInThePages_AndUndone()
    {
        Preset.Unattend.TimeZone = "UTC";
        Preset.Unattend.ComputerName = "PC-01";
        Preset.Components.RemoveAppx.AddRange(["Contoso.A", "Contoso.B"]);
        _host.Session.MarkDirty();

        Show(window =>
        {
            Assert.Equal(["Composants", "Fichier de réponses"], window.Differences.Parts.Select(p => p.Title).Order());
            window.Differences.RevertCommand!.Execute(Row(window, "components.removeAppx[0]"));
            Assert.Equal(["Contoso.B"], Preset.Components.RemoveAppx);
            Assert.Equal("Contoso.B", window.Differences.SelectedRow?.After);
            window.Differences.RevertCommand!.Execute(Row(window, "unattend.timeZone"));
            Assert.Equal(new Preset().Unattend.TimeZone, Preset.Unattend.TimeZone);
            Assert.Equal("PC-01", Preset.Unattend.ComputerName);
            Assert.Equal(2, window.Differences.Parts.Sum(p => p.Rows.Count));
        });

        Assert.Contains("Retour : ", Undo.UndoText, StringComparison.Ordinal);
        Undo.UndoCommand.Execute(null);
        Assert.Equal("UTC", Preset.Unattend.TimeZone);
        Assert.Equal(["Contoso.B"], Preset.Components.RemoveAppx);
        Undo.UndoCommand.Execute(null);
        Assert.Equal(["Contoso.A", "Contoso.B"], Preset.Components.RemoveAppx);
    }

    [Theory]
    [InlineData(PresetSystem.Windows)]
    [InlineData(PresetSystem.Linux)]
    public void EveryPage_CanBeReverted_UntilNothingIsLeft(PresetSystem system)
    {
        var full = PresetFiller.Full();
        full.System = system;
        var preset = full;
        var window = new PresetChangesViewModel(() => preset, null, (value, _) => preset = value);
        Assert.NotEmpty(window.Differences.Parts);
        for (var left = window.Differences.Parts.Count; left > 0; left--)
        {
            Assert.Equal(left, window.Differences.Parts.Count);
            window.Differences.SelectedPart = window.Differences.Parts[0];
            window.RevertPageCommand.Execute(null);
        }

        Assert.True(window.Differences.IsEmpty);
        Assert.Empty(PresetComparison.Compare(new Preset(), preset, includeHeader: false));
        Assert.Equal((full.Name, full.System), (preset.Name, preset.System));
    }

    [Fact]
    public void ThePageOnlyLosesWhatTheSearchShows()
    {
        Preset.Components.RemoveAppx.AddRange(["Contoso.A", "Contoso.B"]);
        Show(window =>
        {
            window.Differences.SearchText = "Contoso.B";
            window.RevertPageCommand.Execute(null);
        });

        Assert.Equal(["Contoso.A"], Preset.Components.RemoveAppx);
    }

    [Fact]
    public void WhatIsNotSaved_IsShownApart()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-modifications-");
        try
        {
            var path = Path.Combine(folder.FullName, "salle.ntlike.json");
            var saved = new Preset { Name = "Salle" };
            saved.Unattend.TimeZone = "UTC";
            PresetSerializer.SaveFile(path, saved);
            _host.Session.LoadPreset(PresetSerializer.LoadFile(path).Preset, path);
            Preset.Unattend.ComputerName = "PC-01";
            Preset.Name = "Salle 2";
            Show(window =>
            {
                Assert.True(window.HasFile);
                Assert.Equal(2, window.Differences.Parts.Sum(p => p.Rows.Count));
                window.Base = PresetChangesBase.File;
                Assert.Equal(["name", "unattend.computerName"], window.Differences.Parts.SelectMany(p => p.Rows).Select(r => r.Difference.Path).Order());
                window.Differences.RevertCommand!.Execute(Row(window, "name"));
            });

            Assert.Equal(("Salle", "PC-01", "UTC"), (Preset.Name, Preset.Unattend.ComputerName, Preset.Unattend.TimeZone));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void ASetting_IsShownOnItsPage()
    {
        Preset.Registry.Tweaks.Add("privacy.disable-telemetry");
        Preset.Unattend.TimeZone = "UTC";
        string? field = null;
        _host.Main.FieldRequested += (_, label) => field = label;

        Show(window =>
        {
            window.Differences.SelectedRow = Row(window, "registry.tweaks[0]");
            window.ShowCommand.Execute(null);
        });
        var tweaks = Assert.IsType<TweaksViewModel>(_host.Main.SelectedPage);
        Assert.Equal("privacy.disable-telemetry", tweaks.SelectedRow?.Id);

        Show(window =>
        {
            window.Differences.SelectedRow = Row(window, "unattend.timeZone");
            window.ShowCommand.Execute(null);
        });
        Assert.IsType<UnattendViewModel>(_host.Main.SelectedPage);
        Assert.Equal("Fuseau horaire", field);
    }
}
