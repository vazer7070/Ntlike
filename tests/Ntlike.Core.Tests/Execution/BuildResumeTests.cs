using System.Text.Json;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Une construction coupée n'importe où, puis reprise, donne les fichiers d'une construction d'une traite.</summary>
public sealed class BuildResumeTests(ITestOutputHelper output)
{
    private const string Root = @"C:\NTLike", Source = @"D:\source", Wim = Root + @"\Media\sources\install.wim";
    private static readonly DateTimeOffset Date = new(2026, 12, 28, 14, 30, 0, TimeSpan.Zero);

    /// <summary>Choix d'un plan d'essai.</summary>
    private sealed record Choices
    {
        public bool Commits { get; init; }

        public bool Copies { get; init; }

        public string FirstPackage { get; init; } = "maj.msu";

        public string Late { get; init; } = "Bonjour";

        public bool HasExtraStep { get; init; }

        public string Iso { get; init; } = "sortie.iso";

        public bool IsWinReOptional { get; init; }

        /// <summary>Le support est modifié sur place.</summary>
        public bool InPlace { get; init; }
    }

    public static TheoryData<bool, bool, bool> Cuts => new() { { false, false, false }, { false, false, true }, { true, false, false }, { true, true, true } };

    [Theory]
    [MemberData(nameof(Cuts))]
    public async Task Cut_at_any_write_then_resumed_gives_the_same_files(bool commits, bool copies, bool isPowerCut)
    {
        var choices = new Choices { Commits = commits, Copies = copies };
        var whole = Create();
        Assert.True((await Run(whole, Plan(choices), null)).Success);
        var expected = Results(whole);
        var (writes, kept) = (whole.Writes, 0);
        Assert.InRange(writes, 60, 400);

        for (var cut = 1; cut <= writes; cut++)
        {
            var world = Create();
            world.DieAt(cut);
            await Run(world, Plan(choices), null);
            Assert.True(world.IsDead);
            world.Revive(isPowerCut);
            var resume = await Analyze(world, Plan(choices));
            kept += resume?.KeptSteps ?? 0;
            var result = await Run(world, Plan(choices), resume);

            Assert.True(result.Success, $"Coupure {cut} : {result.Error}\n{string.Join('\n', result.Warnings)}");
            Assert.True(expected.SequenceEqual(Results(world)), $"Coupure {cut}, reprise à {resume?.NextStep} :\n{string.Join('\n', Results(world))}\nau lieu de\n{string.Join('\n', expected)}");
            Assert.Empty(world.Mounts);
        }

        output.WriteLine($"{writes} coupures, {kept / (double)writes:F1} étapes gardées en moyenne sur {Plan(choices).Steps.Count}.");
        Assert.True(kept > writes);
    }

    [Fact]
    public async Task Cut_again_while_resuming_still_gives_the_same_files()
    {
        var choices = new Choices { Commits = true };
        var whole = Create();
        await Run(whole, Plan(choices), null);
        for (var cut = 5; cut < whole.Writes; cut += 7)
        {
            foreach (var second in new[] { 1, 2, 3, 6, 11, 20 })
            {
                var world = Create();
                world.DieAt(cut);
                await Run(world, Plan(choices), null);
                world.Revive();
                var resume = await Analyze(world, Plan(choices));
                world.DieAt(second);
                await Run(world, Plan(choices), resume);
                world.Revive(afterPowerCut: true);
                var result = await Run(world, Plan(choices), await Analyze(world, Plan(choices)));
                Assert.True(result.Success, $"Coupures {cut} puis {second} : {result.Error}");
                Assert.True(Results(whole).SequenceEqual(Results(world)), $"Coupures {cut} puis {second}");
            }
        }
    }

