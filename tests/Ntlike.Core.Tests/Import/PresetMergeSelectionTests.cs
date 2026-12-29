using System.Collections.Concurrent;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Core.Tests.Import;

public sealed class PresetMergeSelectionTests
{
    private static string Text(Preset preset) => PresetSerializer.Save(preset);

    private static List<PresetMergeItem> Items(Preset current, Preset other, PresetMergeMode mode) =>
        PresetParts.All.Where(p => p.Id != PresetParts.HeaderId).SelectMany(p => PresetMergeSelection.Items(current, other, p.Id, mode)).ToList();

    /// <summary>Tout prendre donne la fusion entière ; ne rien prendre ne change rien ; pour chaque réglage du preset.</summary>
    [Fact]
    public void EveryProperty_CanBeTakenOrLeft()
    {
        var problems = new ConcurrentBag<string>();
        Parallel.ForEach(PresetFiller.Paths.Where(p => !PresetParts.IsHeader(p)), path =>
        {
            var (left, right) = (PresetFiller.With(path, 0), PresetFiller.With(path, 1));
            var part = PresetParts.Of(path).Id;
            foreach (var (current, other, modes) in new (Preset, Preset, PresetMergeMode[])[]
            {
                (new Preset(), left, [PresetMergeMode.Complete]),
                (left, right, [PresetMergeMode.Complete, PresetMergeMode.Replace]),
                (left, new Preset(), [PresetMergeMode.Replace]),
            })
            {
                foreach (var mode in modes)
                {
                    var items = PresetMergeSelection.Items(current, other, part, mode);
                    if (modes.Length > 1 && Text(PresetMergeSelection.Merge(current, other, _ => mode, []).Preset) != Text(current))
                    {
                        problems.Add($"{path} : changé sans choix ({mode})");
                    }

                    var expected = PresetMerger.Merge(current, other, new PresetMergeOptions { Parts = [part], Mode = _ => mode, TakeOther = _ => true });
                    if (Text(PresetMergeSelection.Merge(current, other, _ => mode, items).Preset) != Text(expected.Preset))
                    {
                        problems.Add($"{path} : tout prendre diffère ({mode})");
                    }

                    if (items.Count == 0 && Text(expected.Preset) != Text(current))
                    {
                        problems.Add($"{path} : rien à choisir ({mode})");
                    }
                }
            }
        });
        Assert.True(problems.IsEmpty, string.Join(Environment.NewLine, problems.Take(40)));
    }

    /// <summary>Chaque élément pris seul change le preset, et tous ensemble donnent le tout.</summary>
    [Fact]
    public void EachItem_IsIndependent()
    {
        var full = PresetFiller.Full();
        foreach (var part in PresetParts.All.Where(p => p.Id != PresetParts.HeaderId))
        {
            var items = PresetMergeSelection.Items(new Preset(), full, part.Id, PresetMergeMode.Complete);
            Assert.NotEmpty(items);
            foreach (var item in items)
            {
                var changes = PresetMergeSelection.Merge(new Preset(), full, _ => PresetMergeMode.Complete, [item]).Changes;
                Assert.True(changes.Count > 0 && changes.All(c => c.Path.Split('[')[0] == item.Path.Split('[')[0]), $"{item.Path} : {string.Join(", ", changes)}");
            }
        }
    }

