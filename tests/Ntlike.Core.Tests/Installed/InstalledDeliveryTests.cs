using System.Text;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Deployment.Reports;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.PostSetup;

namespace Ntlike.Core.Tests.Installed;

/// <summary>Le script d'un Windows installé dans l'image, dans le rapport de l'ordinateur et dans les snapins de FOG.</summary>
public class InstalledDeliveryTests
{
    [UnixPowerShellFact]
    public void Report_ComparesOnceNothingWaits()
    {
        var preset = NewPreset();
        using var computer = new ReportSandbox(preset).Done();
        computer.Phase("PostSetup", 0);
        Comparison(computer, """
            [Console]::Out.WriteLine('bruit')
            $items = @(foreach ($i in 1..5) { @{ section = 'services'; kind = 'different'; name = "Service$i"; expected = 'désactivé'; actual = 'automatique' } })
            [System.IO.File]::WriteAllText($Output, (ConvertTo-Json -Depth 4 -InputObject @{ format = 1; kind = 'ntlike-installed'; differences = $items; notes = @('Agent : sans détection') }))
            exit 10
            """);

        // À la fin de la post-installation, la comparaison est laissée à la tâche.
        var first = computer.Report();
        Assert.Equal(ComputerVerdict.Right, first.Verdict);
        Assert.Empty(first.Differences);

        var report = computer.Report("Task");
        Assert.Equal(ComputerVerdict.Review, report.Verdict);
        Assert.Equal(["5 différences avec le preset : Service1, Service2, Service3…"], report.Reasons);
        Assert.Equal(5, report.Differences.Count);
        Assert.Equal("automatique au lieu de désactivé", report.Differences[0].State);
        Assert.Contains("Agent : sans détection", report.Notes);

        var entry = ComputerReportEntry.Of(report);
        Assert.Equal(5, ComputerReportText.Details(entry).Single(s => s.Title == "Différences avec le preset").Lines.Count);
        Assert.Contains("Service4", ComputerReportExport.Html(entry), StringComparison.Ordinal);

        // FOG reçoit les différences dans la ligne compressée, et rien d'autre du script.
        var sent = computer.Run("Snapin");
        Assert.DoesNotContain("bruit", sent.StandardOutput, StringComparison.Ordinal);
        Assert.Equal(5, ComputerReport.ParseOutput(sent.StandardOutput)!.Differences.Count);
    }

    [UnixPowerShellFact]
    public void Report_FailedComparison_IsSaid_AndChangesNoVerdict()
    {
        using var computer = new ReportSandbox(NewPreset()).Done();
        computer.Phase("PostSetup", 0);
        Assert.Equal(["Comparaison avec le preset absente"], computer.Report("Request").Notes);

        Comparison(computer, "[Console]::Error.WriteLine('Registre illisible'); exit 1");
        var report = computer.Report("Request");
        Assert.Equal(ComputerVerdict.Right, report.Verdict);
        Assert.Equal(["Comparaison avec le preset impossible"], report.Notes);
        Assert.Contains("Registre illisible", computer.JournalText, StringComparison.Ordinal);
    }

    /// <summary>Une section illisible : le poste est à vérifier, même sans différence trouvée.</summary>
    [UnixPowerShellFact]
    public void Report_IncompleteComparison_IsToReview()
    {
        using var computer = new ReportSandbox(NewPreset()).Done();
        computer.Phase("PostSetup", 0);
        Comparison(computer, """
            [System.IO.File]::WriteAllText($Output, (ConvertTo-Json -Depth 4 -InputObject @{ format = 1; kind = 'ntlike-installed'; differences = @(); incomplete = $true; notes = @('Services non lus : accès refusé') }))
            exit 10
            """);

        var report = computer.Report("Request");
        Assert.Equal(ComputerVerdict.Review, report.Verdict);
        Assert.Equal(["Comparaison avec le preset incomplète"], report.Reasons);
        Assert.Empty(report.Differences);
        Assert.Contains("Services non lus : accès refusé", report.Notes);
    }

    [Fact]
    public void Image_CarriesTheScript_AndRegistersTheTask()
    {
        var preset = new Preset { Name = "Postes", Components = { RemoveAppx = ["Microsoft.BingNews*"], RemoveAgain = true } };
        var context = PostSetupTestHelpers.Context(preset);
        var preview = PostSetupPlanner.Preview(context);

        var script = Assert.Single(preview.Files, f => f.PathInImage.EndsWith(@"\Installed\Installed.ps1", StringComparison.Ordinal));
        Assert.Contains("Microsoft.BingNews", script.Content, StringComparison.Ordinal);
        Assert.Contains("-Action Register", preview.Files.Single(f => f.PathInImage.EndsWith("PostSetup.ps1", StringComparison.Ordinal)).Content, StringComparison.Ordinal);

        // Rien à refaire : rien dans l'image.
        preset.Components.RemoveAppx = [];
        Assert.DoesNotContain(PostSetupPlanner.Preview(PostSetupTestHelpers.Context(preset)).Files, f => f.PathInImage.Contains("Installed", StringComparison.Ordinal));
        Assert.Contains(PresetValidator.Validate(preset), i => i.Code == InstalledIssueCodes.NothingToRemoveAgain);
    }

    [Fact]
    public void Fog_GetsTheTaskAndItsRemoval_NeverOnEachDeployment()
    {
        var preset = new Preset { Name = "Postes", Components = { RemoveAppx = ["Microsoft.BingNews*"], RemoveAgain = true }, Deployment = { Fog = { Enabled = true } } };
        var packages = FogInstalledSnapin.For(preset);

        Assert.Equal(["NTLike - Retraits refaits - Postes", "NTLike - Retraits refaits, arrêt - Postes"], packages.Select(p => p.Name));
        Assert.All(packages, p => Assert.False(p.RunsOnDeployment));
        Assert.True(FogSnapinPackage.Any(preset));
        var files = packages[0].GeneratedFiles(null);
        var wrapper = Encoding.ASCII.GetString(files[0].Content);
        Assert.Contains("-Action Register\r\nif %ERRORLEVEL% NEQ 0 exit /b %ERRORLEVEL%\r\n", wrapper, StringComparison.Ordinal);
        Assert.Contains("-Action Again\r\nexit /b %ERRORLEVEL%", wrapper, StringComparison.Ordinal);
        Assert.Equal("Installed.ps1", files[1].Name);
        Assert.Contains("-Action Unregister", Encoding.ASCII.GetString(packages[1].GeneratedFiles(null)[0].Content), StringComparison.Ordinal);

        preset.PostSetup.Report.Enabled = true;
        preset.PostSetup.Report.Compare = true;
        Assert.Contains(FogReportSnapin.For(preset)[0].GeneratedFiles(null), f => f.Name == "Installed.ps1");

        preset.Deployment.Fog.Enabled = false;
        Assert.Empty(FogInstalledSnapin.For(preset));
    }

    private static Preset NewPreset() => new() { Name = "Postes", PostSetup = { Report = { Enabled = true, Compare = true } } };

    private static void Comparison(ReportSandbox computer, string body)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(computer.Payload, "Installed")).FullName, "Installed.ps1");
        File.WriteAllText(path, "param([string]$Action, [string]$Output)\n" + body, new UTF8Encoding(true));
    }
}
