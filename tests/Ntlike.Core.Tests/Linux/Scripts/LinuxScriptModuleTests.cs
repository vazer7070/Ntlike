using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Scripts;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Linux.Scripts;

/// <summary>Scripts de l'utilisateur dans une image Linux.</summary>
public sealed class LinuxScriptModuleTests
{
    [Theory]
    [InlineData("a  b\tc", "a|b|c")]
    [InlineData("'a b' \"c d\"e", "a b|c de")]
    [InlineData("\"a\\\"b\" 'c\\d' e\\ f", "a\"b|c\\d|e f")]
    [InlineData("\"C:\\x\" ''", "C:\\x|")]
    [InlineData("$HOME *", "$HOME|*")]
    [InlineData(null, "")]
    [InlineData("  ", "")]
    public void Arguments_are_split_like_a_shell(string? line, string expected)
    {
        var words = LinuxArguments.Split(line);
        Assert.Equal(expected, string.Join('|', words!));
    }

    [Theory]
    [InlineData("'a")]
    [InlineData("a \"b")]
    public void Open_quotes_are_refused(string line) => Assert.Null(LinuxArguments.Split(line));

    [Fact]
    public void Secret_arguments_reach_the_script_and_nothing_else()
    {
        const string secret = "S3cr'et du $domaine";
        var plan = LinuxStepTrial.Plan(l => l.Scripts.Items.AddRange(
        [
            new() { Name = "Dans un mot", Content = "printf '%s\\n' \"$@\"", Arguments = "-p '{secret}' --mot={secret}", SecretArguments = SecretValue.FromPlain(secret) },
            new() { Name = "À la fin", Content = "printf '%s\\n' \"$@\"", Arguments = "-u moi", SecretArguments = SecretValue.FromPlain("-p 'un deux'") },
        ]));

        Assert.DoesNotContain("S3cr", PlanTextRenderer.Render(plan));
        Assert.All(LinuxStepTrial.Scripts(plan), s => Assert.DoesNotContain("S3cr", s.Text()));
        if (LinuxStepTrial.IsAvailable)
        {
            using var trial = new LinuxStepTrial();
            Assert.Equal($"-p\n{secret}\n--mot={secret}\n-u\nmoi\n-p\nun deux\n", trial.Run(plan));
        }
    }

    [Fact]
    public void Files_keep_their_interpreter_whatever_their_line_ends()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/s.sh", "\uFEFF#!/bin/sh -e\r\necho \"$0 $NTL_MOMENT\"\r\nfalse\r\necho non\r\n");
        var text = trial.Run(LinuxStepTrial.Plan(l => l.Scripts.Items.Add(new() { Name = "x", Path = trial.In("/s.sh"), SuccessExitCodes = [1] })));

