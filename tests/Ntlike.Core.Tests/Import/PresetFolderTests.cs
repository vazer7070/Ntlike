using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Import;

public sealed class PresetFolderTests
{
    /// <summary>Tout chemin que la vérification dit relatif au preset est rendu absolu ; ceux de <c>{output}</c> restent.</summary>
    [Theory]
    [InlineData(PresetSystem.Windows)]
    [InlineData(PresetSystem.Linux)]
    public void EveryRelativePath_KeepsItsFile(PresetSystem system)
    {
        var preset = PresetFiller.Full(text: p => p.EndsWith(".content", StringComparison.Ordinal) ? string.Empty : "dossier/fichier.deb");
        preset.System = system;
        var before = Relative(preset);
        Assert.True(before.Count > 10, $"{before.Count}");
        var saved = PresetSerializer.Save(preset);
        var kept = PresetFolder.Keep(preset, @"D:\Parc", null);
        Assert.All(Relative(kept), i => Assert.Contains("output", i.Path, StringComparison.Ordinal));
        Assert.Equal(saved, PresetSerializer.Save(preset));

        static List<ValidationIssue> Relative(Preset preset) => PresetValidator.Validate(preset).Where(i => i.Code == "NTL-PRESET-028").ToList();
    }

    [Fact]
    public void Names_AreNotPaths()
    {
        var preset = new Preset
        {
            Drivers = { Sources = [new() { Path = @"{preset}\Pilotes" }, new() { Path = "Autres" }, new() { Path = @"E:\Pilotes" }] },
            Settings = { Files = [new() { Source = "%USERPROFILE%\\a.txt", Destination = @"Windows\a.txt" }] },
            PostSetup =
            {
                Software = [new() { Name = "Agent", Source = "https://exemple.test/agent.msi" }],
                Scripts = [new() { Name = "Copie", Content = @"copy ""{PRESET}\a.txt"" C:\" }],
            },
            Output = { IsoPath = @"{output}\image.iso" },
            Linux =
            {
                Kernel = { Install = ["linux-generic", "./noyau.deb"] },
                Repositories = { Add = [new() { Name = "a", Url = "http://exemple.test/a", Key = "cles/a.asc" }, new() { Name = "b", Url = "ppa:exemple/b" }] },
                Software = { Items = [new() { Name = "nginx", Source = "nginx" }, new() { Name = "outil", Source = "outil.deb" }] },
                Desktop = { Wallpaper = "/usr/share/backgrounds/a.png", Shortcuts = [new() { Name = "a", Icon = "firefox" }, new() { Name = "b", Icon = "icones/b.png" }] },
            },
        };
        var kept = PresetFolder.Keep(preset, "D:\\Parc\\", @"D:\Atelier");
        Assert.Equal([@"D:\Parc\Pilotes", @"D:\Parc\Autres", @"E:\Pilotes"], kept.Drivers.Sources.Select(s => s.Path));
        Assert.Equal(("%USERPROFILE%\\a.txt", @"Windows\a.txt"), (kept.Settings.Files[0].Source, kept.Settings.Files[0].Destination));
        Assert.Equal("https://exemple.test/agent.msi", kept.PostSetup.Software[0].Source);
        Assert.Equal(@"copy ""D:\Parc\a.txt"" C:\", kept.PostSetup.Scripts[0].Content);
        Assert.Equal(@"{output}\image.iso", kept.Output.IsoPath);
        Assert.Equal(["linux-generic", @"D:\Parc\./noyau.deb"], kept.Linux.Kernel.Install);
        Assert.Equal([("http://exemple.test/a", @"D:\Parc\cles/a.asc"), ("ppa:exemple/b", null)], kept.Linux.Repositories.Add.Select(r => (r.Url, r.Key)));
        Assert.Equal(["nginx", @"D:\Parc\outil.deb"], kept.Linux.Software.Items.Select(i => i.Source));
        Assert.Equal(("/usr/share/backgrounds/a.png", "firefox", @"D:\Parc\icones/b.png"), (kept.Linux.Desktop.Wallpaper, kept.Linux.Desktop.Shortcuts[0].Icon, kept.Linux.Desktop.Shortcuts[1].Icon));
        Assert.Same(preset, PresetFolder.Keep(preset, @"D:\Parc", @"d:\parc\"));
    }
}
