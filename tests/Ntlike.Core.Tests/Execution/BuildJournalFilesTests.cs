using Ntlike.Core.Execution;
using Ntlike.Core.Reports;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Journal d'une construction sur un vrai disque.</summary>
public sealed class BuildJournalFilesTests : IDisposable
{
    private static readonly DateTimeOffset Date = new(2026, 12, 28, 14, 30, 0, TimeSpan.Zero);

    private readonly string _folder = Directory.CreateTempSubdirectory("ntlike-journal-").FullName;
    private readonly IFileSystem _files = LocalPathFileSystem.ForThisComputer();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Une coupure de courant peut laisser la dernière écriture vide, tronquée ou pleine de zéros.</summary>
    [Fact]
    public void A_journal_cut_at_any_byte_is_still_read()
    {
        var journals = new BuildJournals(_files);
        var journal = Create("a", Date);
        journals.Save(journal);
        journal.Steps[0].State = JournalStepState.Succeeded;
        journals.Save(journal);
        var file = Directory.GetFiles(_folder, "journal.json", SearchOption.AllDirectories).Single();
        var whole = File.ReadAllBytes(file);

        for (var length = 0; length < whole.Length; length += 7)
        {
            foreach (var isZeroed in new[] { false, true })
            {
                File.WriteAllBytes(file, isZeroed ? [.. whole[..length], .. new byte[whole.Length - length]] : whole[..length]);
                Assert.Equal(JournalStepState.Pending, Assert.Single(new BuildJournals(_files).List(_folder)).Steps[0].State);
            }
        }

        File.WriteAllBytes(file, whole);
        Assert.Equal(JournalStepState.Succeeded, Assert.Single(journals.List(_folder)).Steps[0].State);
    }

    [Fact]
    public void Only_a_dead_program_leaves_an_interrupted_build()
    {
        var isAlive = true;
        var journals = new BuildJournals(_files) { IsAlive = _ => isAlive };
        journals.Save(Create("a", Date));
        journals.Save(Create("b", Date.AddHours(-1), BuildState.Failed));

        Assert.Equal(["a", "b"], journals.List(_folder).Select(j => j.Id));
        Assert.Null(journals.Interrupted(_folder));
        Assert.Null(journals.Resumable(_folder));

        isAlive = false;
        Assert.Equal("a", journals.Interrupted(_folder)?.Id);
        Assert.Equal("a", journals.Resumable(_folder)?.Id);

        journals.Delete(journals.Interrupted(_folder)!);
        Assert.Null(journals.Interrupted(_folder));
        Assert.Equal("b", journals.Resumable(_folder)?.Id);
        Assert.Empty(new BuildJournals(_files).List(Path.Combine(_folder, "absent")));
    }

    private BuildJournal Create(string id, DateTimeOffset date, BuildState state = BuildState.Running) => new()
    {
        Id = id,
        Preset = "Poste",
        Workspace = _folder,
        Updated = date,
        State = state,
        ProcessId = 1,
        Steps = [new JournalStep { Id = "x", Title = "Étape", Fingerprint = "f", Report = [new ReportEntry("files", ReportStatus.Done, "été")] }],
    };
}
