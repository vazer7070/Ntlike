using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Tests.Unattend;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Deployment.Disks;

public sealed class SetupDiskScriptTests
{
    private static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";

    private static UnattendOptions Options(Action<UnattendOptions>? configure = null)
    {
        var options = UnattendTestData.Minimal();
        options.DiskLayout = DiskLayoutKind.UefiGptWithRecovery;
        options.TargetDisk = new TargetDiskOptions { Choice = TargetDiskChoice.Smallest };
        options.EditionIndex = 3;
        configure?.Invoke(options);
        return options;
    }

    private static UnattendDocument Generate(Action<UnattendOptions>? configure = null, UnattendScenario scenario = UnattendScenario.MediaInstall) =>
        UnattendTestData.Generate(scenario, Options(configure), image: TestContexts.Windows11Pro());

    private static string File(UnattendDocument document, string name) =>
        XDocument.Parse(document.Text).Descendants(SetupDiskScript.Ns + "File").Single(f => f.Attribute("name")!.Value == name).Value.ReplaceLineEndings("\r\n");

    /// <summary>Sans disque sûr, l'installation de Windows doit ouvrir sa page des disques : elle ne trouve donc aucun disque dans le fichier.</summary>
    [Fact]
    public void ARule_LeavesNoDiskToSetup()
    {
        var document = Generate();
        var root = XDocument.Parse(document.Text).Root!;
        Assert.Empty(root.Descendants(Ns + "DiskConfiguration"));
        Assert.Empty(root.Descendants(Ns + "InstallTo"));
        Assert.Equal("3", root.Descendants(Ns + "MetaData").Single().Element(Ns + "Value")!.Value);
        Assert.Equal(["install.cmd", "disks.vbs", "layout.txt"], root.Descendants(SetupDiskScript.Ns + "File").Select(f => f.Attribute("name")!.Value));
        Assert.Contains(UnattendIssueCodes.DiskRuleScript, document.Issues.Select(i => i.Code));
        Assert.DoesNotContain(UnattendIssueCodes.DiskIdNotStable, document.Issues.Select(i => i.Code));

        var paths = root.Descendants(Ns + "settings").Single(s => s.Attribute("pass")!.Value == "windowsPE").Descendants(Ns + "Path").Select(p => p.Value).ToList();
        Assert.All(paths, p => Assert.InRange(p.Length, 1, 255));
        Assert.Equal(SetupDiskScript.Commands.Select(c => c.CommandLine), paths);
        Assert.All(document.Text, c => Assert.InRange(c, '\t', '~'));
    }

