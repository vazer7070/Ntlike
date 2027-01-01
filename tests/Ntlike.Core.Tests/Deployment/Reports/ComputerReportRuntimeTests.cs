using System.Net;
using System.Net.Sockets;
using System.Text;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Media.Usb;

namespace Ntlike.Core.Tests.Deployment.Reports;

/// <summary>Exécute <c>Report.ps1</c> sur un ordinateur simulé : contenu, verdict, envois et nouvelles tentatives.</summary>
public class ComputerReportRuntimeTests
{
    private const string Token = "Pa55-Ntlike-Secret-7419";

    [UnixPowerShellFact]
    public void RightComputer_IsFullyDescribed()
    {
        using var computer = new ReportSandbox(NewPreset()).Done();
        computer.Phase("PostSetup", 0, ("Logiciel 01 : 7-Zip", "Succeeded", "", 12), ("Script 01 : Réglages", "Succeeded", "", 2));

        var report = computer.Report();

        Assert.Equal(ComputerVerdict.Right, report.Verdict);
        Assert.Empty(report.Reasons);
        Assert.Empty(report.Waiting);
        Assert.Empty(report.Journal);
        Assert.Equal("4C4C4544005135108052B4C04F4A4E31", report.Key);
        Assert.Equal(
            new ReportedImage { Id = "20261228-0900-ab12cd34", Preset = "Postes", Date = "2026-12-28T09:00:00Z", Tool = "1.0.0", Edition = "Professional", Release = "25H2", Version = "10.0.26200.6584", Installed = DateTimeOffset.FromUnixTimeSeconds(1798617600) },
            report.Image);
        Assert.Equal(("LENOVO", "21CBCTO1WW", "PF3ABCDE"), (report.Computer.Manufacturer, report.Computer.Model, report.Computer.Serial));
        Assert.Equal(["02155D000021"], report.Computer.Addresses);
        Assert.Equal(["192.0.2.21"], report.Computer.Networks);
        Assert.Equal(new ReportedName { Current = "PC-01" }, report.Name);
        Assert.Equal(new ReportedStart { Uefi = true, SecureBoot = true, Tpm = "2.0", BitLocker = "off" }, report.Start);
        Assert.Equal(180L << 30, report.Disk.Free);
        Assert.Equal(new ReportedSoftware { Name = "7-Zip", State = ReportedSoftwareState.Succeeded, Message = "", Seconds = 12 }, Assert.Single(report.Software));
        var phase = Assert.Single(report.Phases);
        Assert.Equal(("PostSetup", 300, 1, false), (phase.Name, phase.Seconds, phase.Restarts, phase.Reference));
        Assert.Null(report.Fog);
    }

    /// <summary>L'heure s'écrit avec un point en finnois, et l'année d'un calendrier bouddhiste est 2570 : le rapport reste celui de tous.</summary>
    [UnixPowerShellTheory]
    [InlineData("fi-FI")]
    [InlineData("th-TH")]
    [InlineData("fa-IR")]
    [InlineData("ar-SA")]
    [InlineData("tr-TR")]
    public void Report_IsTheSameInEveryRegion(string culture)
    {
        static ComputerReport Report(string culture)
        {
            var region = "[System.Threading.Thread]::CurrentThread.CurrentCulture = [System.Globalization.CultureInfo]::GetCultureInfo('" + culture + "')";
            using var computer = new ReportSandbox(NewPreset(), region).Done();
            computer.Phase("PostSetup", 0, ("Logiciel 01 : 7-Zip", "Failed", "code 1", 12));
            computer.Cim["Win32_LogicalDisk"] = [new { Size = 64L << 30, FreeSpace = 2L << 30 }];
            return computer.Report();
        }

        var (expected, report) = (Report("fr-FR"), Report(culture));

        Assert.InRange(report.Written, DateTimeOffset.Now.AddMinutes(-5), DateTimeOffset.Now.AddMinutes(1));
        Assert.InRange(Assert.Single(report.Phases).Started!.Value, DateTimeOffset.Now.AddMinutes(-15), DateTimeOffset.Now);
        Assert.Equal((expected.Verdict, expected.Image, expected.Disk, expected.Start, expected.Name), (report.Verdict, report.Image, report.Disk, report.Start, report.Name));
        Assert.Equal(expected.Reasons, report.Reasons);
        Assert.Equal(expected.Software, report.Software);
    }

