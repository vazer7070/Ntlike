using Ntlike.Core.Conversion;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Execution;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Conversion;

/// <summary>Liste des constructions, partagée par la fenêtre et la ligne de commande.</summary>
public sealed class BuildQueueTests : IDisposable
{
    private readonly TempDirectory _root = new("ntlike-liste-");

    public void Dispose() => _root.Dispose();

    private BuildQueue Queue() => new(_root.Combine("reglages/constructions.json"));

    private static BuildQueueItem Item(string name = "Poste") => new() { Preset = @"D:\poste.ntlike.json", Name = name, Source = @"D:\Win11.iso", Editions = [new(6, "Windows 11 Pro", "Professional")] };

    [Fact]
    public void Add_GivesEachBuildItsOwnWorkspace()
    {
        var queue = Queue();
        Assert.Empty(queue.Load());

        var first = queue.Add(Item(), @"C:\NTLike");
        var second = queue.Add(Item(), @"C:\NTLike");
        var linux = queue.Add(Item("Ubuntu : poste"), "/home/admin/NTLike");

        Assert.Equal(["1", "2", "3"], queue.Load().Select(i => i.Id));
        Assert.Equal((@"C:\NTLike\Liste\Poste", @"C:\NTLike\Liste\Poste 2"), (first.Workspace, second.Workspace));
        Assert.StartsWith("/home/admin/NTLike/Liste/Ubuntu", linux.Workspace, StringComparison.Ordinal);
        Assert.Equal("Windows 11 Pro", Queue().Load()[0].EditionsText);
    }

    [Fact]
    public void Add_LeavesTheResultOfARemovedBuild()
    {
        var root = _root.Combine("espace");
        var queue = Queue();
        var first = queue.Add(Item(), root);
        Assert.Equal(root.Replace('\\', '/') + "/Liste/Poste", first.Workspace.Replace('\\', '/'));

        // Un journal seul ne garde pas le dossier ; un résultat, si.
        Directory.CreateDirectory(Path.Combine(first.Workspace, "Logs"));
        File.WriteAllText(Path.Combine(first.Workspace, "Logs", "a.log"), "x");
        Directory.CreateDirectory(Path.Combine(first.Workspace, "Output"));
        queue.Remove(["1"]);
        Assert.Equal(first.Workspace, queue.Add(Item(), root).Workspace);
        File.WriteAllText(Path.Combine(first.Workspace, "Output", "poste.iso"), "x");
        queue.Remove(["1"]);

        Assert.Equal(first.Workspace + " 2", queue.Add(Item(), root).Workspace);

        // Refaite, elle garde le sien.
        queue.Update("1", i => i.State = BuildQueueState.Succeeded);
        queue.Reset(["1"]);
        Assert.Equal(first.Workspace + " 2", queue.Next()!.Workspace);
    }

    [Fact]
    public void Order_IsTheirs()
    {
        var queue = Queue();
        foreach (var name in new[] { "A", "B", "C" })
        {
            queue.Add(Item(name), @"C:\NTLike");
        }

        queue.Move("3", -1);
        queue.Move("1", -1);
        queue.Update("1", i => i.State = BuildQueueState.Failed);
        Assert.Equal(["A", "C", "B"], queue.Load().Select(i => i.Name));
        Assert.Equal("C", queue.Next()!.Name);

        queue.Remove(["3", "9"]);
        Assert.Equal("B", queue.Next()!.Name);
        Assert.Equal("3", queue.Add(Item("D"), @"C:\NTLike").Id);
    }