    [Fact]
    public async Task An_intact_image_is_kept_and_only_the_cut_step_is_done_again()
    {
        var (world, resume) = await Stop(new Choices(), "fichiers");

        Assert.Equal("fichiers", Name(resume));
        Assert.Empty(resume.Recovery);
        Assert.Equal(0, resume.RedoneSteps);
        world.Commands.Clear();
        Assert.True((await Run(world, Plan(new Choices()), resume)).Success);
        Assert.Single(world.Commands, c => c.Contains("maj.msu", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_dism_command_cut_in_the_middle_starts_the_image_again()
    {
        var (_, resume) = await Stop(new Choices(), "paquets-suite");

        Assert.Equal("mount.verify", Name(resume));
        Assert.Contains("DISM suite", resume.Reason);
        Assert.Contains(resume.Recovery, a => a is RunProcessAction { Arguments: var text } && text.Contains("/Discard", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_resume_point_keeps_the_long_steps()
    {
        var (world, resume) = await Stop(new Choices { Commits = true }, "paquets-suite");
        Assert.Equal("mount.verify", Name(resume));
        Assert.True(resume.Journal.Steps.Single(s => s.Id.Contains(":paquets:", StringComparison.Ordinal) && s.Id.StartsWith("install#1", StringComparison.Ordinal)).IsFinished);
        world.Commands.Clear();
        await Run(world, Plan(new Choices { Commits = true }), resume);
        Assert.Single(world.Commands, c => c.Contains("maj.msu", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_image_damaged_by_the_cut_is_taken_from_the_copy()
    {
        var choices = new Choices { Commits = true, Copies = true };
        var (world, _) = await Stop(choices, "paquets-suite");
        world.Files.AddFile(Wim, "abîmé");
        var resume = await Analyze(world, Plan(choices));
        Assert.Contains(resume!.Recovery, a => a is CopyAction);
        Assert.True((await Run(world, Plan(choices), resume)).Success);

        (world, _) = await Stop(new Choices { Commits = true }, "paquets-suite");
        world.Files.AddFile(Wim, "abîmé");
        resume = await Analyze(world, Plan(new Choices { Commits = true }));
        Assert.Equal(0, resume!.KeptSteps);
        Assert.Contains("abîmée", resume.Reason);
    }

    /// <summary>Abîmée une fois l'édition finie et enregistrée : la copie, plus ancienne, sert, et ce qui la suit est refait.</summary>
    [Fact]
    public async Task An_image_damaged_after_its_last_save_is_taken_from_the_older_copy()
    {
        var choices = new Choices { Commits = true, Copies = true };
        var (world, _) = await Stop(choices, "install#1:unmount");
        world.Mounts[Root + @"\Mount\Install"].Status = "Invalid";
        world.Files.AddFile(Wim, "abîmé");

        var resume = await Analyze(world, Plan(choices));
        Assert.Contains(resume!.Recovery, a => a is CopyAction);
        world.Commands.Clear();
        Assert.True((await Run(world, Plan(choices), resume)).Success);

        Assert.Equal((1, 2), (world.Commands.Count(c => c.Contains("maj.msu", StringComparison.Ordinal)), world.Commands.Count(c => c.Contains("suite.msu", StringComparison.Ordinal))));
        var whole = Create();
        await Run(whole, Plan(choices), null);
        Assert.Equal(Results(whole), Results(world));
    }

    /// <summary>Un programme garde un fichier de l'image ouvert : elle est enregistrée mais pas démontée. Ce qui y est fait n'est pas refait.</summary>
    [Theory]
    [InlineData(@"\Mount\Install", 1)]
    [InlineData(@"\Mount\WinRE", 2)]
    public async Task An_image_saved_but_still_in_use_is_not_modified_twice(string mount, int packages)
    {
        var world = Create();
        world.Held.Add(Root + mount);
        var plan = Plan(new Choices());
        var stopped = await Run(world, plan, null);
        Assert.Contains(":unmount:", stopped.FailedStepId, StringComparison.Ordinal);

        world.Held.Clear();
        world.Commands.Clear();
        var result = await Run(world, plan, await Analyze(world, plan));

        Assert.True(result.Success, result.Error);
        Assert.Empty(world.Mounts);
        Assert.Equal(packages, world.Commands.Count(c => c.Contains("maj.msu", StringComparison.Ordinal)));
        var whole = Create();
        await Run(whole, plan, null);
        Assert.Equal(Results(whole), Results(world));
    }

    [Fact]
    public async Task An_image_lost_while_it_was_saved_is_not_trusted()
    {
        var (world, _) = await Stop(new Choices(), "install#1:commit");
        world.Mounts[Root + @"\Mount\Install"].Status = "Invalid";
        var resume = await Analyze(world, Plan(new Choices()));
        Assert.Equal(0, resume!.KeptSteps);
        Assert.Contains("pendant son enregistrement", resume.Reason);

        // Enregistrée, elle est remontée puis démontée : rien n'est à refaire.
        (world, _) = await Stop(new Choices(), "install#1:unmount");
        world.Mounts[Root + @"\Mount\Install"].Status = "Invalid";
        resume = await Analyze(world, Plan(new Choices()));
        Assert.Equal(("mount.verify", true), (Name(resume!), resume!.Journal.Steps.Single(s => s.Id.StartsWith("install#1:commit:", StringComparison.Ordinal)).IsFinished));
        Assert.True((await Run(world, Plan(new Choices()), resume)).Success);
        var whole = Create();
        await Run(whole, Plan(new Choices()), null);
        Assert.Equal(Results(whole), Results(world));
    }

    [Fact]
    public async Task A_changed_step_goes_back_before_it()
    {
        // Dans l'image ouverte : elle est remontée.
        var (world, _) = await Stop(new Choices(), "fichiers");
        var changed = new Choices { FirstPackage = "autre.msu" };
        var resume = await Analyze(world, Plan(changed));
        Assert.Equal("mount.verify", Name(resume!));
        Assert.Equal([new ResumeChange(ResumeChangeKind.Changed, "Étape paquets"), new ResumeChange(ResumeChangeKind.Changed, "Étape paquets")], resume!.Changes);
        await Run(world, Plan(changed), resume);
        var whole = Create();
        await Run(whole, Plan(changed), null);
        Assert.Equal(Results(whole), Results(world));

        // Déjà enregistrée : tout est refait depuis la source.
        (world, _) = await Stop(new Choices(), "export");
        resume = await Analyze(world, Plan(changed));
        Assert.Equal(0, resume!.KeptSteps);
        await Run(world, Plan(changed), resume);
        Assert.Equal(Results(whole), Results(world));

        // Une étape à venir : rien à refaire.
        (world, _) = await Stop(new Choices(), "export");
        resume = await Analyze(world, Plan(new Choices { Iso = "autre.iso" }));
        Assert.Equal("export", Name(resume!));
        Assert.Single(resume!.Changes);
    }

    [Fact]
    public async Task An_added_step_is_seen_despite_the_numbers_of_the_others()
    {
        var (world, _) = await Stop(new Choices(), "fichiers");
        var resume = await Analyze(world, Plan(new Choices { HasExtraStep = true }));
        Assert.Equal([ResumeChangeKind.Added, ResumeChangeKind.Added], resume!.Changes.Select(c => c.Kind));
    }

    [Fact]
    public async Task A_changed_source_starts_everything_again()
    {
        var (world, _) = await Stop(new Choices(), "fichiers");
        world.Files.AddFile(Source + @"\sources\install.wim", Image("neuf"));
        var resume = await Analyze(world, Plan(new Choices()));
        Assert.Equal((0, "La source a changé."), (resume!.KeptSteps, resume.Reason));
        Assert.Contains(resume.Changes, c => c.Kind == ResumeChangeKind.File);
        Assert.True((await Run(world, Plan(new Choices()), resume)).Success);
        Assert.Contains("neuf", world.Files.ReadAllText(Root + @"\Media\sources\install.esd"));
    }

    /// <summary>Le fichier que les étapes gardées ont lu a été remplacé : commencer plus loin livrerait une image de l'ancien.</summary>
    [Theory]
    [InlineData("réponses", true)]
    [InlineData("iso", true)]
    [InlineData("support", false)]
    public async Task Starting_at_a_step_sees_a_source_replaced_since(string step, bool isSeen)
    {
        var world = Create();
        var plan = Plan(new Choices());
        await Run(world, plan, null);
        var earlier = Journals(world).List(Root).Single();
        var start = plan.Steps.Single(s => s.Id.Contains($":{step}:", StringComparison.Ordinal)).Id;
        Assert.Empty(BuildJournal.ReplacedBefore(plan, start, earlier, world));
        var used = earlier.Sources.Single();

        world.Files.AddFile(Source + @"\sources\install.wim", Image("neuf"));

        Assert.Equal(isSeen ? [new ReplacedFile(Source, IsSource: true, Step: 0)] : [], BuildJournal.ReplacedBefore(plan, start, earlier, world));

        // Continuée quand même : le journal et le rapport nomment le fichier qui a servi.
        var result = await new PlanExecutor(world, world, world.Dism).ExecuteAsync(plan, new ExecutionOptions { StartAtStepId = start, Journal = BuildJournal.StartingAt(plan, start, earlier) });
        Assert.True(result.Success, result.Error);
        var after = Journals(world).List(Root).Single().Sources.Single();
        Assert.Equal(isSeen, after == used);
        Assert.Equal(isSeen, !world.Files.ReadAllText(Root + @"\Media\sources\install.esd").Contains("neuf", StringComparison.Ordinal));
    }

    /// <summary>Un fichier lu par une étape gardée compte comme la source ; celui d'une étape à refaire, ou effacé depuis, non.</summary>
    [Fact]
    public async Task Starting_at_a_step_sees_an_input_replaced_since()
    {
        const string file = @"D:\p\fond.jpg";
        var world = Create();
        world.Files.AddFile(file, "ancien");
        var plan = Plan(new Choices());
        var index = plan.Steps.FindIndex(s => s.Id.Contains(":réponses:", StringComparison.Ordinal));
        plan.Steps[index].Actions.Add(new CopyAction(file, Root + @"\Media\fond.jpg"));
        await Run(world, plan, null);
        var earlier = Journals(world).List(Root).Single();
        world.Files.AddFile(file, "un autre");

        Assert.Equal([new ReplacedFile(file, IsSource: false, Step: index)], BuildJournal.ReplacedBefore(plan, plan.Steps[index + 1].Id, earlier, world));
        Assert.Empty(BuildJournal.ReplacedBefore(plan, plan.Steps[index].Id, earlier, world));
        world.Files.Delete(file, recurse: false);
        Assert.Empty(BuildJournal.ReplacedBefore(plan, plan.Steps[index + 1].Id, earlier, world));
    }

    /// <summary>Sur place, l'édition 1 déjà enregistrée dans l'ancien fichier n'est pas dans le nouveau.</summary>
    [Fact]
    public async Task A_source_replaced_while_it_was_modified_in_place_starts_everything_again()
    {
        var choices = new Choices { InPlace = true };
        var whole = Create();
        Assert.True((await Run(whole, Plan(choices), null)).Success);
        foreach (var step in new[] { "install#2:paquets", "install#2:fichiers" })
        {
            var (world, kept) = await Stop(choices, step);
            Assert.True(kept.KeptSteps > 5, step);
            Assert.Empty(kept.Changes);
            world.Files.Delete(Source, recurse: true);
            world.Files.AddFile(Source + @"\setup.exe", "setup").AddFile(Source + @"\sources\install.wim", Image("un"));

            var resume = await Analyze(world, Plan(choices));

            Assert.Equal((0, "La source a changé.", false), (resume!.KeptSteps, resume.Reason, resume.KeepsModifiedSource));
            Assert.Equal([new ResumeChange(ResumeChangeKind.File, Source)], resume.Changes);
            Assert.True((await Run(world, Plan(choices), resume)).Success);
            Assert.Equal(Results(whole), Results(world));
        }
    }

    /// <summary>Windows n'écrit la date d'une image montée qu'à sa fermeture : changée après la coupure, elle ne dit pas que la source est une autre.</summary>
    [Theory]
    [InlineData("install#1:fichiers")]
    [InlineData("install#2:fichiers")]
    public async Task A_date_written_when_the_mounted_image_is_closed_is_no_change(string step)
    {
        var choices = new Choices { InPlace = true, Commits = true };
        var (world, before) = await Stop(choices, step);
        Assert.True(before.KeptSteps > 5, step);

        world.Touched = Source;
        var resume = await Analyze(world, Plan(choices));

        Assert.Empty(resume!.Changes);
        Assert.Equal((before.KeptSteps, before.Reason, before.KeepsModifiedSource), (resume.KeptSteps, resume.Reason, resume.KeepsModifiedSource));
        Assert.True((await Run(world, Plan(choices), resume)).Success);
    }

    /// <summary>Coupée à n'importe quelle écriture, pendant l'enregistrement d'une image comprise, la source modifiée par la construction n'est pas dite remplacée.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task What_the_build_writes_in_its_own_source_is_no_change(bool commits, bool copies)
    {
        var choices = new Choices { InPlace = true, Commits = commits, Copies = copies };
        var whole = Create();
        Assert.True((await Run(whole, Plan(choices), null)).Success);
        for (var cut = 1; cut <= whole.Writes; cut++)
        {
            var world = Create();
            world.DieAt(cut);
            await Run(world, Plan(choices), null);
            world.Revive();
            var resume = await Analyze(world, Plan(choices));
            Assert.True(resume is null || (resume.Reason != "La source a changé." && resume.Changes.Count == 0), $"Coupure {cut}");
        }

        // En échec ou annulée : le retour arrière et l'étape en échec ont fini d'écrire.
        foreach (var command in new[] { "/Commit", "export.wim", "assembler", "suite.msu" })
        {
            var world = Create();
            world.Failing.Add(command);
            Assert.False((await Run(world, Plan(choices), null)).Completed);
            var resume = await Analyze(world, Plan(choices));
            Assert.Empty(resume!.Changes);
        }
    }

    [Fact]
    public async Task An_optional_failure_before_the_cut_still_counts()
    {
        var world = Create();
        world.Failing.Add("pilote.inf");
        world.DieAt(WritesBefore(new Choices(), "export"));
        await Run(world, Plan(new Choices()), null);
        world.Revive();
        var result = await Run(world, Plan(new Choices()), await Analyze(world, Plan(new Choices())));

        Assert.True(result.Completed);
        Assert.False(result.Success);
        Assert.Equal(ExecutionErrorCodes.CompletedWithErrors, result.ErrorCode);
    }

    [Fact]
    public async Task A_failed_build_resumes_where_its_rollback_left_it()
    {
        var world = Create();
        world.Failing.Add("suite.msu");
        var result = await Run(world, Plan(new Choices { Commits = true }), null);
        Assert.False(result.Completed);
        Assert.Empty(world.Mounts);
        var journal = Journals(world).Resumable(Root)!;
        Assert.Equal(BuildState.Failed, journal.State);
        Assert.Null(Journals(world).Interrupted(Root));

        world.Failing.Clear();
        world.Commands.Clear();
        var resume = await Analyze(world, Plan(new Choices { Commits = true }));
        Assert.True((await Run(world, Plan(new Choices { Commits = true }), resume)).Success);
        Assert.Single(world.Commands, c => c.Contains("maj.msu", StringComparison.Ordinal));
        var whole = Create();
        await Run(whole, Plan(new Choices { Commits = true }), null);
        Assert.Equal(Results(whole), Results(world));
        Assert.Null(Journals(world).Resumable(Root));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_image_its_rollback_left_mounted_is_not_forgotten(bool abandons)
    {
        var world = Create();
        world.Failing.Add("re.msu");
        world.Failing.Add("/Discard");
        var plan = Plan(new Choices());
        await Run(world, plan, null);
        Assert.Equal(2, world.Mounts.Count);
        var journal = Journals(world).Interrupted(Root)!;
        Assert.Equal(BuildState.Failed, journal.State);
        Assert.Equal([Root + @"\Mount\Install", Root + @"\Mount\WinRE"], journal.OpenScopes.Select(s => s.MountDirectory));

        // Encore occupée : elle reste à abandonner ou à reprendre.
        var executor = new PlanExecutor(world, world, world.Dism) { DelayAsync = (_, _) => Task.CompletedTask };
        if (abandons)
        {
            Assert.False((await Journals(world).AbandonAsync(journal, executor, DefaultToolLocator.Instance)).Success);
            Assert.NotNull(Journals(world).Interrupted(Root));
        }

        world.Failing.Clear();
        if (abandons)
        {
            Assert.True((await Journals(world).AbandonAsync(journal, executor, DefaultToolLocator.Instance)).Success);
            Assert.Null(Journals(world).Interrupted(Root));
            Assert.Empty(world.Mounts);
            return;
        }

        var result = await Run(world, plan, await Analyze(world, plan));
        Assert.True(result.Success, result.Error);
        Assert.Empty(world.Mounts);
        Assert.Null(Journals(world).Interrupted(Root));
        var whole = Create();
        await Run(whole, plan, null);
        Assert.Equal(Results(whole), Results(world));
    }

    [Theory]
    [InlineData(false, "reprise")]
    [InlineData(true, "reprise")]
    [InlineData(false, "étape")]
    [InlineData(true, "abandon")]
    public async Task The_image_someone_else_mounted_meanwhile_is_never_touched(bool isInterrupted, string how)
    {
        const string mount = Root + @"\Mount\Install";
        var plan = Plan(new Choices());
        InterruptedWorld world;
        if (isInterrupted)
        {
            (world, _) = await Stop(new Choices(), "fichiers");
            world.Mounts.Remove(mount);
            world.Files.Delete(mount, recurse: true);
        }
        else
        {
            world = Create();
            world.Failing.Add("suite.msu");
            await Run(world, plan, null);
            world.Failing.Clear();
        }

        world.Mounts[mount] = new Ntlike.Core.Imaging.MountedImageInfo { MountDir = mount, ImageFile = @"D:\perso.wim", Index = 1, Status = "Ok" };
        world.Files.AddFile(mount + @"\travail.txt", "non enregistré");
        switch (how)
        {
            case "abandon":
                var journal = Journals(world).Interrupted(Root)!;
                await Journals(world).AbandonAsync(journal, new PlanExecutor(world, world, world.Dism), DefaultToolLocator.Instance);
                break;
            case "reprise":
                var result = await Run(world, plan, await Analyze(world, plan));
                Assert.Contains(":mount.verify:", result.FailedStepId, StringComparison.Ordinal);
                break;
            default:
                var opening = plan.Steps.First(s => s.OpensScope is not null).Id;
                await new PlanExecutor(world, world, world.Dism).ExecuteAsync(plan, new ExecutionOptions { StartAtStepId = opening });
                break;
        }

        Assert.Equal(@"D:\perso.wim", world.Mounts[mount].ImageFile);
        Assert.Equal("non enregistré", world.Files.ReadAllText(mount + @"\travail.txt"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cut_while_a_scope_is_left_out_leaves_it_out(bool isMissing)
    {
        // Winre.wim absent, ou son montage facultatif en échec : ses étapes sont écartées une à une.
        InterruptedWorld Start()
        {
            var world = Create(hasWinRe: !isMissing);
            if (!isMissing)
            {
                world.Failing.Add(@"/Mount-Image /ImageFile:""C:\NTLike\Temp\re");
            }

            return world;
        }

        var plan = Plan(new Choices { IsWinReOptional = true });
        var whole = Start();
        Assert.True((await Run(whole, plan, null)).Completed);
        for (var cut = 1; cut <= whole.Writes; cut++)
        {
            var world = Start();
            world.DieAt(cut);
            await Run(world, plan, null);
            world.Revive();
            var result = await Run(world, plan, await Analyze(world, plan));
            Assert.True(result.Completed, $"Coupure {cut} : {result.Error}");
            Assert.True(Results(whole).SequenceEqual(Results(world)), $"Coupure {cut}");
        }
    }

    [Theory]
    [InlineData("export.wim", "export")]
    [InlineData("assembler", "iso")]
    [InlineData("suite.msu", "paquets-suite")]
    public async Task A_step_that_stopped_the_build_is_done_again(string command, string step)
    {
        var world = Create();
        world.Failing.Add(command);
        Assert.False((await Run(world, Plan(new Choices()), null)).Completed);
        var journal = Journals(world).Resumable(Root)!;
        Assert.Contains($":{step}:", journal.Steps[journal.StoppedStep].Id, StringComparison.Ordinal);
        Assert.Contains("en échec", journal.StopText, StringComparison.Ordinal);

        world.Failing.Clear();
        var result = await Run(world, Plan(new Choices()), await Analyze(world, Plan(new Choices())));

        Assert.True(result.Success, result.Error);
        var whole = Create();
        await Run(whole, Plan(new Choices()), null);
        Assert.Equal(Results(whole), Results(world));
    }

    [Theory]
    [InlineData("assembler", "iso", false)]
    [InlineData("suite.msu", "paquets-suite", true)]
    [InlineData("pilote.inf", "pilotes", true)]
    public async Task A_failure_written_just_before_the_cut_is_done_again(string command, string step, bool isMounted)
    {
        // Coupée entre l'inscription de l'échec et le retour arrière ; ou journal d'avant, qui gardait l'échec d'une construction arrêtée.
        var world = Create();
        world.Failing.Add(command);
        var plan = Plan(new Choices());
        var index = plan.Steps.FindIndex(s => s.Id.Contains($":{step}:", StringComparison.Ordinal));
        for (var cut = 1; Read()?.Steps[index].State != JournalStepState.Failed; cut++)
        {
            world = Create();
            world.Failing.Add(command);
            world.DieAt(cut);
            await Run(world, plan, null);
            world.Revive();
        }

        Assert.Equal(isMounted, world.Mounts.Count > 0);
        world.Failing.Clear();
        var resume = await Analyze(world, plan);
        Assert.False(resume!.Journal.Steps[index].IsFinished);
        var result = await Run(world, plan, resume);

        Assert.True(result.Success, result.Error);
        var whole = Create();
        await Run(whole, plan, null);
        Assert.Equal(Results(whole), Results(world));

        BuildJournal? Read() => Journals(world).List(Root).FirstOrDefault();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Starting_at_a_step_keeps_what_the_build_had_done(bool isCorrected)
    {
        // Un pilote refusé, puis l'ISO refaite seule : les pilotes manquent toujours.
        var world = Create();
        world.Failing.Add("pilote.inf");
        var plan = Plan(new Choices());
        await Run(world, plan, null);
        var before = Journals(world).List(Root).Single();
        Assert.Equal(BuildState.CompletedWithErrors, before.State);
        var step = plan.Steps.Single(s => s.Id.Contains(isCorrected ? ":support:" : ":iso:", StringComparison.Ordinal)).Id;
        if (isCorrected)
        {
            world.Failing.Clear();
        }

        var journal = BuildJournal.StartingAt(plan, step, before);
        var result = await new PlanExecutor(world, world, world.Dism).ExecuteAsync(plan, new ExecutionOptions { StartAtStepId = step, Journal = journal, LogFile = Root + @"\Logs\deux.log" });

        Assert.True(result.Completed, result.Error);
        var after = Journals(world).List(Root).Single();
        if (isCorrected)
        {
            Assert.Equal(BuildState.Succeeded, after.State);
            return;
        }

        Assert.False(result.Success);
        Assert.Equal((BuildState.CompletedWithErrors, before.Id), (after.State, after.Id));
        Assert.Equal(before.Steps.Select(s => (s.Id, s.State, s.Error, s.Report.Count)), after.Steps.Select(s => (s.Id, s.State, s.Error, s.Report.Count)));
        Assert.Single(after.Resumed);
        Assert.Contains(Root + @"\Logs\deux.log", after.Logs);
        Assert.Contains("échec", world.Files.ReadAllText(after.Report!), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Starting_after_an_image_that_was_never_saved_does_not_count_its_steps()
    {
        var (world, _) = await Stop(new Choices(), "fichiers");
        var plan = Plan(new Choices());
        var earlier = Journals(world).Interrupted(Root)!;

        var journal = BuildJournal.StartingAt(plan, plan.Steps[^1].Id, earlier);

        Assert.Equal(["support", "mount.verify"], journal.Steps.Where(s => s.IsFinished).Select(s => s.Id.Split(':')[1]));
    }

    [Fact]
    public async Task A_corrected_step_after_a_failure_does_not_start_everything_again()
    {
        var world = Create();
        world.Failing.Add("sortie.iso");
        await Run(world, Plan(new Choices()), null);

        var resume = await Analyze(world, Plan(new Choices { Iso = "autre.iso" }));

        Assert.Equal("iso", Name(resume!));
        Assert.Equal(0, resume!.RedoneSteps);
    }

    [Fact]
    public async Task Abandon_leaves_nothing_mounted()
    {
        var (world, _) = await Stop(new Choices(), "winre-paquets");
        Assert.Equal(2, world.Mounts.Count);
        world.Revive(afterPowerCut: true);
        var journal = Journals(world).Interrupted(Root)!;
        var result = await new PlanExecutor(world, world, world.Dism).ExecuteAsync(BuildResume.AbandonPlan(journal, DefaultToolLocator.Instance));
        Assert.True(result.Success, result.Error);
        Assert.Empty(world.Mounts);
        Assert.DoesNotContain(world.Files.Directories, d => d.StartsWith(Root + @"\Temp", StringComparison.Ordinal));
    }

    /// <summary>Après un plantage, le programme de DISM qui sert l'image continue ; après une coupure de courant, il faut la remonter.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Abandon_remounts_only_an_image_that_needs_it(bool afterPowerCut)
    {
        var (world, _) = await Stop(new Choices(), "fichiers");
        world.Revive(afterPowerCut);
        world.Commands.Clear();

        var result = await Journals(world).AbandonAsync(Journals(world).Interrupted(Root)!, new PlanExecutor(world, world, world.Dism), DefaultToolLocator.Instance);

        Assert.True(result.Success, result.Error);
        Assert.Empty(world.Mounts);
        Assert.Equal(afterPowerCut, world.Commands.Exists(c => c.Contains("/Remount-Image", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task The_journal_survives_a_damaged_file()
    {
        var (world, resume) = await Stop(new Choices(), "fichiers");
        var folder = resume.Journal.Folder;
        var text = world.Files.ReadAllText(folder + @"\journal.json");
        for (var length = 0; length < text.Length; length += 97)
        {
            world.Files.AddFile(folder + @"\journal.json", text[..length]);
            Assert.NotNull(Journals(world).Interrupted(Root));
        }

        world.Files.Delete(folder + @"\journal.json", recurse: false);
        Assert.NotNull(Journals(world).Interrupted(Root));
    }

    [Fact]
    public void Fingerprints_hold_no_secret()
    {
        var masker = new SecretMasker(["S3cret!"]);
        PlanStep Step(string password) => TestPlans.Step("x", new WriteTextFileAction(@"C:\a.xml", password) { Sensitive = true }, new PowerShellAction("net use /user:x " + password), TestPlans.Run("/password:" + password));

        Assert.Equal(StepFingerprint.Of(Step("S3cret!"), masker), StepFingerprint.Of(Step("Autre1!"), new SecretMasker(["Autre1!"])));
        Assert.NotEqual(StepFingerprint.Of(TestPlans.Step("x", new WriteTextFileAction(@"C:\a", "1"))), StepFingerprint.Of(TestPlans.Step("x", new WriteTextFileAction(@"C:\a", "2"))));
    }

    /// <summary>Ce qui change un snapin, une commande, un dossier ou une image change son étape ; un secret, jamais.</summary>
    [Fact]
    public void What_changes_the_result_of_a_step_changes_its_fingerprint()
    {
        static Preset Create(Action<Preset>? change = null)
        {
            var preset = new Preset
            {
                Name = "Poste",
                Settings = { OemFolder = @"D:\p\oem", Appearance = new AppearanceOptions { Wallpaper = @"D:\p\fond.jpg" }, DefaultAppAssociations = @"D:\p\associations.xml" },
                Commands = [new BuildCommandItem { Name = "Avant", Stage = BuildStage.BeforeBuild, Kind = BuildCommandKind.PowerShell, Path = @"D:\p\etape.ps1" }],
                PostSetup = { Software = [new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Exe, Source = @"D:\p\7z.exe", Arguments = "/S", SecretArguments = new SecretValue { Data = "S3cret!" } }] },
                Deployment = { Fog = { Enabled = true, GenerateSnapins = true, ServerUrl = "http://fog", ApiToken = new SecretValue { Data = "J3ton!" }, Publish = { Enabled = true, UploadSnapins = true } } },
            };
            change?.Invoke(preset);
            return preset;
        }

        static BuildPlan Build(Preset preset)
        {
            var request = TestSupport.TestContexts.IsoRequest(1);
            request.Timestamp = Date;
            return new PlanBuilder().Build(preset, request);
        }

        var plan = Build(Create());
        List<string> Changed(Action<Preset> change)
        {
            var other = Build(Create(change));
            Assert.Equal(plan.Steps.Select(s => s.Id), other.Steps.Select(s => s.Id));
            return [.. plan.Steps.Zip(other.Steps).Where(p => StepFingerprint.Of(p.First) != StepFingerprint.Of(p.Second)).Select(p => StepFingerprint.Name(p.First.Id))];
        }

        var snapin = plan.Steps.Single(s => s.Actions.OfType<FogSnapinPackAction>().Any());
        Assert.Contains(StepFingerprint.Name(snapin.Id), Changed(p => p.PostSetup.Software[0].Arguments = "/AUTRE"));
        Assert.Contains(StepFingerprint.Name(snapin.Id), Changed(p => p.PostSetup.Software[0].Detection = new SoftwareDetection { Kind = DetectionKind.File, Path = @"C:\7z.exe" }));
        Assert.Contains("global:fog-publish", Changed(p => p.Deployment.Fog.StorageGroupId = 3));
        Assert.Empty(Changed(p =>
        {
            p.PostSetup.Software[0].SecretArguments!.Data = "Autre1!";
            p.Deployment.Fog.ApiToken!.Data = "Autre2!";
        }));

        Assert.Equal([@"D:\p\7z.exe"], StepFingerprint.Inputs(snapin, plan.Layout));
        var inputs = plan.Steps.SelectMany(s => StepFingerprint.Inputs(s, plan.Layout)).ToHashSet();
        Assert.Superset(new HashSet<string> { @"D:\p\etape.ps1", @"D:\p\oem", @"D:\p\fond.jpg", @"D:\p\associations.xml" }, inputs);

        // Un pilote donné par son .inf : ses autres fichiers sont à côté.
        Assert.Equal([@"D:\Pilotes\reseau", @"D:\audio.inf"], new[] { @"D:\Pilotes\reseau\carte.inf", @"D:\audio.inf" }
            .SelectMany(p => StepFingerprint.Inputs(
                new PlanStep { Id = "pilote", Title = "Pilote", Phase = PlanPhase.Drivers, Actions = [new RunProcessAction("dism.exe", $"/Image:C:\\Mount /Add-Driver /Driver:\"{p}\"")] },
                plan.Layout)));
    }

    private static string Name(BuildResume resume) => resume.Journal.Steps[resume.NextStep].Id.Split(':')[1];

    private static BuildJournals Journals(InterruptedWorld world) => new(world) { IsAlive = _ => false };

    private static async Task<BuildResume?> Analyze(InterruptedWorld world, BuildPlan plan) =>
        Journals(world).Resumable(Root) is { } journal ? await BuildResume.AnalyzeAsync(journal, plan, world, world.Dism, DefaultToolLocator.Instance) : null;

    private static async Task<ExecutionResult> Run(InterruptedWorld world, BuildPlan plan, BuildResume? resume)
    {
        var executor = new PlanExecutor(world, world, world.Dism) { DelayAsync = (_, _) => Task.CompletedTask };
        try
        {
            return await executor.ExecuteAsync(plan, new ExecutionOptions { Journal = resume is null ? BuildJournal.For(plan) : null, Resume = resume });
        }
        catch (InterruptedWorld.KilledException) when (world.IsDead)
        {
            return new ExecutionResult { Error = "arrêté" };
        }
    }

    /// <summary>Construction arrêtée au milieu de la première étape de ce nom.</summary>
    private static async Task<(InterruptedWorld World, BuildResume Resume)> Stop(Choices choices, string step)
    {
        var world = Create();
        world.DieAt(WritesBefore(choices, step) + 1);
        await Run(world, Plan(choices), null);
        world.Revive();
        return (world, (await Analyze(world, Plan(choices)))!);
    }

    /// <summary>Nombre d'écritures jusqu'à l'inscription du début de cette étape au journal, comprise.</summary>
    private static int WritesBefore(Choices choices, string step)
    {
        var world = Create();
        var count = 0;
        var observer = new Counter(id =>
        {
            if (count == 0 && (":" + id).Contains($":{step}:", StringComparison.Ordinal))
            {
                count = world.Writes;
            }
        });
        var plan = Plan(choices);
        new PlanExecutor(world, world, world.Dism).ExecuteAsync(plan, new ExecutionOptions { Journal = BuildJournal.For(plan) }, observer).GetAwaiter().GetResult();
        return count;
    }

    private sealed class Counter(Action<string> started) : IExecutionObserver
    {
        public void StepStarted(PlanStep step, int stepNumber, int stepCount)
        {
        }

        public void ActionStarted(PlanStep step, PlanAction action) => started(step.Id);

        public void Output(string line)
        {
        }

        public void Progress(double percent)
        {
        }

        public void Warning(string message)
        {
        }

        public void StepCompleted(PlanStep step, StepResult result)
        {
        }
    }

    private static string Image(string mark, bool hasWinRe = true) => JsonSerializer.Serialize(new Dictionary<int, Dictionary<string, string>>
    {
        [1] = !hasWinRe ? new() { ["système.txt"] = mark } : new() { ["système.txt"] = mark, ["Winre.wim"] = JsonSerializer.Serialize(new Dictionary<int, Dictionary<string, string>> { [1] = new() { ["re.txt"] = "re" } }) },
        [2] = new() { ["système.txt"] = "deux" },
    });

    private static InterruptedWorld Create(bool hasWinRe = true)
    {
        var world = new InterruptedWorld();
        world.Files.AddFile(Source + @"\setup.exe", "setup").AddFile(Source + @"\sources\install.wim", Image("un", hasWinRe)).AddDirectory(Root + @"\Temp");
        return world;
    }

    /// <summary>Fichiers qui comptent : le support et les résultats, sans le journal ni les fichiers de travail.</summary>
    private static List<string> Results(InterruptedWorld world) => [.. world.Files.Files.Where(f => f.Key.StartsWith(Root + @"\Media", StringComparison.OrdinalIgnoreCase) || f.Key.StartsWith(Source, StringComparison.OrdinalIgnoreCase) || (f.Key.StartsWith(Root + @"\Output", StringComparison.OrdinalIgnoreCase) && !f.Key.Contains(".rapport.", StringComparison.Ordinal)))
        .Select(f => $"{f.Key} = {f.Value.Content}").Order(StringComparer.Ordinal)];

    /// <summary>Plan de la même forme que ceux de NTLike : support recopié, éditions montées, WinRE dans la première, reconstruction, ISO.</summary>
    private static BuildPlan Plan(Choices choices)
    {
        var steps = new List<PlanStep>();
        var media = choices.InPlace ? Source : Root + @"\Media";
        var wim = media + @"\sources\install.wim";
        void Add(string scope, string name, PlanAction[] actions, PlanAction[]? last = null, ScopeOpen? opens = null, ScopeClose? closes = null, ScopeCommit? commits = null, StepProof? proof = null, FailurePolicy policy = FailurePolicy.Abort, PlanPhase phase = PlanPhase.Files) =>
            steps.Add(new PlanStep
            {
                Id = $"{scope}:{name}:{steps.Count + 1:D3}",
                Title = name == "paquets-suite" ? "DISM suite" : "Étape " + name,
                Phase = phase,
                Actions = [.. actions],
                Finally = [.. last ?? []],
                OpensScope = opens,
                ClosesScope = closes,
                Commits = commits,
                Proof = proof,
                OnFailure = policy,
            });

        static RunProcessAction Dism(string arguments) => new("dism.exe", arguments);
        static PlanAction[] Rollback(string mount) => [Dism($"/Unmount-Image /MountDir:\"{mount}\" /Discard") with { AllowFailure = true }, Dism("/Cleanup-Mountpoints") with { AllowFailure = true }];

        Add("global", "support", choices.InPlace ? [new RunProcessAction("outil.exe", "vérifier " + Root + @"\Mount")] : [new DeletePathAction(media), new CopyAction(Source, media)], phase: PlanPhase.Prepare);
        foreach (var index in new[] { 1, 2 })
        {
            var (scope, mount) = ($"install#{index}", Root + @"\Mount\Install");
            Add(scope, "mount.verify", [new CreateDirectoryAction(mount), new RunProcessAction("outil.exe", "vérifier " + mount)], phase: PlanPhase.Mount);
            Add(scope, "mount", [Dism($"/Mount-Image /ImageFile:\"{wim}\" /Index:{index} /MountDir:\"{mount}\"")], opens: new ScopeOpen(scope, Rollback(mount)) { MountDirectory = mount, ImageFile = wim }, phase: PlanPhase.Mount);
            if (choices.HasExtraStep)
            {
                Add(scope, "ajout", [new MessageAction("ajout")]);
            }

            Add(scope, "paquets", [Dism($"/Image:\"{mount}\" /Add-Package /PackagePath:{choices.FirstPackage}")], phase: PlanPhase.Updates);
            if (choices.Commits)
            {
                var copy = choices.Copies ? Root + $@"\Constructions\point-{index}.wim" : null;
                Add(scope, "point", [Dism($"/Commit-Image /MountDir:\"{mount}\""), .. copy is null ? Array.Empty<PlanAction>() : [new CopyAction(wim, copy)]], commits: new ScopeCommit(scope, copy));
            }

            Add(scope, "paquets-suite", [Dism($"/Image:\"{mount}\" /Add-Package /PackagePath:suite.msu")], phase: PlanPhase.Updates);
            if (index == 1)
            {
                var (re, work) = (Root + @"\Mount\WinRE", Root + @"\Temp\re\winre.wim");
                Add("winre#1", "mount", [new CreateDirectoryAction(re), new RunProcessAction("outil.exe", $"copier {mount}\\Winre.wim {work}"), Dism($"/Mount-Image /ImageFile:\"{work}\" /Index:1 /MountDir:\"{re}\"")],
                    opens: new ScopeOpen("winre#1", [.. Rollback(re), new DeletePathAction(Root + @"\Temp\re")]) { MountDirectory = re, ImageFile = work, RequiredFile = mount + @"\Winre.wim" }, phase: PlanPhase.Mount, policy: choices.IsWinReOptional ? FailurePolicy.Continue : FailurePolicy.Abort);
                Add("winre#1", "winre-paquets", [Dism($"/Image:\"{re}\" /Add-Package /PackagePath:re.msu")]);
                Add("winre#1", "winre-fichier", [new WriteTextFileAction(re + @"\note.txt", "re")]);
                Add("winre#1", "commit", [Dism($"/Commit-Image /MountDir:\"{re}\"")], phase: PlanPhase.Unmount);
                Add("winre#1", "unmount", [Dism($"/Unmount-Image /MountDir:\"{re}\" /Discard"), new RunProcessAction("outil.exe", $"copier {work} {mount}\\Winre.wim")], closes: new ScopeClose("winre#1"), phase: PlanPhase.Unmount);
            }

            Add(scope, "pilotes", [Dism($"/Image:\"{mount}\" /Add-Driver /PackagePath:pilote.inf")], policy: FailurePolicy.Continue);
            Add(scope, "fichiers", [new WriteTextFileAction(mount + @"\bonjour.txt", choices.Late), new WriteTextFileAction(mount + @"\deux.txt", "2")]);
            Add(scope, "commit", [Dism($"/Commit-Image /MountDir:\"{mount}\"")], commits: new ScopeCommit(scope), phase: PlanPhase.Unmount);
            Add(scope, "unmount", [Dism($"/Unmount-Image /MountDir:\"{mount}\" /Discard")], closes: new ScopeClose(scope), phase: PlanPhase.Unmount);
        }

        Add("global", "export", [new DeletePathAction(Root + @"\Temp\export.wim"), new RunProcessAction("outil.exe", $"copier {wim} {Root}\\Temp\\export.wim"), new RunProcessAction("outil.exe", $"copier {Root}\\Temp\\export.wim {media}\\sources\\install.esd"), new DeletePathAction(wim)],
            proof: new StepProof(wim, media + @"\sources\install.esd"), phase: PlanPhase.Export);
        Add("global", "réponses", [new WriteTextFileAction(media + @"\autounattend.xml", "<unattend/>")], phase: PlanPhase.Media);
        Add("global", "iso", [new CreateDirectoryAction(Root + @"\Output"), new RunProcessAction("outil.exe", $"assembler {media} {Root}\\Output\\{choices.Iso}")], phase: PlanPhase.Iso);
        return new BuildPlan
        {
            PresetName = "Poste",
            Layout = new WorkspaceLayout(Root),
            CreatedAt = Date,
            Identity = BuildIdentity.For("Poste", Date, Root),
            Contents = new BuildContents { SourcePath = Source, ModifiesSource = choices.InPlace, Outputs = [("ISO", $@"{Root}\Output\{choices.Iso}")] },
            Steps = steps,
        };
    }
}