    [UnixPowerShellFact]
    public void MissingDriver_SecretAndLittleSpace_AreToCheck()
    {
        var preset = NewPreset(p => p.PostSetup.Report.IgnoredDevices = [@"USB\VID_1234*"]);
        using var computer = new ReportSandbox(preset).Done();
        computer.Phase("PostSetup", 0, ("Logiciel 01 : 7-Zip", "Succeeded", "", 12));
        computer.Cim["Win32_PnPEntity"] =
        [
            new { Name = "Contrôleur Ethernet", HardwareID = new[] { @"PCI\VEN_8086&DEV_15FB", @"PCI\VEN_8086" }, PNPClass = (string?)null, ConfigManagerErrorCode = 28, PNPDeviceID = @"PCI\VEN_8086\3" },
            new { Name = "Clé", HardwareID = new[] { @"USB\VID_1234&PID_1" }, PNPClass = "USB", ConfigManagerErrorCode = 28, PNPDeviceID = @"USB\1" },
            new { Name = "Port désactivé", HardwareID = new[] { @"ACPI\PNP0501" }, PNPClass = "Ports", ConfigManagerErrorCode = 22, PNPDeviceID = @"ACPI\1" },
            new { Name = "Webcam", HardwareID = new[] { @"USB\VID_2" }, PNPClass = "Camera", ConfigManagerErrorCode = 10, PNPDeviceID = @"USB\2" },
        ];
        computer.Cim["Win32_LogicalDisk"] = [new { Size = 64L << 30, FreeSpace = 2L << 30 }];
        computer.Log("PostSetup", "2026-12-28 10:00:00 [AVERTISSEMENT] Secret encore présent : ancien", "2026-12-28 10:05:00 [AVERTISSEMENT] Secret encore présent : compte de démarrage automatique");

        var report = computer.Report();

        Assert.Equal(ComputerVerdict.Review, report.Verdict);
        Assert.Equal(
            ["1 pilote manquant : Contrôleur Ethernet", "1 périphérique en erreur : Webcam (code 10)", "Espace libre : 2 Go", "Secret encore présent : compte de démarrage automatique"],
            report.Reasons);
        Assert.Equal([(28, @"PCI\VEN_8086&DEV_15FB"), (10, @"USB\VID_2")], report.Devices.Select(d => (d.Code, d.Id)));
        Assert.Contains(report.Journal, l => l.EndsWith("PostSetup : Secret encore présent : ancien", StringComparison.Ordinal));
    }

    [UnixPowerShellFact]
    public void Software_FailedMissingAndDeferred()
    {
        var preset = NewPreset(p => p.PostSetup.Software.AddRange([Software("Office"), Software("Oublié"), Software("Désactivé", enabled: false), Software("Teams", PostSetupPhase.FirstLogon)]));
        using var computer = new ReportSandbox(preset).Done();
        computer.Phase("PostSetup", 1, ("Logiciel 01 : 7-Zip", "Succeeded", "", 12), ("Logiciel 02 : Office", "Failed", "Code de sortie 1603", 90), ("Logiciel 03 : VLC", "Deferred", "", 0), ("Script 01 : Réglages", "Failed", "Accès refusé", 1));
        computer.Log("PostSetup", "2026-12-28 10:05:00 [ERREUR] Échec : Office", "2026-12-28 10:04:00 [INFO] sans intérêt");

        var report = computer.Report();

        Assert.Equal(ComputerVerdict.Failed, report.Verdict);
        Assert.Equal(["Script 01 : Réglages : Accès refusé", "Office : Code de sortie 1603", "Oublié : non installé"], report.Reasons);
        Assert.Equal(["VLC en attente", "Première session attendue"], report.Waiting);
        Assert.Empty(report.Notes);
        Assert.Equal(["2026-12-28 10:05:00 PostSetup : Échec : Office"], report.Journal);
        Assert.Equal(ReportedSoftwareState.Pending, report.Software.Single(s => s.Name == "Teams").State);
        Assert.Equal(ReportedSoftwareState.Missing, report.Software.Single(s => s.Name == "Oublié").State);

        // Repris plus tard avec succès, première session faite sans Teams.
        computer.Phase("Deferred", 0, ("Logiciel reporté : VLC", "Succeeded", "", 30), ("Logiciel reporté : Office", "Succeeded", "", 30));
        var marker = Path.Combine(computer.Root, "programdata", "NTLike", "State", "FirstLogon.done");
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllText(marker, "x");

        report = computer.Report("Task");

        Assert.Equal(["Script 01 : Réglages : Accès refusé", "Oublié : non installé", "Teams : non installé"], report.Reasons);
        Assert.Empty(report.Waiting);
    }

    /// <summary>Un même nom pour deux logiciels, un par modèle : celui qui ne concerne pas l'ordinateur ne cache pas l'échec de l'autre.</summary>
    [UnixPowerShellFact]
    public void Software_WithTheSameName_KeepsTheWorstResult()
    {
        using var computer = new ReportSandbox(NewPreset(p => p.PostSetup.Software.AddRange([Software("Outils"), Software("Outils")]))).Done();
        computer.Phase("PostSetup", 1, ("Logiciel 01 : Outils", "Failed", "Code de sortie 1603", 3), ("Logiciel 02 : Outils", "Skipped", "modèle", 0));
        Assert.Equal(["Outils : Code de sortie 1603"], computer.Report().Reasons);

        // Le second est reporté puis repris : l'échec du premier reste.
        computer.Phase("PostSetup", 1, ("Logiciel 01 : Outils", "Failed", "Code de sortie 1603", 3), ("Logiciel 02 : Outils", "Deferred", "réseau", 0));
        computer.Phase("Deferred", 0, ("Logiciel reporté : Outils", "Succeeded", "", 3));
        Assert.Equal(["Outils : Code de sortie 1603"], computer.Report().Reasons);

        computer.Phase("PostSetup", 0, ("Logiciel 01 : Outils", "Skipped", "modèle", 0), ("Logiciel 02 : Outils", "Deferred", "réseau", 0));
        Assert.Equal(ComputerVerdict.Right, computer.Report().Verdict);
    }

