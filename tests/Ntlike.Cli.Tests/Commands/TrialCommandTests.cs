using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Trials;
using Ntlike.Tests.Shared;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>Commandes « ntlike trial », avec une fausse machine et de vrais fichiers.</summary>
public sealed class TrialCommandTests : IDisposable
{
    private const string Password = "Secret-9876";

    private readonly CliTestHost _host = CliTestHost.Windows();
    private readonly TemporaryDirectory _directory = new();
    private readonly FakeTrialHost _trials = new() { States = [TrialSamples.Over, TrialSamples.Over] };

    public TrialCommandTests()
    {
        _host.Width = 400;
        var files = LocalPathFileSystem.ForThisComputer();
        _host.Services.AddSingleton<IFileSystem>(files);
        _host.Services.AddSingleton<ITrialHost>(_trials);
        _host.Services.AddSingleton(sp => new TrialRunner(_trials, sp.GetRequiredService<ITrialDiskReader>(), files, sp.GetRequiredService<TrialStore>())
        {
            Delay = (_, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            },
        });
    }

    private string Workspace => _directory.File("travail");

    private string Image => _directory.Write("image.iso", "x");

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Run_installs_checks_and_keeps_the_report()
    {
        var page = _directory.File("essai.html");

        var result = Run("run", Preset(), Image, "-o", page);

        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Contains("Rapport : " + page, result.Output);
        Assert.Contains("Windows 11", File.ReadAllText(page));
        Assert.Equal(["create", "start media"], _trials.Calls.Take(2));
        Assert.Contains("remove", _trials.Calls);
        Assert.Equal("admin", Assert.Single(_trials.Accounts).User);
        Assert.DoesNotContain(Password, result.All + File.ReadAllText(page) + string.Concat(Directory.EnumerateFiles(Workspace, "*.json", SearchOption.AllDirectories).Select(File.ReadAllText)));

        var listed = JsonNode.Parse(Run("list", "--json").Output)!.AsArray();
        Assert.Equal("Poste comptabilité", (string?)Assert.Single(listed)!["preset"]);
    }