    [Fact]
    public void Choices_AreFollowed()
    {
        var current = new Preset { Unattend = { TimeZone = "UTC", RegisteredOwner = "Moi" }, Components = { RemoveAppx = ["Un", "Deux"] }, Services = { Changes = [new() { Name = "Spooler", StartMode = ServiceStartMode.Manual }] } };
        var other = new Preset { Unattend = { TimeZone = "Tokyo Standard Time", RegisteredOrganization = "Woodgrove" }, Components = { RemoveAppx = ["Trois", "deux", "Quatre"] }, Services = { Changes = [new() { Name = "Autre" }, new() { Name = "Spooler", StartMode = ServiceStartMode.Disabled }] } };

        var complete = Items(current, other, PresetMergeMode.Complete);
        Assert.Equal(["Quatre", "Trois"], complete.Where(i => i.Part.Id == "components").Select(i => i.Item).Order());
        Assert.Equal(["services.changes[1]", "unattend.timeZone"], complete.Where(i => i.IsConflict).Select(i => i.Path).Order(StringComparer.Ordinal));
        var merged = PresetMergeSelection.Merge(current, other, _ => PresetMergeMode.Complete, complete.Where(i => i.Item == "Quatre" || i.IsConflict)).Preset;
        Assert.Equal(["Un", "Deux", "Quatre"], merged.Components.RemoveAppx);
        Assert.Equal(("Tokyo Standard Time", null), (merged.Unattend.TimeZone, merged.Unattend.RegisteredOrganization));
        Assert.Equal(ServiceStartMode.Disabled, Assert.Single(merged.Services.Changes).StartMode);

        var replace = Items(current, other, PresetMergeMode.Replace);
        Assert.Equal(["components.removeAppx[0]", "unattend.registeredOwner"], replace.Where(i => i.IsRemoval).Select(i => i.Path).Order(StringComparer.Ordinal));
        var kept = PresetMergeSelection.Merge(current, other, _ => PresetMergeMode.Replace, replace.Where(i => i.Path != "unattend.registeredOwner")).Preset;
        Assert.Equal(("Moi", "Woodgrove", "Tokyo Standard Time"), (kept.Unattend.RegisteredOwner, kept.Unattend.RegisteredOrganization, kept.Unattend.TimeZone));
        Assert.Equal(["Trois", "deux", "Quatre"], kept.Components.RemoveAppx);
    }

    /// <summary>Le registre d'un catalogue entier se compare et se choisit sans attendre : le temps suit la longueur de la liste.</summary>
    [Theory]
    [InlineData(PresetMergeMode.Complete)]
    [InlineData(PresetMergeMode.Replace)]
    public void LongLists_AreMatchedOnce(PresetMergeMode mode)
    {
        // Une liste huit fois plus courte dit ce que cette machine met maintenant : elle peut être très occupée.
        Measure(20);
        var (brief, whole) = (Measure(500), Measure(4000));
        Assert.True(whole < (brief * 24) + TimeSpan.FromSeconds(5), $"{whole} pour deux listes de 4000 éléments, {brief} pour 500");

        TimeSpan Measure(int count)
        {
            Preset Registry(int first, string data) => new() { Registry = { Operations = [.. Enumerable.Range(first, count).Select(i => new RegistryOperation { Key = @"HKLM\SOFTWARE\Essai\" + i, Name = "Valeur", Type = RegistryValueType.String, Data = data })] } };
            var half = count / 2;
            var (current, other) = (Registry(0, "a"), Registry(half, "b"));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var items = PresetMergeSelection.Items(current, other, "registry", mode);
            Assert.Equal((half, half, mode == PresetMergeMode.Replace ? half : 0), (items.Count(i => i.IsConflict), items.Count(i => i is { IsConflict: false, IsRemoval: false }), items.Count(i => i.IsRemoval)));

            var merged = PresetMergeSelection.Merge(current, other, _ => mode, items.Skip(1)).Preset.Registry.Operations;
            Assert.Equal("a", merged[mode == PresetMergeMode.Replace ? 0 : half].Data);
            Assert.Equal(mode == PresetMergeMode.Replace ? count : count + half, merged.Count);
            return watch.Elapsed;
        }
    }

    /// <summary>Un élément écrit deux fois a deux vis-à-vis, comme dans la fusion entière.</summary>
    [Fact]
    public void RepeatedElement_IsOfferedOnce()
    {
        static Preset Lines(params string[] lines) => new() { Linux = { Domain = { ExtraLines = [.. lines] } } };
        var (one, two) = (Lines("a"), Lines("a", "a"));
        var item = Assert.Single(PresetMergeSelection.Items(one, two, "linux.domain", PresetMergeMode.Complete));
        Assert.Equal("linux.domain.extraLines[1]", item.Path);
        Assert.Equal(["a", "a"], PresetMergeSelection.Merge(one, two, _ => PresetMergeMode.Complete, [item]).Preset.Linux.Domain.ExtraLines);
        Assert.True(Assert.Single(PresetMergeSelection.Items(two, one, "linux.domain", PresetMergeMode.Replace)).IsRemoval);
    }
}