        Assert.EndsWith("/01-s.sh install\n", text);
    }

    /// <summary>Les scripts de première session partagent une étape : chaque secret y a sa variable, et chaque session le reçoit.</summary>
    [Fact]
    public void Secrets_of_the_first_session_reach_each_user()
    {
        const string secret = "S3cr'et du $domaine";
        var plan = LinuxStepTrial.Plan(l => l.Scripts.Items.AddRange(
        [
            new() { Name = "Un", Moment = LinuxScriptMoment.FirstLogin, Content = "printf '%s\\n' \"$@\" >>\"$HOME/vu\"", Arguments = "-p '{secret}'", SecretArguments = SecretValue.FromPlain(secret) },
            new() { Name = "Deux", Moment = LinuxScriptMoment.FirstLogin, Content = "printf '%s\\n' \"$@\" >>\"$HOME/vu\"", Arguments = "sans secret" },
            new() { Name = "Trois", Moment = LinuxScriptMoment.FirstLogin, Content = "printf '%s\\n' \"$@\" >>\"$HOME/vu\"", SecretArguments = SecretValue.FromPlain("S3cret 'un deux'") },
        ]));

        var script = LinuxStepTrial.Scripts(plan).Single(s => s.Name.EndsWith("scripts-first-login", StringComparison.Ordinal));
        Assert.Equal(
            [("SECRET_01_1", secret), ("SECRET_03_1", "S3cret"), ("SECRET_03_2", "un deux")],
            script.Secrets.Select(s => (s.Key, s.Value)).OrderBy(s => s.Key, StringComparer.Ordinal));
        Assert.DoesNotContain("S3cr", script.Text());
        Assert.DoesNotContain("S3cr", PlanTextRenderer.Render(plan));
        Assert.DoesNotContain("un deux", script.Text());
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        LinuxStepTrial.Functions($"NTL_TARGET={trial.Root}\n{string.Concat(script.Secrets.Select(v => $"{v.Key}={LinuxShell.Quote(v.Value)}\n"))}", script.Body);
        var folder = trial.In("/session");
        Directory.CreateDirectory(folder);
        LinuxStepTrial.Functions($"HOME={folder} XDG_STATE_HOME={folder}/etat", $"bash '{trial.In("/usr/local/lib/ntlike/first-login/run")}'");
        Assert.Equal($"-p\n{secret}\nsans\nsecret\nS3cret\nun deux\n", trial.Read("/session/vu"));
    }

    [Fact]
    public void Failures_name_the_script()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        var script = Assert.Single(LinuxStepTrial.Scripts(LinuxStepTrial.Plan(l => l.Scripts.Items.Add(new() { Name = "Réglage", Content = "exit 7" }))));
        var (code, text) = trial.Run(script);

        Assert.Equal((1, "Script terminé par le code 7 : 01-R-glage\n"), (code, text));
    }

    [Fact]
    public void Each_moment_has_its_place()
    {
        var plan = LinuxStepTrial.Plan(l =>
        {
            l.Packages.Remove.Add("snapd");
            l.Scripts.Items.AddRange(Enum.GetValues<LinuxScriptMoment>().Select(m => new LinuxScriptItem { Name = m.ToString(), Content = "true", Moment = m }).Where(s => s.Moment is not (LinuxScriptMoment.Install or LinuxScriptMoment.FirstBoot)));
            l.Scripts.Items.Add(new() { Name = "désactivé", Content = "true", Enabled = false });
        });

        var scripts = plan.Steps.SelectMany(s => s.Actions).OfType<LinuxScriptAction>().Select(a => (Name: a.Script.Name[4..], a.Script.Place)).Where(s => !s.Name.StartsWith("mount", StringComparison.Ordinal)).Take(5);
        Assert.Equal(
            [("script-01", LinuxPlace.Root), ("packages-remove", LinuxPlace.Root), ("script-02", LinuxPlace.Root), ("script-03", LinuxPlace.Host), ("scripts-first-login", LinuxPlace.Root)],
            scripts);
    }

    [Theory]
    [InlineData("/absent", "1\n")]
    [InlineData("/etc", "")]
    public void Scripts_of_the_first_session_wait_for_the_installed_system(string live, string output)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/usr/local/lib/ntlike/first-login/01-a").WithFile("/usr/local/lib/ntlike/first-login/01-a.conf", $"minutes=0 codes=0 tolerate=\nset --\nprogram=(sed -i 1a1 {trial.In("/vu")})\n").WithFile("/vu", "\n");
        LinuxStepTrial.Functions(
            $"NTL_TARGET={trial.Root} NTL_LIVE_PATHS=(/absente {live}) HOME={trial.Root}",
            "ntl_script_login_enable\nXDG_STATE_HOME=$HOME/etat bash \"$NTL_TARGET/usr/local/lib/ntlike/first-login/run\"");
        Assert.Equal("\n" + output, trial.Read("/vu"));
    }

    [Fact]
    public void Images_without_root_skip_the_scripts_of_the_building_system()
    {
        var image = new LinuxImageInfo { Kind = LinuxImageKind.DebianInstaller, Family = LinuxFamily.Debian };
        var plan = LinuxStepTrial.Plan(l => l.Scripts.Items.Add(new() { Name = "x", Content = "true", Moment = LinuxScriptMoment.Build }), image);

        Assert.DoesNotContain(plan.Steps.SelectMany(s => s.Actions).OfType<WriteTextFileAction>(), a => a.Content.Contains("ntl_script_run", StringComparison.Ordinal) && !a.Content.Contains("ntl_script_run()", StringComparison.Ordinal));
    }
}