    [Fact]
    public void Run_returns_10_when_a_check_fails()
    {
        var preset = TrialSamples.Preset(Password);
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "absent" });

        var failed = Run("run", Preset(preset), Image);

        Assert.Equal(ExitCodes.ChecksFailed, failed.ExitCode);
        Assert.Contains("absent", failed.Output);

        // Un contrôle ignoré n'a pas d'effet sur le code.
        Assert.Equal(ExitCodes.Success, Run("run", Preset(preset), Image, "--ignore", "absent").ExitCode);
    }

    [Fact]
    public void What_if_creates_nothing()
    {
        var result = Run("run", Preset(), Image, "--what-if", "--scenario", "twoDisks", "--scenario", "powerCut", "--memory", "6144", "--switch", "Labo");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("6144 Mo", result.Output);
        Assert.Contains("Labo", result.Output);
        Assert.Contains("Deux disques, Coupure de courant", result.Output);
        Assert.Empty(_trials.Calls);
        Assert.Empty(new DirectoryInfo(_directory.Path).EnumerateDirectories("Essais", SearchOption.AllDirectories));
    }

    [Fact]
    public void The_last_build_of_the_preset_gives_the_image()
    {
        var preset = Preset();
        Assert.Contains("Aucune construction de ce preset", Run("run", preset).Errors);

        var image = Image;
        var journal = new BuildJournal { Id = "20261229-080000-ABCDEF", Workspace = HostPaths.ToAbsolute(Workspace), Preset = "Poste comptabilité", State = BuildState.Succeeded, Started = _host.Host.Now, Updated = _host.Host.Now };
        journal.Outputs = [new JournalOutput("ISO", HostPaths.ToAbsolute(image), 1)];
        new BuildJournals(LocalPathFileSystem.ForThisComputer()).Save(journal);

        var result = Run("run", preset, "--json");

        // La fausse machine ne porte pas la marque de cette construction.
        Assert.True(result.ExitCode == ExitCodes.ChecksFailed, result.All);
        Assert.Equal(journal.Id, (string?)JsonNode.Parse(result.Output)!["image"]!["buildId"]);
        Assert.Equal(ExitCodes.InvalidArguments, Run("run", preset, "--build", "1999").ExitCode);
        Assert.Equal(ExitCodes.Success, Run("run", preset, "--build", "20261229-08", "--what-if").ExitCode);
    }

    [Fact]
    public void The_edition_is_the_one_of_the_preset_and_a_missing_one_is_refused()
    {
        var image = _directory.File("install.wim");
        File.WriteAllBytes(image, TestWim.Create(("Windows 11 Famille", "Core", "fr-FR", 1), ("Windows 11 Professionnel", "Professional", "fr-FR", 1)));
        var preset = TrialSamples.Preset(Password);
        preset.Unattend.EditionName = "Windows 11 Professionnel";

        var result = Run("run", Preset(preset), image, "--what-if");
        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        Assert.Contains("2 Windows 11 Professionnel", result.Output);
        Assert.DoesNotContain(TrialIssues.Edition, result.All);
        Assert.Contains("1 Windows 11 Famille", Run("run", Preset(preset), image, "--what-if", "--index", "1").Output);

        var missing = Run("run", Preset(preset), image, "--what-if", "--index", "7");
        Assert.NotEqual(ExitCodes.Success, missing.ExitCode);
        Assert.Contains(TrialIssues.Edition, missing.All);

        preset.Unattend.EditionName = null;
        Assert.Contains(TrialIssues.Edition, Run("run", Preset(preset), image, "--what-if").All);
    }

    [Fact]
    public void An_edition_has_the_name_that_info_shows()
    {
        // Image traduite : elle porte un nom, DISM en montre un autre.
        var image = _directory.File("install.wim");
        File.WriteAllBytes(image, TestWim.CreateTranslated(("Windows 11 Home", "Windows 11 Famille", "Core"), ("Windows 11 Enterprise Evaluation", "Version d'évaluation de Windows 11 Entreprise", "EnterpriseEval")));
        var preset = TrialSamples.Preset(Password);
        Assert.Contains("(Windows 11 Famille) essayée", Run("run", Preset(preset), image, "--what-if").All);
        foreach (var name in new[] { "Version d'évaluation de Windows 11 Entreprise", "Windows 11 Enterprise Evaluation" })
        {
            preset.Unattend.EditionName = name;
            var text = Run("run", Preset(preset), image, "--what-if").All;
            Assert.Contains("2 Version d'évaluation de Windows 11 Entreprise", text);
            Assert.DoesNotContain("Enterprise", text);
            Assert.DoesNotContain(TrialIssues.Edition, text);
        }

        var edition = JsonNode.Parse(Run("run", Preset(preset), image, "--what-if", "--json").Output)!["edition"]!;
        Assert.Equal("Version d'évaluation de Windows 11 Entreprise", (string?)edition["name"]);
        Assert.Equal("Windows 11 Enterprise Evaluation", (string?)edition["imageName"]);
    }

    [Fact]
    public void The_password_of_another_administrator_comes_from_the_environment()
    {
        _host.Host.Variables["ESSAI_MDP"] = Password;
        var preset = new Preset { Name = "Sans compte" };

        var result = Run("run", Preset(preset), Image, "--user", "labo", "--password-env", "ESSAI_MDP");

        Assert.Equal("labo", Assert.Single(_trials.Accounts).User);
        Assert.DoesNotContain(Password, result.All);
        Assert.Equal(ExitCodes.InvalidArguments, Run("run", Preset(preset), Image, "--password-env", "ESSAI_MDP").ExitCode);
    }

    [Theory]
    [InlineData(TrialHostState.NotElevated, ExitCodes.NotElevated)]
    [InlineData(TrialHostState.RestartRequired, ExitCodes.RestartRequired)]
    [InlineData(TrialHostState.NotEnabled, ExitCodes.Error)]
    public void A_computer_that_is_not_ready_is_refused(TrialHostState state, int code)
    {
        _trials.Status = _trials.Status with { State = state };

        Assert.Equal(code, Run("run", Preset(), Image).ExitCode);
        Assert.Equal(code, Run("host").ExitCode);
        Assert.Empty(_trials.Calls);
    }

    [Fact]
    public void Hyper_V_is_enabled_only_after_an_answer()
    {
        _trials.Status = _trials.Status with { State = TrialHostState.NotEnabled };
        Assert.Equal(ExitCodes.InvalidArguments, Run("host", "--enable").ExitCode);

        _host.Interactive = true;
        _host.Input.Add("n");
        Assert.Equal(ExitCodes.Cancelled, Run("host", "--enable").ExitCode);
        Assert.Equal(0, _trials.Enabled);

        _host.Interactive = false;
        Assert.Equal(ExitCodes.RestartRequired, Run("host", "--enable", "--yes").ExitCode);
        Assert.Equal(1, _trials.Enabled);
    }

    [Fact]
    public void Results_are_shown_compared_and_deleted()
    {
        var store = new TrialStore(LocalPathFileSystem.ForThisComputer());
        var layout = new WorkspaceLayout(HostPaths.ToAbsolute(Workspace));
        store.Save(TrialSamples.Report("20261227-214000-AAAAAA", TrialSamples.Start.AddDays(-1), isBetter: true), layout);
        store.Save(TrialSamples.Report("20261228-214000-BBBBBB", TrialSamples.Start), layout);

        var last = Run("show");
        Assert.Contains("20261228-214000-BBBBBB", last.Output);
        Assert.Contains("Suite bureautique 2027", last.Output);
        Assert.Equal("20261227-214000-AAAAAA", JsonDocument.Parse(Run("show", "20261227", "--json").Output).RootElement.GetProperty("id").GetString());

        var worse = Run("compare", "20261227-214000-AAAAAA", "20261228-214000-BBBBBB");
        Assert.Equal(ExitCodes.ChecksFailed, worse.ExitCode);
        Assert.Contains("Suite bureautique 2027", worse.Output);
        Assert.Equal(ExitCodes.Success, Run("compare", "20261228-214000-BBBBBB", "20261227-214000-AAAAAA").ExitCode);

        Assert.Equal(ExitCodes.Success, Run("delete", "20261228-214000-BBBBBB").ExitCode);
        Assert.Single(store.List(layout));
        Assert.Equal(ExitCodes.InvalidArguments, Run("show", "20261228-214000-BBBBBB").ExitCode);
    }

    [Fact]
    public void Clean_leaves_running_trials_and_asks_for_kept_machines()
    {
        TrialLeftover Machine(string letter, bool kept = false, bool busy = false) => new() { Name = $"{TrialMachine.Prefix}20261228-214000-{letter}-1", Folder = @"D:\Essais\" + letter, Kept = kept, Busy = busy, Bytes = 1 << 30 };
        _trials.Leftovers.AddRange([Machine("A"), Machine("B", kept: true), Machine("C", busy: true)]);

        Assert.Contains("Reste d'un essai coupé", Run("clean", "--what-if").Output);
        Assert.Equal(3, _trials.Leftovers.Count);

        Assert.Contains("Effacée", Run("clean").Output);
        Assert.Equal(["B", "C"], _trials.Leftovers.Select(m => m.Folder[^1..]));

        Assert.Equal(ExitCodes.InvalidArguments, Run("clean", "--kept").ExitCode);
        Assert.Equal(ExitCodes.Success, Run("clean", "--kept", "--yes").ExitCode);
        Assert.Equal(["C"], _trials.Leftovers.Select(m => m.Folder[^1..]));
    }

    private string Preset(Preset? preset = null)
    {
        preset ??= TrialSamples.Preset(Password);
        return _directory.Write("essai.ntlike.json", PresetSerializer.Save(preset));
    }

    private CliResult Run(string command, params string[] args) => _host.Run(["trial", command, .. args, "--workspace", Workspace]);
}