    [UnixPowerShellFact]
    public void Join_WaitsThenSucceeds_ThenDiffers()
    {
        var preset = NewPreset(p =>
        {
            p.Domain.Mode = DomainJoinMode.PostSetup;
            p.Domain.Domain = "corp.example";
            p.Domain.OrganizationalUnit = "OU=Postes,DC=corp,DC=example";
            p.Domain.Username = "joindre";
            p.Domain.Password = SecretValue.FromPlain(Token);
        });
        using var computer = new ReportSandbox(preset).Done();
        computer.Phase("PostSetup", 0);
        computer.State(@"Waiting\DomainJoin.ps1", "# " + Token);
        computer.State(@"Waiting\DomainJoin.ps1.secrets", Token);
        computer.Log("DomainJoin", "2026-12-28 10:00:00 [Warning] Jonction en attente : aucun contrôleur ne répond.");

        var report = computer.Report();

        Assert.Equal(ComputerVerdict.Review, report.Verdict);
        Assert.Empty(report.Reasons);
        Assert.Equal(["Jonction au domaine en attente : aucun contrôleur ne répond"], report.Waiting);
        Assert.DoesNotContain(Token, File.ReadAllText(computer.ReportPath) + computer.JournalText + File.ReadAllText(computer.ScriptPath), StringComparison.Ordinal);

        // Rien de plus sans la jonction : c'est un échec.
        computer.State(@"Waiting\DomainJoin.ps1", null);
        Assert.Equal(["Non joint au domaine corp.example"], computer.Report().Reasons);

        computer.Cim["Win32_ComputerSystem"] = [new { Manufacturer = "LENOVO", Model = "T14", PartOfDomain = true, Domain = "corp.example" }];
        computer.Registry["Machine|Distinguished-Name"] = "CN=PC-01,OU=Postes,DC=corp,DC=example";
        report = computer.Report();
        Assert.Equal(ComputerVerdict.Right, report.Verdict);
        Assert.Equal("OU=Postes,DC=corp,DC=example", report.Domain.Unit);
        Assert.True(report.Domain.Channel);

        computer.Registry["Machine|Distinguished-Name"] = "CN=PC-01,CN=Computers,DC=corp,DC=example";
        computer.Channel = false;
        report = computer.Report();
        Assert.Equal(ComputerVerdict.Review, report.Verdict);
        Assert.Equal(["Canal sécurisé avec corp.example non établi", "Unité CN=Computers,DC=corp,DC=example au lieu de OU=Postes,DC=corp,DC=example"], report.Reasons);
    }

    [UnixPowerShellFact]
    public void Name_FromPattern_IsComparedAndRemembered()
    {
        var preset = NewPreset(p =>
        {
            p.Unattend.ComputerNameMode = ComputerNameMode.Pattern;
            p.Unattend.ComputerName = "PC-{SERIAL:4}";
        });
        // Le modèle lit lui-même le matériel : seul son résultat compte ici.
        using var computer = new ReportSandbox(preset, "$ReportOptions.NameRule = { return [System.IO.File]::ReadAllText((Join-Path $TestRoot 'name')) }").Done();
        computer.Phase("PostSetup", 0);
        computer.Write("name", "PC-BCDE");

        var report = computer.Report();
        Assert.Equal(["Nom PC-01 au lieu de PC-BCDE"], report.Reasons);

        computer.Registry["ComputerName|ComputerName"] = "PC-BCDE";
        report = computer.Report();
        Assert.Equal(["Redémarrage attendu pour le nom PC-BCDE"], report.Waiting);
        Assert.Equal("PC-BCDE", report.Name.Next);

        computer.Registry["ActiveComputerName|ComputerName"] = "PC-BCDE";
        Assert.Equal(ComputerVerdict.Right, computer.Report().Verdict);

        // Station d'accueil débranchée : le modèle donnerait un autre nom.
        computer.Write("name", "PC-AUTRE");
        Assert.Equal(ComputerVerdict.Right, computer.Report().Verdict);
    }

    /// <summary>Le nom attendu est celui qu'on a saisi pendant l'installation.</summary>
    [UnixPowerShellFact]
    public void Name_TypedDuringTheInstallation_IsCompared()
    {
        using var computer = new ReportSandbox(NewPreset(p => p.Unattend = new() { Enabled = true, ComputerNameMode = ComputerNameMode.Prompt })).Done();
        computer.Phase("PostSetup", 0);
        computer.State("ComputerName.txt", "name=PC-SAISI\r\nclone=\r\n");
        var report = computer.Report();
        Assert.Equal(["Nom PC-01 au lieu de PC-SAISI"], report.Reasons);
        Assert.Equal("PC-SAISI", report.Name.Expected);

        computer.Registry["ComputerName|ComputerName"] = "PC-SAISI";
        computer.Registry["ActiveComputerName|ComputerName"] = "PC-SAISI";
        Assert.Equal(ComputerVerdict.Right, computer.Report().Verdict);
    }

    [UnixPowerShellFact]
    public void PostSetup_RunningInterruptedOrNeverRun()
    {
        using var computer = new ReportSandbox(NewPreset());
        computer.State("autre", "x");
        var report = computer.Report();
        Assert.Equal(["Post-installation en cours"], report.Waiting);

        computer.Cim["Win32_OperatingSystem"] = [new { LastBootUpTime = DateTime.Now.AddHours(-2) }];
        Assert.Equal((ComputerVerdict.Failed, "Post-installation jamais exécutée"), Verdict(computer.Report()));

        // Coupée pendant sa première étape : aucun résultat, mais elle avait commencé.
        computer.State("PostSetup.resume.json", "{}");
        Assert.Equal((ComputerVerdict.Failed, "Post-installation interrompue"), Verdict(computer.Report()));
        computer.State("PostSetup.resume.json", null);
        computer.Log("PostSetup", "2026-12-28 10:05:00 [INFO] >>> Logiciel 01 : Office");
        Assert.Equal((ComputerVerdict.Failed, "Post-installation interrompue"), Verdict(computer.Report()));

        computer.Phase("PostSetup", 0);
        computer.State("PostSetup.resume.json", "{}");
        Assert.Equal((ComputerVerdict.Failed, "Post-installation interrompue"), Verdict(computer.Report()));

        static (ComputerVerdict, string) Verdict(ComputerReport report) => (report.Verdict, Assert.Single(report.Reasons));
    }

