using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.History;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Import;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.Services.History;

public sealed class UndoServiceTests : IDisposable
{
    private readonly LaterDispatcher _dispatcher = new();
    private readonly TestHost _host;
    private readonly string _directory = Directory.CreateTempSubdirectory("ntlike-tests-").FullName;

    public UndoServiceTests() => _host = new TestHost(s => s.AddSingleton<IUiDispatcher>(_dispatcher));

    private ProjectSession Session => _host.Session;

    private UndoService Undo => _host.Main.Undo;

    public void Dispose()
    {
        _host.Dispose();
        TestFolder.Delete(_directory);
    }

    [Fact]
    public void OneCommand_IsOneEdit_WhateverThePagesWrite()
    {
        _ = _host.Main;
        Remove("Microsoft.BingNews");
        Remove("Microsoft.BingWeather");
        _dispatcher.Run();
        Assert.Equal("Annuler « 2 retraits » (Ctrl+Z)", Undo.UndoText);
        Undo.Undo();
        Assert.Empty(Session.Preset.Components.RemoveAppx);
        Assert.False(Undo.UndoCommand.CanExecute(null));
        Assert.Equal("Rétablir « 2 retraits » (Ctrl+Y)", Undo.RedoText);
        Undo.Redo();
        Assert.Equal(2, Session.Preset.Components.RemoveAppx.Count);
    }

    [Fact]
    public void Undo_TakesWhatIsNotNotedYet()
    {
        _ = _host.Main;
        Remove("a");
        _dispatcher.Run();
        Remove("b");
        Assert.True(Undo.UndoCommand.CanExecute(null));
        Undo.Undo();
        Assert.Equal(["a"], Session.Preset.Components.RemoveAppx);
    }

    [Fact]
    public void TypingInAField_IsOneEdit_UntilTheFocusLeaves()
    {
        _ = _host.Main;
        Undo.Field = new object();
        foreach (var name in new[] { "P", "PC", "PC1" })
        {
            Name(name);
        }

        Undo.Field = new object();
        Name("PC2");
        Undo.Undo();
        Assert.Equal("PC1", Session.Preset.Unattend.ComputerName);
        Undo.Undo();
        Assert.Null(Session.Preset.Unattend.ComputerName);

        void Name(string value)
        {
            Session.Preset.Unattend.ComputerName = value;
            Session.MarkDirty();
            _dispatcher.Run();
        }
    }

    [Fact]
    public void Saving_KeepsTheEdits_AndTheSavedStateIsNotDirty()
    {
        var file = Path.Combine(_directory, "p.ntlike.json");
        _host.Dialogs.FilesToSave.Enqueue(file);
        var main = _host.Main;
        Remove("a");
        Assert.True(_host.Get<PresetDocumentService>().Save());
        Remove("b");
        _dispatcher.Run();
        Assert.True(Session.IsDirty);
        Undo.Undo();
        Assert.False(Session.IsDirty);
        Assert.NotNull(Session.Preset.ModifiedAt);
        Assert.Equal(file, Session.PresetPath);
        Undo.Undo();
        Assert.True(Session.IsDirty);
        Assert.NotNull(Session.Preset.ModifiedAt);
        Undo.Redo();
        Assert.False(Session.IsDirty);

        main.OpenPresetFile(file);
        Assert.Null(Undo.UndoText);
        Assert.Null(Undo.RedoText);
    }

    [Fact]
    public void ConvertedPreset_StaysToBeSaved()
    {
        _ = _host.Main;
        Session.LoadPreset(new Preset(), "ancien.ntlike.json");
        Session.MarkDirty();
        _dispatcher.Run();
        Assert.Null(Undo.UndoText);
        Remove("a");
        Undo.Undo();
        Assert.True(Session.IsDirty);
    }

    [Fact]
    public void Import_IsUndone()
    {
        _ = _host.Main;
        Session.Preset.Name = "avant";
        Session.MarkDirty();
        _dispatcher.Run();
        _host.Get<PresetDocumentService>().ReplaceContent(new Preset { Name = "importé" }, "Import : parc.xml");
        _dispatcher.Run();
        Assert.Equal("Annuler « Import : parc.xml » (Ctrl+Z)", Undo.UndoText);
        Undo.Undo();
        Assert.Equal("avant", Session.Preset.Name);
        Assert.Equal("avant", _host.Main.PresetName);
    }

    [Fact]
    public void UndoShowsThePageOfTheChange_UnlessItIsOpen()
    {
        var main = _host.Main;
        Session.Preset.Unattend.TimeZone = "UTC";
        Session.MarkDirty();
        _dispatcher.Run();
        _host.Messenger.Send(new NavigateToPageNamedRequest("ServicesViewModel"));
        Undo.Undo();
        Assert.IsType<UnattendViewModel>(main.SelectedPage);
        Undo.Redo();
        Assert.IsType<UnattendViewModel>(main.SelectedPage);
    }

    /// <summary>
    /// Toutes les pages ouvertes, un preset où tout est rempli : recharger ses valeurs ne doit rien écrire, sinon « Rétablir »
    /// serait perdu.
    /// </summary>
    [Theory]
    [InlineData(PresetSystem.Windows, true)]
    [InlineData(PresetSystem.Linux, true)]
    [InlineData(PresetSystem.Windows, false)]
    [InlineData(PresetSystem.Linux, false)]
    public async Task ReloadingPages_ChangesNothing(PresetSystem system, bool isFull)
    {
        var preset = isFull ? PresetFiller.Full() : new Preset();
        preset.System = system;
        var main = _host.Main;
        Session.LoadPreset(preset, null);
        _dispatcher.Run();
        foreach (var page in main.VisiblePages.ToList())
        {
            await page.OnActivatedAsync();
            _dispatcher.Run();
            Assert.True(Undo.UndoText is null, $"{page.Title} : {Undo.UndoText}");
        }

        var before = PresetSnapshot.Of(Session.Preset);
        Session.Preset.Name = "changé";
        Remove("Un.Autre");
        _dispatcher.Run();
        var after = PresetSnapshot.Of(Session.Preset);
        for (var i = 0; i < 3; i++)
        {
            Undo.Undo();
            _dispatcher.Run();
            Assert.Empty(PresetSnapshot.Of(Session.Preset).ChangesSince(before));
            Undo.Redo();
            _dispatcher.Run();
            Assert.Empty(PresetSnapshot.Of(Session.Preset).ChangesSince(after));
        }
    }

    private void Remove(string app)
    {
        Session.Preset.Components.RemoveAppx.Add(app);
        Session.MarkDirty();
    }

    /// <summary>File d'attente de l'interface, vidée par le test.</summary>
    private sealed class LaterDispatcher : IUiDispatcher
    {
        private readonly Queue<Action> _later = new();

        public bool CheckAccess() => true;

        public void Post(Action action) => action();

        public void PostLater(Action action) => _later.Enqueue(action);

        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        public void Run()
        {
            while (_later.TryDequeue(out var action))
            {
                action();
            }
        }
    }
}
