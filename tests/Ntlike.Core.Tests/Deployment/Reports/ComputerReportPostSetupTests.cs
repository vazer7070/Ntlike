using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.Deployment.Reports;

/// <summary>Le rapport dans la post-installation : fichiers de l'image, puis vraie exécution des scripts sous <c>pwsh</c>.</summary>
public class ComputerReportPostSetupTests
{
    [Fact]
    public void Image_CarriesTheScriptOnlyWhenAsked()
    {
        var preset = NewPreset(p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Marque", Content = "'ok'" }));
        var before = Preview(preset).Files;
        Assert.DoesNotContain(before, f => f.FileName == ComputerReportScript.FileName || f.Content.Contains("NtlikeReport", StringComparison.Ordinal));

        preset.PostSetup.Report.Enabled = true;
        var preview = Preview(preset);
        var script = preview.Files.Single(f => f.FileName == ComputerReportScript.FileName);
        Assert.Equal(PayloadConventions.InImage(@"Report\Report.ps1"), script.PathInImage);
        Assert.False(script.Sensitive);
        var body = Body(preview.FileContent(PostSetupPaths.PostSetupScriptName));
        Assert.True(IndexOf(body, "-Trigger 'Register'") < IndexOf(body, "Marque"));
        Assert.True(IndexOf(body, "Exit-NtlikeMutex") < IndexOf(body, "-Trigger 'PostSetup'"));
    }

    /// <summary>Script complet pour Windows PowerShell 5.1 ; <c>tests/EndToEnd/Test-Report.ps1</c> le fait écrire pour un ordinateur réel.</summary>
    [Fact]
    public void Script_IsWrittenForTheEndToEndTest()
    {
        var preset = NewPreset(p =>
        {
            p.Name = "Essai du rapport";
            p.PostSetup.Report.Enabled = true;
            p.PostSetup.Report.Folder = Environment.GetEnvironmentVariable("NTLIKE_REPORT_SHARE") ?? string.Empty;
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Logiciel d'essai", Kind = SoftwareKind.Command, Arguments = "exit 0" });
        });
        var script = ComputerReportScript.Generate(preset);
        ScriptChecks.AssertPowerShell51(script);
        if (Environment.GetEnvironmentVariable("NTLIKE_WRITE_REPORT_SCRIPT") is { Length: > 0 } folder)
        {
            var text = ReportSandbox.Redirect(script, folder, Path.Combine(folder, "journaux"), folder, string.Empty);
            File.WriteAllText(Path.Combine(folder, "Report", ComputerReportScript.FileName), text, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
    }

    /// <summary>Rien d'autre à faire au premier démarrage : la phase existe quand même, pour le rapport.</summary>
    [UnixPowerShellFact]
    public void ReportAlone_IsWrittenAtTheEndOfTheFirstStart()
    {
        var preset = NewPreset(p => p.PostSetup.Report.Enabled = true);
        using var windows = new ReportSandbox(preset);
        using var computer = new PostSetupSandbox(Context(preset));
        windows.WriteWindows(computer.Root);

        var run = computer.Run();

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        var report = Read(computer);
        Assert.True(report.Verdict == ComputerVerdict.Right, string.Join(" ; ", report.Reasons) + File.ReadAllText(Path.Combine(computer.Logs, "Report.log")));
        Assert.Equal(("PostSetup", "PC-01"), (report.Trigger, report.Name.Current));
        Assert.Equal("PostSetup", Assert.Single(report.Phases).Name);

        // Le script reste sur l'ordinateur pour être relancé, installateurs supprimés ou non.
        Assert.True(File.Exists(computer.Payload("Report", "Report.ps1")));
    }

    [UnixPowerShellFact]
    public void FailedFirstStart_IsReported_WithItsSoftwareAndNoSecret()
    {
        var preset = NewPreset(p =>
        {
            p.PostSetup.Report.Enabled = true;
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Agent de sauvegarde", Kind = SoftwareKind.Command, Arguments = "exit 1603" });
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Réglages", Content = "throw 'Refus du service'" });
        });
        var context = Context(preset);
        context.Contributions.SetupCompleteHooks.Add(Hook("Jonction", "$valeur = '" + Secret + "'\nthrow ('Mot de passe refusé : ' + $valeur)", PostSetupHookStage.AfterSoftware, secret: true));
        using var windows = new ReportSandbox(preset);
        using var computer = new PostSetupSandbox(context);
        windows.WriteWindows(computer.Root);

        Assert.Equal(1, computer.Run().ExitCode);

        var report = Read(computer);
        Assert.Equal(ComputerVerdict.Failed, report.Verdict);
        Assert.Contains(report.Reasons, r => r.Contains("Réglages", StringComparison.Ordinal));
        Assert.Equal("Agent de sauvegarde", Assert.Single(report.Software).Name);
        Assert.Equal(ReportedSoftwareState.Failed, report.Software[0].State);
        Assert.Contains(report.Journal, l => l.Contains("Refus du service", StringComparison.Ordinal));
        Assert.DoesNotContain(computer.FilesContaining(Secret), f => f.Contains("Report", StringComparison.Ordinal));
    }

    /// <summary>Deferred.ps1 ne reprend que ce qui attend : le rapport garde le résultat des logiciels repris avant.</summary>
    [UnixPowerShellFact]
    public void DeferredSoftware_StaysInstalled_AfterALaterRun()
    {
        var preset = NewPreset(p =>
        {
            p.PostSetup.Report.Enabled = true;
            foreach (var name in new[] { "Agent A", "Agent B" })
            {
                p.PostSetup.Software.Add(new SoftwareItem { Name = name, Kind = SoftwareKind.Winget, PackageId = "Contoso." + name[^1] });
            }
        });
        using var windows = new ReportSandbox(preset);
        using var computer = new PostSetupSandbox(
            Context(preset),
            """
            function Register-NtlikeDeferredTask { }
            function Unregister-NtlikeDeferredTask { }
            function Wait-NtlikeNetwork { return $true }
            function Install-NtlikeWingetPackage {
                param($Item)
                if (-not (Test-Path -LiteralPath (Join-Path $TestRoot ($Item.Name + '.ok')))) { Request-NtlikeDeferral -Item $Item -Reason 'réseau absent' }
            }
            """);
        windows.Done();
        windows.WriteWindows(computer.Root);
        Assert.Equal(0, computer.Run().ExitCode);
        Assert.Equal(["Agent A en attente", "Agent B en attente"], After().Waiting);

        computer.Computer("Agent A.ok", "x");
        Assert.Equal(0, computer.Run(PostSetupPaths.DeferredScriptName).ExitCode);
        Assert.Equal(["Agent B en attente"], After().Waiting);

        computer.Computer("Agent B.ok", "x");
        Assert.Equal(0, computer.Run(PostSetupPaths.DeferredScriptName).ExitCode);
        Assert.Equal(ComputerVerdict.Right, After().Verdict);

        // Passage qui ne fait que du ménage.
        Assert.Equal(0, computer.Run(PostSetupPaths.DeferredScriptName).ExitCode);
        var report = After();
        Assert.Equal(ComputerVerdict.Right, report.Verdict);
        Assert.All(report.Software, s => Assert.Equal(ReportedSoftwareState.Succeeded, s.State));

        ComputerReport After()
        {
            foreach (var file in Directory.GetFiles(computer.Logs, "*.result.json"))
            {
                File.Copy(file, Path.Combine(windows.Logs, Path.GetFileName(file)), overwrite: true);
            }

            return windows.Report("Task");
        }
    }

    private static ComputerReport Read(PostSetupSandbox computer) => ComputerReport.Parse(File.ReadAllText(Path.Combine(computer.Logs, "Report.json")))!;
}