    [UnixPowerShellFact]
    public void FogAgent_StateServerAndApproval()
    {
        var preset = NewPreset(p =>
        {
            p.Deployment.Fog.Enabled = true;
            p.Deployment.Fog.ClientMsiPath = @"D:\fog-agent.msi";
        });
        using var computer = new ReportSandbox(preset).Done();
        computer.Phase("PostSetup", 0);
        Assert.Equal(["Client FOG absent"], computer.Report().Reasons);

        // Demandé par FOG : un client l'a bien lancé.
        Assert.Empty(computer.Report("Snapin").Reasons);

        computer.Cim["Win32_Service"] = [new { Name = "fog-agent", State = "Running", PathName = "\"C:\\Program Files\\FOG\\fog-agent.exe\" service" }];
        var folder = Directory.CreateDirectory(Path.Combine(computer.Root, "programdata", "FOG", "agent")).FullName;
        File.WriteAllText(Path.Combine(folder, "config.json"), """{"server_url":"https://fog.example/fog","host_id":0,"pending_token":"Pa55-Ntlike-Secret-7419"}""");
        var report = computer.Report();
        Assert.Equal(["Client FOG en attente d'acceptation"], report.Waiting);
        Assert.Equal(new ReportedFogClient { Client = "fog-agent", Running = true, Server = "https://fog.example/fog", Approved = false }, report.Fog);
        Assert.DoesNotContain(Token, File.ReadAllText(computer.ReportPath), StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(folder, "config.json"), """{"server_url":"https://fog.example/fog","host_id":12}""");
        File.WriteAllText(Path.Combine(folder, "cert.pem"), "x");
        Assert.Equal(ComputerVerdict.Right, computer.Report().Verdict);
    }

    [UnixPowerShellFact]
    public void Task_RunsUntilNothingChanges()
    {
        using var computer = new ReportSandbox(NewPreset()).Done();
        computer.Phase("PostSetup", 0, ("Logiciel 01 : VLC", "Deferred", "", 0));
        Assert.Equal(0, computer.Run("Register").ExitCode);
        Assert.True(computer.TaskRegistered);
        Assert.False(File.Exists(computer.ReportPath));

        Assert.Equal(["VLC en attente"], computer.Report("Task").Waiting);
        Assert.True(computer.TaskRegistered);

        // Rien n'a bougé : le rapport n'est pas refait.
        var before = File.GetLastWriteTimeUtc(computer.ReportPath);
        computer.Report("Task");
        Assert.Equal(before, File.GetLastWriteTimeUtc(computer.ReportPath));

        computer.Phase("Deferred", 0, ("Logiciel reporté : VLC", "Succeeded", "", 30));
        Assert.Equal(ComputerVerdict.Right, computer.Report("Task").Verdict);
        Assert.False(computer.TaskRegistered);
    }

    /// <summary>Tout est fini dès la post-installation : la tâche s'en va à son premier passage, sans refaire le rapport.</summary>
    [UnixPowerShellFact]
    public void Task_LeavesAtOnce_WhenNothingIsExpected()
    {
        using var computer = new ReportSandbox(NewPreset()).Done();
        computer.Phase("PostSetup", 0);
        computer.Run("Register");
        Assert.Equal(ComputerVerdict.Right, computer.Report().Verdict);
        Assert.True(computer.TaskRegistered);

        Assert.Equal("PostSetup", computer.Report("Task").Trigger);
        Assert.False(computer.TaskRegistered);
    }

    [UnixPowerShellFact]
    public void Task_StaysWhenAskedAtEveryStartup()
    {
        using var computer = new ReportSandbox(NewPreset(p => p.PostSetup.Report.EveryStartup = true)).Done();
        computer.Phase("PostSetup", 0);
        computer.Run("Register");
        Assert.Equal(ComputerVerdict.Right, computer.Report("Task").Verdict);
        Assert.True(computer.TaskRegistered);
    }

