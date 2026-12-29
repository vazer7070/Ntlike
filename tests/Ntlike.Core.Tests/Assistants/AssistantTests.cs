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
        var name = "ntlike-test-" + Guid.NewGuid().ToString("N");
        Assert.Null(await PresetLink.SendAsync(new(PresetLinkAction.Read), name));

        using var closed = new CancellationTokenSource();
        var serving = PresetLink.ServeAsync(r => Task.FromResult(PresetLinkAnswer.Of(new Preset { Name = r.Name ?? string.Empty }, "a.json", isModified: true)), name, closed.Token);
        for (var i = 0; i < 20; i++)
        {
            var answer = await PresetLink.SendAsync(new(PresetLinkAction.Read) { Name = $"é{i}" }, name);
            Assert.Equal($"é{i}", PresetSerializer.Load(answer!.Content!).Preset.Name);
            Assert.True(answer.IsModified);
        }

        await closed.CancelAsync();
        await serving;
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