    [Fact]
    public void ANumberAlone_KeepsTheAnswerFileOfSetup()
    {
        var before = Generate(o => o.TargetDisk = new());
        Assert.DoesNotContain("urn:ntlike", before.Text, StringComparison.Ordinal);
        Assert.Contains("<DiskID>0</DiskID>", before.Text, StringComparison.Ordinal);
        Assert.Contains("urn:ntlike", Generate(o => o.TargetDisk = new() { UsedDisk = UsedDiskAction.EmptyOnly }).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void UserCommandsRunBeforeTheDisk_AndTheImageGetsWhatSetupWouldHaveSet()
    {
        var document = Generate(o =>
        {
            o.WinPECommands = [new UnattendCommand { CommandLine = "cmd.exe /c echo avant" }];
            o.ProductKey = "VK7JG-NPHTM-C97JM-9MPGT-3V66T";
            o.DisableUac = true;
        });
        var settings = XDocument.Parse(document.Text).Root!.Elements(Ns + "settings").ToDictionary(s => s.Attribute("pass")!.Value);
        Assert.Equal("cmd.exe /c echo avant", settings["windowsPE"].Descendants(Ns + "Path").First().Value);
        Assert.Equal("VK7JG-NPHTM-C97JM-9MPGT-3V66T", settings["specialize"].Descendants(Ns + "ProductKey").Single().Value);
        Assert.NotEmpty(settings["specialize"].Descendants(Ns + "UserLocale"));
        Assert.Contains("/Apply-Unattend:", File(document, "install.cmd"), StringComparison.Ordinal);
        Assert.DoesNotContain("/Apply-Unattend:", File(Generate(), "install.cmd"), StringComparison.Ordinal);
    }

    [Fact]
    public void TheWdsClient_AsksForTheDisk()
    {
        var document = Generate(scenario: UnattendScenario.WdsClient);
        Assert.DoesNotContain("DiskConfiguration", document.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("urn:ntlike", document.Text, StringComparison.Ordinal);
        Assert.Contains(document.Issues, i => i.Code == UnattendIssueCodes.WdsDiskRule && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void PartitionsOfAFragment_ReplaceTheRule()
    {
        var document = Generate(o => o.Fragments =
        [
            new UnattendFragment
            {
                Pass = UnattendPass.WindowsPE,
                Xml = "<component name=\"Microsoft-Windows-Setup\"><DiskConfiguration><Disk><DiskID>1</DiskID></Disk></DiskConfiguration></component>",
            },
        ]);
        Assert.DoesNotContain("urn:ntlike", document.Text, StringComparison.Ordinal);
        Assert.Contains(UnattendIssueCodes.DiskRuleReplacedByFragment, document.Issues.Select(i => i.Code));
    }

    [Fact]
    public void EveryCheck_ComesBeforeTheErasure()
    {
        var script = File(Generate(), "install.cmd");
        var erase = script.IndexOf("diskpart /s", StringComparison.Ordinal);
        foreach (var check in new[] { "goto ntl_no_media", "goto ntl_no_edition", "goto ntl_no_firmware", "\"%NTL_CODE%\"==\"10\" goto ntl_setup", "partition.txt\" goto ntl_setup" })
        {
            Assert.InRange(script.IndexOf(check, StringComparison.Ordinal), 1, erase);
        }

        Assert.DoesNotContain("goto ntl_setup\r\n", script[erase..script.IndexOf(":ntl_no_media", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Contains("set NTL_EDITION=/Index:3\r\n", script, StringComparison.Ordinal);
        Assert.Contains("NTL_CHOICE", File(Generate(o => o.EditionIndex = null), "install.cmd"), StringComparison.Ordinal);

        // Un nom que le script ne sait pas écrire est demandé, jamais deviné.
        Assert.Contains("NTL_CHOICE", File(Generate(o => (o.EditionIndex, o.EditionName) = (null, "Édition d'école")), "install.cmd"), StringComparison.Ordinal);
        Assert.Contains("set NTL_EDITION=/Name:\"Windows 11 Pro\"\r\n", File(Generate(o => (o.EditionIndex, o.EditionName) = (null, "Windows 11 Pro")), "install.cmd"), StringComparison.Ordinal);
    }

    /// <summary>
    /// Fichier de réponses exécuté de bout en bout : ses commandes windowsPE extraient les scripts, qui sont lancés. Les programmes
    /// qui toucheraient au poste sont remplacés par un script qui note l'appel.
    /// </summary>
    [CmdFact]
    public void TheAnswerFile_InstallsOnTheChosenDisk_OrLeavesEverythingToSetup()
    {
        if (WindowsPrograms.Cscript is null)
        {
            return;
        }

        var chosen = Run(disk: 10, firmware: "0x2");
        Assert.Equal(
            ["dism /Get-ImageInfo", "wpeutil UpdateBootInfo", "reg query", "disks", "diskpart /s", "dism /Apply-Image", "bcdboot", "bcdedit /set", "wpeutil reboot"],
            chosen.Calls.Where(c => !c.StartsWith("wpeutil SetKeyboardLayout", StringComparison.Ordinal) && !c.StartsWith("W:", StringComparison.Ordinal)));
        Assert.True(chosen.HasAnswerFile);
        Assert.Contains("Installation terminee", chosen.Log, StringComparison.Ordinal);
        Assert.Contains("INVENTAIRE", chosen.Log, StringComparison.Ordinal);

        foreach (var other in new[] { Run(disk: 11, firmware: "0x2"), Run(disk: 12, firmware: "0x2"), Run(disk: 13, firmware: "0x2"), Run(disk: 1, firmware: "0x2"), Run(disk: 10, firmware: "0x1"), Run(disk: 10, firmware: "0x2", failing: "dism") })
        {
            Assert.DoesNotContain(other.Calls, c => c.StartsWith("diskpart", StringComparison.Ordinal) || c.StartsWith("bcdboot", StringComparison.Ordinal));
            Assert.Contains("Aucun disque n'a ete modifie", other.Log, StringComparison.Ordinal);
            Assert.False(other.HasAnswerFile);
        }

        // Après l'effacement, l'échec est dit et rien ne redémarre.
        var broken = Run(disk: 10, firmware: "0x2", failing: "diskpart");
        Assert.Contains("ERREUR apres l'effacement", broken.Log, StringComparison.Ordinal);
        Assert.DoesNotContain("wpeutil reboot", broken.Calls);
    }

    private static (List<string> Calls, string Log, bool HasAnswerFile) Run(int disk, string firmware, string? failing = null)
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-setup-").FullName;
        try
        {
            var native = WindowsPrograms.PathOf(folder);
            foreach (var name in new[] { "Windows/Panther", "media/sources", "W/Windows/System32", "S", "R" })
            {
                Directory.CreateDirectory(Path.Combine(folder, name));
            }

            System.IO.File.WriteAllText(Path.Combine(folder, "media/sources/install.wim"), "image");
            string[] programs = ["dism", "diskpart", "bcdboot", "bcdedit", "wpeutil", "drvload", "robocopy", "reg", "ping"];
            string Mocked(string text)
            {
                text = Regex.Replace(text, @"X:\\Windows\\System32\\cscript\.exe //Nologo //E:vbscript ""%NTL_WORK%\\disks\.vbs""", "cmd /d /c " + native.Replace("$", "$$", StringComparison.Ordinal) + "\\mock.cmd disks");
                foreach (var program in programs)
                {
                    text = Regex.Replace(text, @"(?m)(^|\\"" |\) do |\('|SWM )" + program + " (?=[/A-Za-z-])", "$1cmd /d /c " + native.Replace("$", "$$", StringComparison.Ordinal) + "\\mock.cmd " + program + " ");
                }

                return text.Replace("\npause", "\nrem", StringComparison.Ordinal)
                    .Replace("\"%~d1\"", "\"" + native + "\\media\"", StringComparison.Ordinal)
                    .Replace("X:\\", native + "\\", StringComparison.Ordinal)
                    .Replace("W:\\", native + "\\W\\", StringComparison.Ordinal);
            }

            var document = Generate(o => o.TargetDisk = new() { Choice = TargetDiskChoice.Largest });
            var text = Mocked(document.Text);
            foreach (var line in text.Split("\r\n").Where(l => !l.Contains("mock.cmd", StringComparison.Ordinal)))
            {
                Assert.DoesNotMatch(@"(?i)(^|\) do |\('| )(dism|diskpart|bcdboot|bcdedit|wpeutil|drvload) [/A-Za-z]", line);
            }

            System.IO.File.WriteAllText(Path.Combine(folder, "Windows/Panther/unattend.xml"), text, Encoding.ASCII);
            System.IO.File.WriteAllText(
                Path.Combine(folder, "mock.cmd"),
                "@echo off\r\n>>" + native + "\\calls.log echo %1 %2\r\nif \"%1\"==\"disks\" goto disks\r\nif \"%1\"==\"reg\" echo     PEFirmwareType    REG_DWORD    " + firmware + "\r\nif \"%1\"==\"" + (failing ?? "-") + "\" exit /b 5\r\nexit /b 0\r\n"
                + ":disks\r\necho INVENTAIRE\r\n>" + native + "\\NTLike\\disk.txt echo DISK=4\r\n>" + native + "\\NTLike\\partition.txt echo select disk 4\r\nexit /b " + disk + "\r\n");
            System.IO.File.WriteAllText(Path.Combine(folder, "setup.cmd"), "@echo off\r\n" + string.Concat(SetupDiskScript.Commands.Select(c => Mocked(c.CommandLine) + "\r\n")));
            if (!OperatingSystem.IsWindows())
            {
                // Le cscript de Wine refuse //E:vbscript.
                var setup = Path.Combine(folder, "setup.cmd");
                System.IO.File.WriteAllText(setup, System.IO.File.ReadAllText(setup).Replace(" //E:vbscript", string.Empty, StringComparison.Ordinal));
            }

            var (_, output) = WindowsPrograms.Run(WindowsPrograms.Cmd!, ["/d", "/c", native + "\\setup.cmd"]);
            var calls = Path.Combine(folder, "calls.log");
            Assert.True(System.IO.File.Exists(calls), output + (System.IO.File.Exists(Path.Combine(folder, "ntlike.vbs")) ? System.IO.File.ReadAllText(Path.Combine(folder, "ntlike.vbs")) : "pas de script"));

            // Les fichiers extraits sont ceux du document.
            foreach (var name in new[] { "disks.vbs", "layout.txt" })
            {
                Assert.Equal(Mocked(File(document, name)), System.IO.File.ReadAllText(Path.Combine(folder, "NTLike", name)).ReplaceLineEndings("\r\n"));
            }

            return (
                System.IO.File.ReadAllLines(calls).Select(l => l.Trim() switch
                {
                    var c when c.StartsWith("disks", StringComparison.Ordinal) => "disks",
                    var c when c.StartsWith("bcdboot", StringComparison.Ordinal) => "bcdboot",
                    var c => c,
                }).Where(c => !c.StartsWith("ping", StringComparison.Ordinal)).ToList(),
                System.IO.File.ReadAllText(Path.Combine(folder, "NTLike", "deploy.log")),
                System.IO.File.Exists(Path.Combine(folder, "W/Windows/Panther/unattend.xml")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