    [UnixPowerShellFact]
    public void SharedFolder_IsRetriedAndHoldsOneFilePerComputer()
    {
        using var share = new TempDirectory();
        var folder = Path.Combine(share.FullName, "rapports");
        using var computer = new ReportSandbox(NewPreset(), $"$ReportOptions.Folder = '{folder}'").Done();
        computer.Phase("PostSetup", 0);
        computer.Run("Register");

        // Partage absent : la tâche reste et réessaie.
        Assert.Equal(ComputerVerdict.Right, computer.Report("Task").Verdict);
        Assert.True(computer.TaskRegistered);

        Directory.CreateDirectory(folder);
        computer.Report("Task");
        Assert.False(computer.TaskRegistered);
        Assert.Equal("PC-01.json", Path.GetFileName(Assert.Single(Directory.GetFiles(folder))));
        Assert.Equal(File.ReadAllText(computer.ReportPath), File.ReadAllText(Path.Combine(folder, "PC-01.json")));

        // Renommé : l'ancien fichier part. Un fichier du même nom venu d'un autre ordinateur reste.
        File.WriteAllText(Path.Combine(folder, "PC-02.json"), """{"key":"AUTRE"}""");
        computer.Registry["ActiveComputerName|ComputerName"] = computer.Registry["ComputerName|ComputerName"] = "PC-02";
        computer.Report();
        Assert.Equal(["PC-02-4A4E31.json", "PC-02.json"], Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("""{"key":"AUTRE"}""", File.ReadAllText(Path.Combine(folder, "PC-02.json")));
    }

    [UnixPowerShellFact]
    public void Snapin_OutputFitsInFogAndIsReadBack()
    {
        var preset = NewPreset(p => p.PostSetup.Software.AddRange(Enumerable.Range(1, 80).Select(i => Software($"Élément absent numéro {i} {Guid.NewGuid()}"))));
        using var computer = new ReportSandbox(preset).Done();
        computer.Phase("PostSetup", 1, [.. Enumerable.Range(1, 120).Select(i => ($"Logiciel {i:00} : Application {Guid.NewGuid()}", i % 3 == 0 ? "Failed" : "Succeeded", $"Code de sortie {i * 7919} {Guid.NewGuid()}", i))]);

        var run = computer.Run("Snapin");

        Assert.Equal(0, run.ExitCode);
        Assert.InRange(Encoding.UTF8.GetByteCount(run.StandardOutput), 200, 4000);
        Assert.True(run.StandardOutput.All(char.IsAscii));
        Assert.StartsWith("PC-01 - echec - Application ", run.StandardOutput, StringComparison.Ordinal);
        var report = ComputerReport.ParseOutput(run.StandardOutput)!;
        Assert.Equal(ComputerVerdict.Failed, report.Verdict);
        Assert.InRange(report.Cut, 1, 6);
        Assert.NotEmpty(report.Reasons);
        Assert.Equal("LENOVO", report.Computer.Manufacturer);

        // Un ordinateur ordinaire tient en entier.
        computer.Install(NewPreset());
        computer.Phase("PostSetup", 0, [.. Enumerable.Range(1, 15).Select(i => ($"Logiciel {i:00} : Application {i}", "Succeeded", "", i))]);
        report = ComputerReport.ParseOutput(computer.Run("Snapin").StandardOutput)!;
        Assert.Equal((0, 15), (report.Cut, report.Software.Count));
    }

    [UnixPowerShellFact]
    public void Snapin_AsksToBeRunAgainWhilePostSetupRuns()
    {
        using var computer = new ReportSandbox(NewPreset());
        computer.State("autre", "x");
        var run = computer.Run("Snapin");

        // Un code de sortie Unix tient sur un octet.
        Assert.Equal(OperatingSystem.IsWindows() ? 1618 : 1618 & 255, run.ExitCode);
        Assert.Equal(["Post-installation en cours"], ComputerReport.ParseOutput(run.StandardOutput)!.Waiting);
    }

    /// <summary>Ce qu'un programme a écrit sur sa sortie d'erreur n'est dit qu'avec l'échec de son étape.</summary>
    [UnixPowerShellFact]
    public void Journal_ShowsTheErrorOutputOfTheStepThatFailed()
    {
        using var computer = new ReportSandbox(NewPreset()).Done();
        computer.Phase("PostSetup", 2, ("Imprimante", "Failed", "code 5", 1));
        string[] steps = [">>> Téléchargement", "Sortie d'erreur (fin) :", "    | 100 %", "<<< Téléchargement : réussie (3 s)", ">>> Imprimante"];
        computer.Log("PostSetup", [.. steps.Select(s => "2026-12-28 10:05:00 [INFO] " + s), "2026-12-28 10:05:01 [ERREUR] Échec de « Imprimante » : code 5"]);
        Assert.Equal(["2026-12-28 10:05:01 PostSetup : Échec de « Imprimante » : code 5"], computer.Report().Journal);

        steps = [.. steps, "Sortie d'erreur (fin) :", "    | pilote introuvable"];
        computer.Log("PostSetup", [.. steps.Select(s => "2026-12-28 10:05:00 [INFO] " + s), "2026-12-28 10:05:01 [ERREUR] Échec de « Imprimante » : code 5"]);
        Assert.Equal(["2026-12-28 10:05:01 PostSetup : pilote introuvable", "2026-12-28 10:05:01 PostSetup : Échec de « Imprimante » : code 5"], computer.Report().Journal);
    }

    [UnixPowerShellTheory]
    [InlineData(5_000, true)]
    [InlineData(900_000, false)]
    public void FinalRestart_IsKnownWhateverTheTimeSinceTheStart(int elapsed, bool isWaiting)
    {
        using var computer = new ReportSandbox(NewPreset()).Done();
        computer.Phase("PostSetup", 0);

        // Après 24,9 jours, le compteur de Windows est négatif : le Registre le rend sans signe, au-delà de 2 147 483 647.
        computer.Registry["NTLikeFinalRestart|Uptime"] = 4_294_960_000u;
        computer.Write("compteur.txt", unchecked((int)4_294_960_000u + elapsed).ToString(System.Globalization.CultureInfo.InvariantCulture));
        computer.Edit("[Environment]::TickCount", "[int][System.IO.File]::ReadAllText((Join-Path $TestRoot 'compteur.txt'))");

        Assert.Equal(isWaiting, computer.Run("Snapin").ExitCode != 0);
        Assert.DoesNotContain("Rapport impossible", computer.JournalText, StringComparison.Ordinal);
    }

    /// <summary>
    /// Redémarrage final programmé à l'instant : FOG attend, même si l'horloge vient d'être remise à l'heure. Sans clé volatile, un témoin daté du
    /// futur est celui d'un redémarrage passé.
    /// </summary>
    [UnixPowerShellFact]
    public void Snapin_WaitsForTheFinalRestartOnlyOnce()
    {
        using var computer = new ReportSandbox(NewPreset()).Done();
        computer.Phase("PostSetup", 0);
        computer.State("PostSetup.restart", "x");
        Assert.NotEqual(0, computer.Run("Snapin").ExitCode);

        File.SetLastWriteTimeUtc(Path.Combine(computer.Payload, "State", "PostSetup.restart"), DateTime.UtcNow.AddHours(7));
        computer.Registry["NTLikeFinalRestart|Uptime"] = Environment.TickCount;
        Assert.NotEqual(0, computer.Run("Snapin").ExitCode);

        computer.Registry.Remove("NTLikeFinalRestart|Uptime");
        Assert.Equal(0, computer.Run("Snapin").ExitCode);
    }

    [UnixPowerShellFact]
    public async Task Snapin_ReturnsTheReportItselfForTheLegacyClient()
    {
        using var listener = Listen(out var port);
        var received = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            using var reader = new StreamReader(context.Request.InputStream);
            var body = await reader.ReadToEndAsync();
            context.Response.Close();
            return (context.Request.HttpMethod, context.Request.Url!.PathAndQuery, body);
        });
        using var computer = new ReportSandbox(NewPreset()).Done();
        computer.Phase("PostSetup", 0);

