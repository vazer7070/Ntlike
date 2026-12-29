using System.Diagnostics;
using System.Text;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Platform;

namespace Ntlike.Core.Tests.Deployment.Reports;

/// <summary>Rapport d'un ordinateur Linux : le vrai script, avec les fichiers d'un système d'essai.</summary>
public sealed class LinuxReportTests : IDisposable
{
    private const string Results = """
        {
          "moment": "firstboot",
          "computer": "poste-01",
          "started": "2026-12-28T09:00:00+0100",
          "finished": "2026-12-28T09:03:20+0100",
          "success": true,
          "restarts": 1,
          "restartNeeded": false,
          "steps": [
            { "name": "010-identity", "title": "Nom", "result": "ok", "code": 0, "seconds": 1, "message": "" },
            { "name": "020-software-vlc", "title": "Installer « VLC »", "result": "ok", "code": 0, "seconds": 42, "message": "" },
            { "name": "030-software-outil", "title": "Installer Outil", "result": "skipped", "code": 0, "seconds": 0, "message": "modèle \"différent\"" }
          ]
        }
        """;

    private readonly TempDirectory _root = new();
    private readonly Preset _preset = new() { Name = "Postes d'accueil", System = PresetSystem.Linux };

    public LinuxReportTests()
    {
        Write("etc/ntlike-build", new BuildIdentity("20261228-090000-AB12CD", "Postes \"d'accueil\"", new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero), "2.0").ToLinux());
        Write("etc/os-release", "NAME=\"Ubuntu\"\nPRETTY_NAME=\"Ubuntu 24.04.3 LTS\"\n");
        Write("proc/sys/kernel/hostname", "poste-01\n");
        Write("proc/sys/kernel/osrelease", "6.8.0-60-generic\n");
        Write("proc/stat", "cpu 1 2\nbtime 1700000000\n");
        Write("sys/class/dmi/id/sys_vendor", "LENOVO\n");
        Write("sys/class/dmi/id/product_name", "21CBCTO1WW\n");
        Write("sys/class/dmi/id/product_serial", "PF3ABCDE\n");
        Write("sys/class/dmi/id/product_uuid", "4c4c4544-0042-3010-8053-b7c04f4e4d32\n");
        Write("sys/class/net/eth0/address", "02:15:5d:00:00:21\n");
        Write("sys/class/net/eth0/device/uevent", string.Empty);
        Write("sys/class/net/lo/address", "00:00:00:00:00:00\n");
        Write("sys/class/tpm/tpm0/tpm_version_major", "2\n");
        Write("sys/firmware/efi/efivars/SecureBoot-8be4df61", "\u0006\0\0\0\u0001");
        Write("var/log/ntlike/results.json", Results);
    }

    public void Dispose() => _root.Dispose();

    [NonWindowsFact]
    public void RightComputer_IsDescribed()
    {
        _preset.Linux.Identity.HostName = "Poste-01";
        var (code, report) = Run();

        Assert.Equal(0, code);
        Assert.True(report.Verdict == ComputerVerdict.Right, string.Join(" ; ", report.Reasons.Concat(report.Waiting)));
        Assert.Equal(("20261228-090000-AB12CD", "Postes \"d'accueil\"", "Ubuntu 24.04.3 LTS", "6.8.0-60-generic"), (report.Image.Id, report.Image.Preset, report.Image.Edition, report.Image.Version));
        Assert.Equal(("LENOVO", "21CBCTO1WW", "PF3ABCDE", "poste-01"), (report.Computer.Manufacturer, report.Computer.Model, report.Computer.Serial, report.Name.Current));
        Assert.Equal(["02155D000021"], report.Computer.Addresses);
        Assert.Equal((true, true, "2.0"), (report.Start.Uefi, report.Start.SecureBoot, report.Start.Tpm));
        Assert.Equal([("Installer « VLC »", ReportedSoftwareState.Succeeded, 42), ("Installer Outil", ReportedSoftwareState.Skipped, 0)], report.Software.Select(s => (s.Name, s.State, s.Seconds)));
        Assert.Equal("modèle \"différent\"", report.Software[1].Message);
        var phase = Assert.Single(report.Phases);
        Assert.Equal(("PostSetup", 200, 1), (phase.Name, phase.Seconds, phase.Restarts));
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.FromHours(1)), phase.Started);
        Assert.Equal((500_000_000_000, 200_000_000_000), (report.Disk.Size, report.Disk.Free));
    }

    [NonWindowsFact]
    public void Problems_GiveTheVerdict()
    {
        _preset.Linux.Identity.HostName = "accueil";
        _preset.Linux.Domain.Enabled = true;
        _preset.Linux.Domain.Domain = "corp.example";
        _preset.Deployment.Fog.InstallClient = true;
        _preset.Deployment.Fog.Enabled = true;
        Write("var/log/ntlike/results.json", Results.Replace("\"success\": true", "\"success\": false", StringComparison.Ordinal).Replace("\"result\": \"ok\", \"code\": 0, \"seconds\": 42, \"message\": \"\"", "\"result\": \"failed\", \"code\": 100, \"seconds\": 42, \"message\": \"dépôt injoignable\"", StringComparison.Ordinal));
        Write("var/log/ntlike/ntlike.log", "[2/3] Installer « VLC »\n    échec (code 100) : dépôt injoignable\n");
        Write("sys/bus/pci/devices/0000:00:1f.6/class", "0x020000\n");
        Write("sys/bus/pci/devices/0000:00:1f.6/vendor", "0x8086\n");
        Write("sys/bus/pci/devices/0000:00:1f.6/device", "0x15f3\n");
        Write("sys/bus/pci/devices/0000:00:1f.0/class", "0x060100\n");

        var (_, report) = Run();
        Assert.Equal(ComputerVerdict.Failed, report.Verdict);
        Assert.Equal(["Installer « VLC » : dépôt injoignable", "Non joint au domaine corp.example", "Nom poste-01 au lieu de accueil", @"1 pilote manquant : PCI\VEN_8086&DEV_15F3"], report.Reasons);
        Assert.True(Assert.Single(report.Devices).IsDriverMissing);
        Assert.Equal("échec (code 100) : dépôt injoignable", Assert.Single(report.Journal).Trim());

        // Joint par SSSD, agent présent.
        Write("etc/sssd/sssd.conf", "[domain/corp.example]\nad_domain = corp.example\n");
        Write("etc/krb5.keytab", "x");
        Write("etc/systemd/system/fog-agent.service", "[Unit]\n");
        Write("var/lib/fog-agent/config.json", """{"server_url":"https://fog.example/fog","pending_token":"SECRET-JETON"}""");
        (_, report) = Run();
        Assert.Equal((true, "corp.example"), (report.Domain.Joined, report.Domain.Name));
        Assert.Equal(("fog-agent", "https://fog.example/fog", false), (report.Fog!.Client, report.Fog.Server, report.Fog.Approved));
        Assert.DoesNotContain("SECRET-JETON", report.ToJson(), StringComparison.Ordinal);
    }

    /// <summary>L'installation a tenté l'étape : le premier démarrage ne la refait pas, et son échec reste dit.</summary>
    [NonWindowsFact]
    public void FailureDuringTheInstallation_IsReported()
    {
        static string Step(string number, string result, string message) =>
            Results.Replace("\"020-software-vlc\"", $"\"{number}-software-vlc\"", StringComparison.Ordinal).Replace("\"result\": \"ok\", \"code\": 0, \"seconds\": 42, \"message\": \"\"", $"\"result\": \"{result}\", \"code\": 1, \"seconds\": 42, \"message\": \"{message}\"", StringComparison.Ordinal);
        Write("var/log/ntlike/install/results.json", Step("050", "failed", "dépôt injoignable").Replace("firstboot", "install", StringComparison.Ordinal).Replace("\"success\": true", "\"success\": false", StringComparison.Ordinal));
        Write("var/log/ntlike/install/ntlike.log", "    échec (code 100) : dépôt injoignable\n");
        File.Delete(Path.Combine(_root.FullName, "var/log/ntlike/results.json"));
        Check(Run().Report, ["Installation"]);

        Write("var/log/ntlike/results.json", Step("020", "skipped", "déjà fait à l'installation"));
        Check(Run().Report, ["Installation", "PostSetup"]);

        // Refaite avec succès au premier démarrage.
        Write("var/log/ntlike/results.json", Results);
        Assert.Equal(ComputerVerdict.Right, Run().Report.Verdict);

        static void Check(ComputerReport report, string[] phases)
        {
            Assert.Equal(["Installer « VLC » : dépôt injoignable"], report.Reasons);
            Assert.Equal((ComputerVerdict.Failed, ReportedSoftwareState.Failed, 2), (report.Verdict, report.Software[0].State, report.Software.Count));
            Assert.Equal(phases, report.Phases.Select(p => p.Name));
            Assert.Equal((1, 200), (report.Phases[0].ExitCode, report.Phases[0].Seconds));
            Assert.Equal("échec (code 100) : dépôt injoignable", Assert.Single(report.Journal).Trim());
        }
    }

    [NonWindowsFact]
    public void IgnoredDevices_DoNotCount()
    {
        Write("sys/bus/pci/devices/0000:00:1f.6/class", "0x020000\n");
        Write("sys/bus/pci/devices/0000:00:1f.6/vendor", "0x8086\n");
        Write("sys/bus/pci/devices/0000:00:1f.6/device", "0x15f3\n");
        _preset.PostSetup.Report.IgnoredDevices = [@"PCI\VEN_10DE*", "Carte d'essai (rev 01) [x]*"];
        Assert.Equal(ComputerVerdict.Review, Run().Report.Verdict);
        _preset.PostSetup.Report.IgnoredDevices.Add(@"pci\ven_8086&dev_15f?");
        Assert.Equal(ComputerVerdict.Right, Run().Report.Verdict);
    }

    /// <summary>Le premier démarrage n'est pas fini : FOG garde ce rapport et relance le snapin.</summary>
    [NonWindowsFact]
    public void FirstBootInProgress_IsRetried_AndAManyStepsReportFits()
    {
        Write("var/lib/ntlike/run.sh", string.Empty);
        var random = new Random(1);
        var steps = Enumerable.Range(0, 200).Select(i => $$"""    { "name": "software-{{i}}", "title": "{{Convert.ToHexString(Bytes(random, 30))}}", "result": "ok", "code": 0, "seconds": {{i}}, "message": "" }""");
        Write("var/log/ntlike/results.json", $"{{\n  \"moment\": \"firstboot\",\n  \"success\": true,\n  \"steps\": [\n{string.Join(",\n", steps)}\n  ]\n}}\n");

        var (code, report) = Run();
        Assert.Equal(75, code);
        Assert.Equal((ComputerVerdict.Review, 5), (report.Verdict, report.Cut));
        Assert.Equal(["Premier démarrage en cours"], report.Waiting);
    }

    [Fact]
    public void Snapin_IsForLinux()
    {
        _preset.PostSetup.Report.Enabled = true;
        _preset.Deployment.Fog.Enabled = true;
        var snapin = Assert.Single(FogReportSnapin.For(_preset));
        var upload = snapin.ToUpload();
        Assert.Equal(("linux", "/bin/bash", "0=success\n75=retry"), (upload.OperatingSystem, upload.RunWith, upload.ReturnCodes));
        var file = Assert.Single(snapin.GeneratedFiles(null));
        var script = Encoding.UTF8.GetString(file.Content);
        Assert.Contains("ntlike-report.sh", upload.RunWithArgs, StringComparison.Ordinal);
        Assert.Contains(@"preset='Postes d'\''accueil'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("@@", script, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', script);

        // Le rapport ne fait pas passer la section pour un réglage de Windows oublié.
        Assert.DoesNotContain("postSetup", PresetSections.FilledButUnused(_preset));
        _preset.PostSetup.LogDirectory = @"C:\Journaux";
        Assert.Contains("postSetup", PresetSections.FilledButUnused(_preset));
    }

    private static byte[] Bytes(Random random, int count)
    {
        var bytes = new byte[count];
        random.NextBytes(bytes);
        return bytes;
    }

    private (int Code, ComputerReport Report) Run()
    {
        var script = Path.Combine(_root.FullName, "report.sh");
        File.WriteAllText(script, LinuxReportScript.Generate(_preset));
        var start = new ProcessStartInfo("/bin/bash") { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        start.ArgumentList.Add(script);
        start.Environment["NTL_ROOT"] = _root.FullName;

        // La place de l'ordinateur qui lance l'essai changerait le verdict.
        start.Environment["BASH_FUNC_df%%"] = "() { echo '500000000000 200000000000'; }";
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(60_000));
        Assert.True(output.Length < 4000, output.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var report = ComputerReport.ParseOutput(output);
        Assert.True(report is not null, output + errors.Result);
        Assert.Empty(errors.Result);
        return (process.ExitCode, report);
    }

    private void Write(string path, string content)
    {
        var file = Path.Combine(_root.FullName, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }
}
