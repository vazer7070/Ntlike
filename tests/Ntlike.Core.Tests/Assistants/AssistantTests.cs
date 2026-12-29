using Ntlike.Core.Assistants;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Execution;

namespace Ntlike.Core.Tests.Assistants;

public class AssistantTests
{
    [Fact]
    public void Access_KeepsTheOtherSettingsOfTheFile()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.FullName, "settings.json");
        File.WriteAllText(path, """{ "theme": "dark", "recent": [1, 2] }""");
        var access = new AssistantAccessFile(path);

        Assert.Empty(access.Load());
        access.Save(new() { Name = "Bureau", AllowChanges = true });
        access.Save(new() { Name = "BUREAU", ShowNames = true });

        var found = Assert.Single(access.Load());
        Assert.Equal((false, true), (found.AllowChanges, found.ShowNames));
        Assert.Contains("dark", File.ReadAllText(path));
        Assert.True(access.Remove("bureau"));
        Assert.False(access.Remove("bureau"));
        Assert.Contains("recent", File.ReadAllText(path));
    }

    [Fact]
    public async Task Link_CarriesARequestAndItsAnswer_AndSaysWhenNoWindowIsOpen()
    {
        var name = "ntlike-test-" + Guid.NewGuid().ToString("N")[..12];
        Assert.Empty(await PresetLink.SendToAllAsync(new(PresetLinkAction.Read), name));

        using var closed = new CancellationTokenSource();
        var serving = PresetLink.ServeAsync(r => Task.FromResult(PresetLinkAnswer.Of(new Preset { Name = r.Name ?? string.Empty }, "a.json", isModified: true)), name, closed.Token);
        for (var i = 0; i < 20; i++)
        {
            var answer = Assert.Single(await PresetLink.SendToAllAsync(new(PresetLinkAction.Read) { Name = $"é{i}" }, name)).Answer!;
            Assert.Equal($"é{i}", PresetSerializer.Load(answer.Content!).Preset.Name);
            Assert.True(answer.IsModified);
        }

        await closed.CancelAsync();
        await serving;
    }

    /// <summary>Une deuxième fenêtre a son canal, et une fenêtre qui refuse n'est pas une fenêtre fermée.</summary>
    [Fact]
    public async Task Link_FindsEveryWindow_EvenOneThatDoesNotAnswer()
    {
        var name = "ntlike-test-" + Guid.NewGuid().ToString("N")[..12];
        using var closed = new CancellationTokenSource();
        Task[] serving =
        [
            Serve("a"),
            Serve("b"),
            PresetLink.ServeAsync(_ => throw new IOException(), name, closed.Token),
        ];

        var windows = await PresetLink.SendToAllAsync(new(PresetLinkAction.Read), name);

        Assert.Equal(["a", "b"], windows.Where(w => w.Answer is not null).Select(w => w.Answer!.File).Order());
        Assert.Single(windows, w => w.Answer is null);
        foreach (var window in windows.Where(w => w.Answer is not null))
        {
            Assert.Equal(window.Answer!.File, (await PresetLink.SendAsync(new(PresetLinkAction.Read), window.Pipe))!.File);
        }

        await closed.CancelAsync();
        await Task.WhenAll(serving);
        Assert.Empty(await PresetLink.SendToAllAsync(new(PresetLinkAction.Read), name));

        Task Serve(string file) => PresetLink.ServeAsync(_ => Task.FromResult(PresetLinkAnswer.Of(new Preset(), file, isModified: false)), name, closed.Token);
    }

    [Fact]
    public void Schema_GivesAnyPartOfAPreset()
    {
        Assert.Contains("password", PresetSchema.Of("unattend.localAccounts[]")!.ToJsonString());
        Assert.Contains("boolean", PresetSchema.Of("unattend.enabled")!.ToJsonString());
        Assert.Null(PresetSchema.Of("unattend.inconnu"));
        Assert.DoesNotContain("$ref", PresetSchema.Of("unattend.localAccounts[]")!.ToJsonString());
    }
}
