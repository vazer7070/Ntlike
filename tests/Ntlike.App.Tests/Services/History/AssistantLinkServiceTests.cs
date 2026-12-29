using Ntlike.App.Services;
using Ntlike.App.Services.History;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Assistants;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.Services.History;

public sealed class AssistantLinkServiceTests
{
    [Fact]
    public async Task AChange_IsSeenAndUndone_ByTheAssistantOrByThePerson()
    {
        using var host = new TestHost();
        var (link, undo) = (host.Get<AssistantLinkService>(), host.Get<UndoService>());
        var reloads = 0;
        host.Session.PresetReplaced += (_, _) => reloads++;
        var read = await link.AnswerAsync(new(PresetLinkAction.Read));

        var changed = await link.AnswerAsync(Replace(read, "Parc A", "renomme"));

        Assert.Null(changed.Error);
        Assert.True(changed.IsModified);
        Assert.Equal("Parc A", host.Session.Preset.Name);
        Assert.Equal("Annuler « Assistant : renomme » (Ctrl+Z)", undo.UndoText);
        Assert.True(reloads > 0);

        var second = await link.AnswerAsync(Replace(changed, "Parc B", null));
        Assert.Equal(changed.Version, (await link.AnswerAsync(new(PresetLinkAction.Undo))).Version);
        Assert.NotEqual(changed.Version, second.Version);
        undo.Undo();
        Assert.Equal(read.Version, (await link.AnswerAsync(new(PresetLinkAction.Read))).Version);
    }

    [Fact]
    public async Task WhatThePersonChanged_IsNeitherLostNorUndone()
    {
        using var host = new TestHost();
        var link = host.Get<AssistantLinkService>();
        var read = await link.AnswerAsync(new(PresetLinkAction.Read));
        await link.AnswerAsync(Replace(read, "Parc A", null));
        read = await link.AnswerAsync(new(PresetLinkAction.Read));

        host.Session.Preset.Description = "Saisie de la personne";
        host.Session.MarkDirty();

        Assert.Contains("a changé", (await link.AnswerAsync(Replace(read, "Parc B", null))).Error);
        Assert.Contains("ne vient pas", (await link.AnswerAsync(new(PresetLinkAction.Undo))).Error);
        Assert.Equal(("Parc A", "Saisie de la personne"), (host.Session.Preset.Name, host.Session.Preset.Description));
        Assert.NotNull((await link.AnswerAsync(new(PresetLinkAction.Replace) { Version = (await link.AnswerAsync(new(PresetLinkAction.Read))).Version, Content = "{" })).Error);
    }

    [Fact]
    public async Task TheWindow_AnswersThroughItsPipe_UntilItCloses()
    {
        using var host = new TestHost();
        var name = "ntlike-test-" + Guid.NewGuid().ToString("N")[..12];
        host.Session.Preset.Name = "Ouvert";
        var serving = host.Get<AssistantLinkService>().Start(name);

        PresetLinkAnswer? answer = null;
        for (var i = 0; answer is null && i < 100; i++)
        {
            answer = (await PresetLink.SendToAllAsync(new(PresetLinkAction.Read), name)).SingleOrDefault()?.Answer;
            await Task.Delay(answer is null ? 50 : 0);
        }

        Assert.Equal("Ouvert", PresetSerializer.Load(answer!.Content!).Preset.Name);
        Assert.Empty(await host.Get<AppLifetime>().ShutdownAsync(TimeSpan.FromSeconds(20)));
        Assert.True(serving.IsCompletedSuccessfully);
        Assert.Empty(await PresetLink.SendToAllAsync(new(PresetLinkAction.Read), name));
    }

    /// <summary>Un droit retiré par la ligne de commande ne revient pas quand la fenêtre enregistre ses réglages.</summary>
    [Fact]
    public void TheRightsOfAssistants_AreKeptAsTheFileHasThem()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-reglages-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            var (store, access) = (new JsonAppSettingsStore(path), new AssistantAccessFile(path));
            access.Save(new() { Name = "Bureau", AllowChanges = true });
            var settings = store.Load();
            settings.AdkRoot = "D:\\ADK";

            store.Save(settings);
            Assert.True(access.Find("Bureau")!.AllowChanges);

            access.Remove("Bureau");
            store.Save(settings);
            Assert.Empty(access.Load());
            Assert.Equal("D:\\ADK", store.Load().AdkRoot);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static PresetLinkRequest Replace(PresetLinkAnswer read, string newName, string? name)
    {
        var preset = PresetSerializer.Load(read.Content!).Preset;
        preset.Name = newName;
        return new(PresetLinkAction.Replace) { Content = PresetSerializer.Save(preset), Version = read.Version, Name = name };
    }
}