    [Fact]
    public async Task Changes_FromTwoProgramsAreAllKept()
    {
        await Task.WhenAll(Enumerable.Range(0, 20).Select(n => Task.Run(() => Queue().Add(Item($"P{n}"), @"C:\NTLike"))));

        var items = Queue().Load();
        Assert.Equal(20, items.Select(i => i.Id).Distinct().Count());
        Assert.Equal(["constructions.json", "constructions.json.verrou"], Directory.GetFiles(_root.Combine("reglages")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Run_BelongsToOneProgram()
    {
        var queue = Queue();
        queue.Add(Item("A"), @"C:\NTLike");
        queue.Update("1", i => i.State = BuildQueueState.Running);

        using (var run = queue.TryRun())
        {
            Assert.NotNull(run);
            Assert.Null(Queue().TryRun());
            Assert.Equal(BuildQueueState.Cancelled, queue.Load()[0].State);
            Assert.Null(queue.Next());
        }

        queue.Reset(["1"]);
        Assert.Equal(("A", null), (queue.Next()!.Name, queue.Next()!.Error));
        using var again = Queue().TryRun();
        Assert.NotNull(again);
    }

    [Fact]
    public void DamagedFile_IsNotErased()
    {
        Directory.CreateDirectory(_root.Combine("reglages"));
        File.WriteAllText(_root.Combine("reglages/constructions.json"), "[{");

        Assert.Throws<InvalidDataException>(() => Queue().Add(Item(), @"C:\NTLike"));
        Assert.Equal("[{", File.ReadAllText(_root.Combine("reglages/constructions.json")));
    }

    [Fact]
    public void FilesWrittenTwice_AreNamed()
    {
        var queue = Queue();
        var item = Item();
        item.Iso = @"D:\ISO\poste.iso";
        queue.Add(item, @"C:\NTLike");
        queue.Add(item, @"C:\NTLike");
        queue.Add(Item("Autre"), @"C:\NTLike");

        var (path, ids) = Assert.Single(BuildQueue.FindShared(queue.Load(), _ => new Preset(), _ => null));
        Assert.Equal(@"D:\ISO\poste.iso", path);
        Assert.Equal(["1", "2"], ids);
    }

    [Fact]
    public void FilesOfALinuxImage_WrittenTwice_AreNamed()
    {
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Output.Iso.Path = @"D:\ISO\ubuntu.iso";
        BuildQueueItem[] items = [new() { Id = "1", Source = "a.iso", Workspace = @"C:\A" }, new() { Id = "2", Source = "a.iso", Workspace = @"C:\B" }];

        var (path, ids) = Assert.Single(BuildQueue.FindShared(items, _ => preset, _ => LinuxSamples.UbuntuServer()));
        Assert.Equal((@"D:\ISO\ubuntu.iso", 2), (path, ids.Count));

        // Une image qui ne se lit pas : rien n'est annoncé, sa construction dira pourquoi.
        Assert.Empty(BuildQueue.FindShared(items, _ => preset, _ => null));
    }

    [Fact]
    public void ChosenVariants_ReplaceThoseOfThePreset()
    {
        var image = LinuxSamples.UbuntuServer();
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Image.Variants.Add(image.Variants[0].Id);
        preset.Linux.Output.Iso.Enabled = false;
        preset.Linux.Output.Disk.Enabled = true;
        var item = new BuildQueueItem { Source = "a.iso", Workspace = @"C:\A" };

        Assert.Empty(item.ChooseVariants(preset, image));
        Assert.Equal([image.Variants[0].Id], preset.Linux.Image.Variants);
        Assert.Single(item.OutputsOf(preset, image));

        // Par numéro ou par nom, comme « ntlike queue add --index » ; le preset donné ne change pas.
        item.Variants.AddRange(["2", image.Variants[0].Id]);
        Assert.Equal(2, item.OutputsOf(preset, image).Count);
        Assert.Equal([image.Variants[0].Id], preset.Linux.Image.Variants);

        Assert.Empty(item.ChooseVariants(preset, image));
        Assert.Equal([image.Variants[1].Id, image.Variants[0].Id], preset.Linux.Image.Variants);

        item.Variants.Add("absente");
        Assert.Equal(["absente"], item.ChooseVariants(preset, image));
        Assert.Empty(item.OutputsOf(preset, image));
    }

    [Fact]
    public void Editions_AreFoundByNameWhenTheirNumberChanged()
    {
        WimImageInfo[] images = [Image(1, "Famille", "Core"), Image(2, "Pro", "Professional"), Image(3, "Atelier", "Enterprise")];

        Assert.Equal(2, EditionMatch.Find(images, 2, "Pro", "Professional"));
        Assert.Equal(2, EditionMatch.Find(images, 6, "Pro", "Professional"));
        Assert.Equal(3, EditionMatch.Find(images, 3, "Entreprise", "Enterprise"));
        Assert.Equal(1, EditionMatch.Find(images, 1, null, null));
        Assert.Null(EditionMatch.Find(images, 3, "Éducation", "Education"));

        var item = new BuildQueueItem { Editions = [new(6, "Pro", "Professional"), new(9, "Éducation")] };
        Assert.Equal([2], item.FindIndexes(images, out var missing));
        Assert.Equal("Éducation", Assert.Single(missing).Name);

        static WimImageInfo Image(int index, string name, string edition) => new() { Index = index, Name = name, EditionId = edition };
    }

    [Fact]
    public void Editions_that_show_the_same_name_are_told_apart_by_the_name_written_in_the_image()
    {
        WimImageInfo[] images = [Image(1, "Windows 11 Home", "Windows 11 Famille"), Image(2, "Windows 11 Pro"), Image(3, "Poste atelier")];

        // Mise en liste avec le numéro 2, avant qu'une édition s'ajoute en tête de l'image.
        var chosen = BuildQueueEdition.Of(Image(2, "Poste atelier"));
        Assert.Equal([3], new BuildQueueItem { Editions = [chosen] }.Copy().FindIndexes(images, out var missing));
        Assert.Empty(missing);

        // Les deux noms, dont l'un que l'image n'a plus : le nom montré, puis l'identifiant d'édition.
        Assert.Equal(1, EditionMatch.Find(images, 4, "Windows 11 Famille", "Professional", "Poste d'accueil"));

        // Un nom de l'image répété : le même numéro d'abord.
        Assert.Equal(3, EditionMatch.Find([.. images.Take(2), Image(3, "Windows 11 Pro")], 3, "Windows 11 Professionnel", "Professional", "Windows 11 Pro"));

        // Une liste plus ancienne n'a que le nom montré.
        Assert.Equal(2, EditionMatch.Find(images, 2, "Windows 11 Professionnel", "Professional"));

        static WimImageInfo Image(int index, string written, string shown = "Windows 11 Professionnel") =>
            new() { Index = index, Name = shown, ImageName = written == shown ? null : written, EditionId = "Professional" };
    }
}
