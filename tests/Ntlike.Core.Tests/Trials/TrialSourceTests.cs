using Ntlike.Core.Execution;
using Ntlike.Core.Trials;

namespace Ntlike.Core.Tests.Trials;

/// <summary>Image d'une construction, choisie pour l'essai.</summary>
public sealed class TrialSourceTests
{
    [Fact]
    public void Iso_IsPreferred_ThenTheDisk_ThenTheWim()
    {
        Assert.Equal(@"D:\a.iso", TrialSource.Of(Build("1", BuildState.Succeeded, @"D:\a.wim", @"D:\a.vhdx", @"D:\a.iso"))?.Path);
        Assert.Equal(@"D:\a.vhdx", TrialSource.Of(Build("1", BuildState.CompletedWithErrors, @"D:\a.wim", @"D:\a.vhdx"))?.Path);

        // De deux disques de la même construction, celui d'Hyper-V.
        Assert.Equal(@"D:\a.vhdx", TrialSource.Of(Build("1", BuildState.Succeeded, @"D:\a.qcow2", @"D:\a.vhd", @"D:\a.vhdx"))?.Path);
        Assert.Null(TrialSource.Of(Build("1", BuildState.Succeeded, @"D:\note.txt")));
        Assert.Null(TrialSource.Of(Build("1", BuildState.Failed, @"D:\a.iso")));
    }

    [Fact]
    public void LastBuild_IsFoundByNameOrFile_AndByItsImage()
    {
        BuildJournal[] journals = [Build("3", BuildState.Failed, @"D:\3.iso"), Build("2", BuildState.Succeeded, @"D:\2.iso"), Build("1", BuildState.Succeeded, @"D:\1.iso")];
        Assert.Equal("2", TrialSource.Last(journals, "Poste", null)?.Build.Id);
        Assert.Equal("2", TrialSource.Last(journals, "Renommé", @"d:\presets\poste.ntlike.json")?.Build.Id);
        Assert.Null(TrialSource.Last(journals, "Autre", @"D:\autre.ntlike.json"));
        Assert.Equal("1", TrialSource.BuildOf(journals, @"d:\1.ISO")?.Id);
        Assert.Null(TrialSource.BuildOf(journals, @"D:\4.iso"));

        // Pour le réseau, la dernière construction réussie, même sans image qui se démarre seule.
        Assert.Equal("4", TrialSource.LastBuild([Build("5", BuildState.Failed), Build("4", BuildState.Succeeded, @"D:\4\install.swm"), .. journals], "Poste", null)?.Id);
        Assert.Null(TrialSource.LastBuild(journals, "Autre", null));
    }

    private static BuildJournal Build(string id, BuildState state, params string[] outputs) => new()
    {
        Id = id,
        Workspace = @"D:\NTLike",
        Preset = "Poste",
        PresetFile = @"D:\Presets\poste.ntlike.json",
        State = state,
        Outputs = [.. outputs.Select(o => new JournalOutput("Image", o, 1))],
    };
}
