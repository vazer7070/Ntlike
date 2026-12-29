using System.Diagnostics;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Import;

public sealed class PresetUndoTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void AnySequence_UndoneGivesTheFirstPreset_RedoneTheLast(int seed)
    {
        var random = new Random(seed);
        var preset = new Preset();
        var undo = new PresetUndo(preset);
        var states = new List<string> { TextOf(preset) };
        while (states.Count < 80)
        {
            // Une fois sur cinq, un retour en arrière au milieu : ce qui suit remplace ce qui était annulé.
            if (random.Next(5) == 0 && undo.Count > 0)
            {
                for (var back = random.Next(1, Math.Min(4, undo.Count) + 1); back > 0; back--)
                {
                    preset = undo.Undo()!;
                    states.RemoveAt(states.Count - 1);
                    Assert.Equal(states[^1], TextOf(preset));
                }

                continue;
            }

            Edit(preset, random);
            if (undo.Record(preset))
            {
                states.Add(TextOf(preset));
            }
        }

        Assert.Equal(states.Count - 1, undo.Count);
        for (var i = states.Count - 2; i >= 0; i--)
        {
            Assert.Equal(states[i], TextOf(undo.Undo()!));
        }

        Assert.Null(undo.Undo());
        for (var i = 1; i < states.Count; i++)
        {
            Assert.Equal(states[i], TextOf(undo.Redo()!));
        }

        Assert.Null(undo.Redo());
    }

    [Fact]
    public void EverySetting_IsUndone()
    {
        var empty = TextOf(new Preset());
        var forgotten = PresetFiller.Paths.Where(p => p is not ("createdAt" or "modifiedAt")).Where(path =>
        {
            var undo = new PresetUndo(new Preset());
            var changed = PresetFiller.With(path);
            return !undo.Record(changed) || undo.Last!.Name.Length == 0 || TextOf(undo.Undo()!) != empty || TextOf(undo.Redo()!) != TextOf(changed);
        }).ToList();
        Assert.Empty(forgotten);
    }

    [Fact]
    public void Typing_IsOneEdit_UntilItEnds()
    {
        var preset = new Preset();
        var undo = new PresetUndo(preset);
        var field = new object();
        foreach (var text in new[] { "P", "PC", "PC-", "PC-0" })
        {
            preset.Unattend.ComputerName = text;
            undo.Record(preset, field);
        }

        Assert.Equal(1, undo.Count);
        undo.Seal();
        preset.Unattend.ComputerName = "PC-01";
        undo.Record(preset, field);
        Assert.Equal(2, undo.Count);
        Assert.Equal("PC-0", undo.Undo()!.Unattend.ComputerName);
        Assert.Equal(new Preset().Unattend.ComputerName, undo.Undo()!.Unattend.ComputerName);
    }

    [Fact]
    public void Typing_InAnotherFieldOrSetting_IsAnotherEdit()
    {
        var preset = new Preset();
        var undo = new PresetUndo(preset);
        var field = new object();
        preset.Unattend.ComputerName = "PC";
        undo.Record(preset, field);
        preset.Unattend.RegisteredOrganization = "Mairie";
        undo.Record(preset, field);
        preset.Unattend.RegisteredOrganization = "Mairie de";
        undo.Record(preset, new object());
        preset.Unattend.RegisteredOrganization = "Mairie de Lyon";
        undo.Record(preset);
        Assert.Equal(4, undo.Count);
    }

    /// <summary>Un champ de liste (« a ; b ») change plusieurs éléments au fil de la saisie.</summary>
    [Fact]
    public void Typing_InAListField_IsOneEdit()
    {
        var preset = new Preset();
        var undo = new PresetUndo(preset);
        var field = new object();
        foreach (var list in new string[][] { ["a"], ["ab"], ["ab", "c"], ["ab", "cd"] })
        {
            preset.Components.RemoveAppx.Clear();
            preset.Components.RemoveAppx.AddRange(list);
            undo.Record(preset, field);
        }

        Assert.Equal("2 retraits", undo.Last!.Name);
        Assert.Empty(undo.Undo()!.Components.RemoveAppx);
        Assert.Equal(0, undo.Count);
    }

    [Fact]
    public void Typing_BackToTheStart_LeavesNothingToUndo()
    {
        var preset = new Preset();
        var undo = new PresetUndo(preset);
        var field = new object();
        var first = preset.Unattend.ComputerName;
        preset.Unattend.ComputerName = "x";
        undo.Record(preset, field);
        Assert.False(undo.IsSaved);
        preset.Unattend.ComputerName = first;
        Assert.True(undo.Record(preset, field));
        Assert.Equal(0, undo.Count);
        Assert.True(undo.IsSaved);
    }

    [Fact]
    public void SavedState_IsFoundAgain_UnlessItIsReplaced()
    {
        var preset = new Preset { Name = "un" };
        var undo = new PresetUndo(preset);
        preset.Name = "deux";
        undo.Record(preset);
        undo.MarkSaved();
        preset.ModifiedAt = DateTimeOffset.Now;
        Assert.False(undo.Record(preset));
        preset.Name = "trois";
        undo.Record(preset);
        Assert.False(undo.IsSaved);
        undo.Undo();
        Assert.True(undo.IsSaved);
        preset = undo.Undo()!;
        Assert.False(undo.IsSaved);
        preset.Name = "quatre";
        undo.Record(preset);
        Assert.False(undo.IsSaved);
        undo.Undo();
        Assert.False(undo.IsSaved);
    }

    [Fact]
    public void Names_AreThoseOfThePages_AndSecretsStayHidden()
    {
        var preset = new Preset();
        var undo = new PresetUndo(preset);
        preset.Components.RemoveAppx.Add("Microsoft.BingNews");
        undo.Record(preset);
        Assert.Equal("Retrait : Microsoft.BingNews", undo.Last!.Name);
        preset.Domain.Password = SecretValue.FromPlain("Secret-123");
        undo.Record(preset);
        Assert.DoesNotContain("Secret-123", undo.Last!.Name, StringComparison.Ordinal);
        preset.Name = "Import";
        undo.Record(preset, name: "Import : parc.xml");
        Assert.Equal("Import : parc.xml", undo.Last!.Name);
        undo.Undo();
        Assert.Equal("Import : parc.xml", undo.Next!.Name);
        Assert.Equal("Secret-123", undo.Undo()is null ? null : undo.Redo()!.Domain.Password!.Data);
    }

    [Fact]
    public void OldEdits_AreForgotten()
    {
        var preset = new Preset();
        var undo = new PresetUndo(preset);
        for (var i = 0; i < PresetUndo.MaxEdits + 20; i++)
        {
            preset.Name = $"nom {i}";
            undo.Record(preset);
        }

        Assert.Equal(PresetUndo.MaxEdits, undo.Count);
        Assert.False(undo.IsSaved);
        Preset? first = null;
        while (undo.Undo() is { } state)
        {
            first = state;
        }

        Assert.Equal("nom 19", first!.Name);
        Assert.False(undo.IsSaved);
    }

    /// <summary>Un très grand preset : la mémoire suit les changements, pas la taille du preset.</summary>
    [Fact]
    public void LargePreset_KeepsOnlyWhatChanged()
    {
        var preset = PresetFiller.Full();
        for (var i = 0; i < 3000; i++)
        {
            preset.Components.RemovePackages.Add($"Microsoft-Windows-Paquet-Numero-{i}~31bf3856ad364e35~amd64~~10.0.26100.1");
            preset.Components.RemovePaths.Add($@"Windows\System32\dossier-{i}\fichier-{i}.dll");
        }

        var undo = new PresetUndo(preset);
        var size = TextOf(preset).Length;
        undo.Record(preset);
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 100; i++)
        {
            preset.Components.RemoveAppx.Add($"Application.{i}");
            undo.Record(preset);
        }

        var record = watch.Elapsed / 100;
        watch.Restart();
        for (var i = 0; i < 100; i++)
        {
            undo.Undo();
        }

        output.WriteLine($"preset : {size} caractères ; {record.TotalMilliseconds:0.0} ms par modification, {watch.Elapsed.TotalMilliseconds / 100:0.0} ms par annulation ; {undo.Characters} caractères gardés");
        Assert.Equal(0, undo.Count);
        Assert.InRange(undo.Characters, 1, size / 10);
    }

    private static string TextOf(Preset preset) => PresetSnapshot.Of(preset).Text;

    internal static void Edit(Preset preset, Random random)
    {
        switch (random.Next(6))
        {
            case 0:
                preset.Components.RemoveAppx.Add("App." + random.Next(1000));
                break;
            case 1 when preset.Components.RemoveAppx.Count > 0:
                preset.Components.RemoveAppx.RemoveAt(random.Next(preset.Components.RemoveAppx.Count));
                break;
            case 2:
                preset.Services.Changes.Insert(random.Next(preset.Services.Changes.Count + 1), new ServiceChange { Name = "svc" + random.Next(50), StartMode = (ServiceStartMode)random.Next(3) });
                break;
            case 3:
                preset.Commands.Add(new BuildCommandItem { Content = "échö \"" + random.Next() + "\" 🖥 \\ </x>" });
                break;
            case 4:
                // Tout un preset d'un coup, comme un import.
                var other = PresetFiller.With(PresetFiller.Paths[random.Next(PresetFiller.Paths.Count)], random.Next(3));
                (preset.Unattend, preset.Deployment, preset.Linux, preset.PostSetup) = (other.Unattend, other.Deployment, other.Linux, other.PostSetup);
                break;
            default:
                preset.Unattend.ComputerName = "PC" + random.Next(1000);
                preset.Description = new string('x', random.Next(200));
                break;
        }
    }
}