        var run = computer.Run("Snapin", environment: new Dictionary<string, string> { ["FOG_URL"] = $"http://127.0.0.1:{port}/fog", ["FOG_SNAPIN_TASK_ID"] = "42", ["FOG_MAC_ADDRESSES"] = "02:15:5D:00:00:21" });

        var (method, address, form) = await received.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("POST", method);
        Assert.Equal("/fog/service/snapins.checkin.php?taskid=42&exitcode=0&mac=02%3A15%3A5D%3A00%3A00%3A21", address);
        var text = WebUtility.UrlDecode(Assert.Single(form.Split('&')).Split('=', 2)[1]);
        Assert.Equal(run.StandardOutput.Trim().ReplaceLineEndings("\n"), text);
        Assert.Equal("PC-01", ComputerReport.ParseOutput(text)!.Name.Current);
    }

    [UnixPowerShellFact]
    public void Prepare_ForgetsTheReferenceComputer()
    {
        using var computer = new ReportSandbox(NewPreset()).Done();
        computer.Phase("PostSetup", 1, ("Script 01 : Réglages", "Failed", "Accès refusé", 1), ("Logiciel 01 : 7-Zip", "Succeeded", "", 12));
        Assert.Equal(ComputerVerdict.Failed, computer.Report().Verdict);

        Assert.Equal(0, computer.Run("Prepare").ExitCode);
        Assert.False(File.Exists(computer.ReportPath));
        Assert.True(computer.TaskRegistered);

        var report = computer.Report();
        Assert.Equal(ComputerVerdict.Right, report.Verdict);
        Assert.True(Assert.Single(report.Phases).Reference);
        Assert.Equal("7-Zip", Assert.Single(report.Software).Name);
    }

    /// <summary>Les journaux de la machine de référence restent dans l'image : ni ses erreurs ni ses secrets ne sont ceux du poste cloné.</summary>
    [UnixPowerShellFact]
    public void Clone_DoesNotTellTheJournalOfTheReference()
    {
        using var computer = new ReportSandbox(NewPreset()).Done();
        computer.Phase("PostSetup", 0);
        computer.Log("PostSetup", @"2025-11-28 10:05:00 [ERREUR] Échec de « Réglages »", @"2025-11-28 10:06:00 [AVERTISSEMENT] Secret encore présent : C:\Windows\Panther\unattend.xml");
        computer.Run("Prepare");
        StartClone(computer);
        Assert.Equal(ComputerVerdict.Right, computer.Report("Task").Verdict);

        var later = DateTime.Now.AddMinutes(1).ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        computer.Log("CloneSetup", later + " [AVERTISSEMENT] Secret encore présent : ouverture automatique");
        var report = computer.Report();
        Assert.Equal(["Secret encore présent : ouverture automatique"], report.Reasons);
        Assert.Equal([later + " CloneSetup : Secret encore présent : ouverture automatique"], report.Journal);
    }

    /// <summary>Préparée puis laissée en marche (sysprep lancé à la main), la machine de référence ne fait pas le rapport du clone à sa place.</summary>
    [UnixPowerShellFact]
    public void Clone_StartsItsOwnMonthOfTries()
    {
        using var computer = new ReportSandbox(NewPreset()).Done();
        computer.Phase("PostSetup", 0, ("Logiciel 01 : VLC", "Deferred", "", 0));
        Assert.Equal(0, computer.Run("Prepare").ExitCode);
        Assert.Equal(0, computer.Run("Task").ExitCode);
        Assert.False(File.Exists(computer.ReportPath));
        Assert.True(computer.TaskRegistered);

        // La tâche de l'image date de la capture : elle est refaite sur le poste, une fois.
        StartClone(computer);
        File.Delete(Path.Combine(computer.Root, "task"));
        Assert.Equal(["VLC en attente"], computer.Report("Task").Waiting);
        Assert.True(computer.TaskRegistered);
        File.Delete(Path.Combine(computer.Root, "task"));
        computer.Phase("Deferred", 0, ("Logiciel reporté : VLC", "Deferred", "", 0));
        computer.Report("Task");
        Assert.False(computer.TaskRegistered);
    }

    [UnixPowerShellFact]
    public void Snapin_DoesNotHoldTheOthers_WhileASessionOrTheDomainIsAwaited()
    {
        using var computer = new ReportSandbox(NewPreset(p => p.PostSetup.Software.Add(Software("Office", PostSetupPhase.FirstLogon)))).Done();
        computer.Phase("PostSetup", 0);

        var run = computer.Run("Snapin");
        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith("PC-01 - a verifier - Premiere session attendue", run.StandardOutput, StringComparison.Ordinal);
        Assert.True(ComputerReportEntry.Of(ComputerReport.ParseOutput(run.StandardOutput)!).IsWaiting);

        computer.State(@"Waiting\DomainJoin.ps1", "x");
        computer.Registry["ComputerName|ComputerName"] = "PC-02";
        Assert.Equal(0, computer.Run("Snapin").ExitCode);
    }

    /// <summary>Service pas encore démarré, contrôleur muet, pilote que Windows Update apporte : le rapport est refait jusqu'à ce que ce soit réglé.</summary>
    [UnixPowerShellTheory]
    [InlineData("service")]
    [InlineData("canal")]
    [InlineData("pilote")]
    [InlineData("secret")]
    public void Task_StaysWhileAReasonCanDisappearByItself(string reason)
    {
        using var share = new TempDirectory();
        var preset = reason == "service" ? WithFogClient() : NewPreset();
        using var computer = new ReportSandbox(preset, $"$ReportOptions.Folder = '{share.FullName}'").Done();
        computer.Phase("PostSetup", 0);
        computer.Run("Register");
        computer.Cim["Win32_ComputerSystem"] = [new { Manufacturer = "LENOVO", Model = "T14", PartOfDomain = true, Domain = "corp.example" }];
        Set(broken: true);
        Assert.Equal(ComputerVerdict.Review, computer.Report("Task").Verdict);
        Assert.True(computer.TaskRegistered);
        Assert.Equal(ComputerVerdict.Review, computer.Report("Task").Verdict);
        Assert.True(computer.TaskRegistered);

        Set(broken: false);
        Assert.Equal(ComputerVerdict.Right, computer.Report("Task").Verdict);
        Assert.Equal(ComputerVerdict.Right, ComputerReport.Parse(File.ReadAllText(Path.Combine(share.FullName, "PC-01.json")))!.Verdict);

        // Après une semaine, ce qui reste est définitif.
        Set(broken: true);
        computer.Run("Register");
        Age(computer, days: 8);
        Assert.Equal(ComputerVerdict.Review, computer.Report("PostSetup").Verdict);
        computer.Report("Task");
        Assert.False(computer.TaskRegistered);

        void Set(bool broken)
        {
            switch (reason)
            {
                case "service": computer.Cim["Win32_Service"] = [new { Name = "FOGService", State = broken ? "Stopped" : "Running", PathName = (string?)null }]; break;
                case "canal": computer.Channel = !broken; break;
                case "pilote": computer.Cim["Win32_PnPEntity"] = broken ? [new { Name = "Carte graphique", HardwareID = new[] { @"PCI\VEN_10DE" }, PNPClass = (string?)null, ConfigManagerErrorCode = 28, PNPDeviceID = "x" }] : []; break;
                default: computer.Log("Deferred", broken ? "2026-12-28 10:05:00 [AVERTISSEMENT] Secret encore présent : ouverture automatique" : "2026-12-28 10:06:00 [INFO] Contrôle des secrets : aucun"); break;
            }
        }
    }

    /// <summary>Le client FOG donne le nom après le premier rapport : le dossier partagé finit avec le bon.</summary>
    [UnixPowerShellFact]
    public void NameGivenByFog_IsReported()
    {
        using var share = new TempDirectory();
        using var computer = new ReportSandbox(WithFogClient(), $"$ReportOptions.Folder = '{share.FullName}'").Done();
        computer.Phase("PostSetup", 0);
        computer.Cim["Win32_Service"] = [new { Name = "FOGService", State = "Running", PathName = (string?)null }];
        computer.Registry["ActiveComputerName|ComputerName"] = computer.Registry["ComputerName|ComputerName"] = "DESKTOP-7HK2Q1A";
        computer.Run("Register");
        Assert.Equal(ComputerVerdict.Right, computer.Report().Verdict);
        computer.Report("Task");
        Assert.True(computer.TaskRegistered);

        computer.Registry["ComputerName|ComputerName"] = "PC-07";
        Assert.Equal(["Redémarrage attendu pour le nom PC-07"], computer.Report("Task").Waiting);
        computer.Registry["ActiveComputerName|ComputerName"] = "PC-07";
        Assert.Equal("PC-07", computer.Report("Task").Name.Current);
        Assert.Equal("PC-07.json", Path.GetFileName(Assert.Single(Directory.GetFiles(share.FullName))));

        Age(computer, days: 2);
        File.SetLastWriteTimeUtc(computer.ReportPath, DateTime.UtcNow.AddHours(-7));
        computer.Report("Task");
        Assert.False(computer.TaskRegistered);
    }

    /// <summary>Un logiciel installé pour chaque utilisateur est nommé, et son échec chez l'un d'eux est dit, sans rien d'autre de leur profil.</summary>
    [UnixPowerShellFact]
    public void SoftwareOfEachUser_IsReported()
    {
        using var computer = new ReportSandbox(NewPreset(p => p.PostSetup.Software.Add(Software("Teams", PostSetupPhase.EveryUserFirstLogon)))).Done();
        computer.Phase("PostSetup", 0);
        computer.Run("Register");
        computer.Cim["Win32_UserProfile"] = [new { LocalPath = Path.Combine(computer.Root, "alice") }, new { LocalPath = Path.Combine(computer.Root, "bob") }, new { LocalPath = Path.Combine(computer.Root, "absent") }];

        var report = computer.Report("Task");
        Assert.Equal((ComputerVerdict.Right, ReportedSoftwareState.Pending), (report.Verdict, Assert.Single(report.Software).State));
        Assert.True(computer.TaskRegistered);

        Session("alice", "Succeeded");
        Session("bob", "Failed");
        report = computer.Report("Task");
        Assert.Equal(["Teams : échec pour 1 utilisateur"], report.Reasons);
        Assert.Equal(("Teams", ReportedSoftwareState.Failed), (Assert.Single(report.Software).Name, report.Software[0].State));
        Assert.DoesNotContain("bob", File.ReadAllText(computer.ReportPath), StringComparison.Ordinal);

        Session("bob", "Succeeded");
        report = computer.Report("Task");
        Assert.Equal((ComputerVerdict.Right, ReportedSoftwareState.Succeeded), (report.Verdict, Assert.Single(report.Software).State));
        Assert.False(computer.TaskRegistered);

        void Session(string user, string status)
        {
            var folder = Directory.CreateDirectory(Path.Combine(computer.Root, user, "AppData", "Local", "NTLike")).FullName;
            File.WriteAllText(Path.Combine(folder, "UserFirstLogon.result.json"), $$"""{"script":"UserFirstLogon","steps":[{"name":"Logiciel 01 : Teams","status":"{{status}}","message":"bob","seconds":3},{"name":"Logiciel 02 : Inconnu de bob","status":"Failed","message":"","seconds":1}]}""");
        }
    }

    /// <summary>Windows Server 2025 n'a pas la valeur PEFirmwareType ; l'état du démarrage sécurisé n'existe qu'avec UEFI.</summary>
    [UnixPowerShellFact]
    public void Firmware_IsKnownWithoutItsUsualValue()
    {
        using var computer = new ReportSandbox(NewPreset()).Done();
        computer.Registry.Remove("Control|PEFirmwareType");
        computer.Registry["State|UEFISecureBootEnabled"] = 0;
        Assert.Equal((true, false), (computer.Report().Start.Uefi, computer.Report().Start.SecureBoot));

        computer.Registry["Control|PEFirmwareType"] = 1;
        Assert.False(computer.Report().Start.Uefi);

        // Ni l'une ni l'autre : la fonction de Windows répond, absente ici.
        computer.Registry.Remove("Control|PEFirmwareType");
        computer.Registry.Remove("State|UEFISecureBootEnabled");
        Assert.Equal((null, null), (computer.Report().Start.Uefi, computer.Report().Start.SecureBoot));
    }

    [UnixPowerShellFact]
    public void OtherImage_IsSaid()
    {
        using var computer = new ReportSandbox(NewPreset(p => p.PostSetup.Software.Add(Software("7-Zip"))));
        computer.Registry.Remove("Build|Id");
        var script = Path.Combine(computer.Root, "snapin.ps1");
        File.Move(computer.ScriptPath, script);

        var run = computer.Run("Snapin", script);

        Assert.Equal(["Image faite sans NTLike"], ComputerReport.ParseOutput(run.StandardOutput)!.Reasons);
    }

    private static Preset NewPreset(Action<Preset>? configure = null)
    {
        var preset = new Preset { Name = "Postes", PostSetup = { Report = { Enabled = true } } };
        configure?.Invoke(preset);
        return preset;
    }

    private static Preset WithFogClient() => NewPreset(p =>
    {
        p.Deployment.Fog.Enabled = true;
        p.Deployment.Fog.ClientMsiPath = @"D:\fog.msi";
    });

    /// <summary>L'image est sur un autre ordinateur, qui démarre.</summary>
    private static void StartClone(ReportSandbox computer) => computer.Cim["Win32_OperatingSystem"] = [new { LastBootUpTime = DateTime.Now.AddMinutes(-3) }];

    /// <summary>Le premier rapport date de ce nombre de jours.</summary>
    private static void Age(ReportSandbox computer, int days)
    {
        var path = Path.Combine(computer.Payload, "Report", "Report.state.json");
        var state = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        state["First"] = DateTime.UtcNow.AddDays(-days).Ticks;
        File.WriteAllText(path, state.ToJsonString());
    }

    private static SoftwareItem Software(string name, PostSetupPhase phase = PostSetupPhase.SetupComplete, bool enabled = true) =>
        new() { Name = name, Kind = SoftwareKind.Exe, Source = @"D:\setup.exe", Phase = phase, Enabled = enabled };

    /// <summary>Écoute sur un port libre ; un autre essai peut le prendre entre la sonde et l'écoute : un autre port est alors essayé.</summary>
    private static HttpListener Listen(out int port)
    {
        for (var attempt = 0; ; attempt++)
        {
            port = FreePort();
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
                return listener;
            }
            catch (HttpListenerException) when (attempt < 20)
            {
                listener.Close();
            }
        }
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}
