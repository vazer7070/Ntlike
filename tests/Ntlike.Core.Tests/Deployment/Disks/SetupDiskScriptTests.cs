using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Imaging;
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

    private static UnattendDocument Generate(Action<UnattendOptions>? configure = null, UnattendScenario scenario = UnattendScenario.MediaInstall, MediaOptions? media = null, WimImageInfo? image = null) =>
        new UnattendGenerator().GenerateDocument(new UnattendRequest { Scenario = scenario, Options = Options(configure), TargetImage = image ?? TestContexts.Windows11Pro(), Media = media });

    private static string? Key(UnattendDocument document, string pass) =>
        XDocument.Parse(document.Text).Root!.Elements(Ns + "settings").Single(s => s.Attribute("pass")!.Value == pass).Descendants(Ns + "ProductKey").SingleOrDefault() is { } key
            ? (key.Element(Ns + "Key") ?? key).Value
            : null;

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

    /// <summary>L'installation de Windows ne pose pas l'image : la clé qu'elle aurait prise est donnée à la passe specialize.</summary>
    [Fact]
    public void TheKeyOfTheMedia_GoesToTheInstalledWindows()
    {
        const string ServerKey = "VDYBN-27WPP-V4HQT-9VMD4-VMK7H";
        const string PidKey = "NPPR9-FWDCX-D2C8J-H872K-2YT43";
        var server = new WimImageInfo { Index = 1, Name = "Windows Server 2022 Standard", EditionId = "ServerStandard", Build = 20348, InstallationType = "Server", Architecture = ImageArchitecture.Amd64 };
        var kms = Generate(image: server);
        Assert.Contains(UnattendIssueCodes.GenericKeyInserted, kms.Issues.Select(i => i.Code));
        Assert.Equal(ServerKey, Key(kms, "windowsPE"));
        Assert.Equal(ServerKey, Key(kms, "specialize"));
        Assert.Null(Key(Generate(o => o.AutoProductKey = false, image: server), "specialize"));
        Assert.Null(Key(Generate(o => o.TargetDisk = new(), image: server), "specialize"));

        var media = new MediaOptions { SetupProductKey = PidKey.ToLowerInvariant() };
        Assert.Equal(PidKey, Key(Generate(media: media), "specialize"));
        Assert.Null(Key(Generate(o => o.TargetDisk = new(), media: media), "specialize"));
        Assert.Equal(string.Empty, Key(Generate(o => o.TargetDisk = new(), media: media), "windowsPE"));
        Assert.Equal("W269N-WFGWX-YVC9B-4J6C9-T83GX", Key(Generate(o => o.ProductKey = "W269N-WFGWX-YVC9B-4J6C9-T83GX", media: media), "specialize"));

        // Une clé qui n'est pas publiée rend le fichier sensible.
        Assert.False(Generate(media: media).ContainsSecrets);
        Assert.True(Generate(media: new MediaOptions { SetupProductKey = "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE" }).ContainsSecrets);
    }

    [Fact]
    public void Edition_ComesFromTheKeyOrFromTheMedia_AndTheQuestionIsAnnounced()
    {
        void NoEdition(UnattendOptions o) => o.EditionIndex = null;
        static string Detail(UnattendDocument document) => document.Issues.Single(i => i.Code == UnattendIssueCodes.DiskRuleScript).Detail!;
        const string Asked = "le poste demande laquelle";
        var config = new MediaOptions { EditionConfig = new EditionConfigOptions { EditionId = "Education" } };

        var key = Generate(o => (o.EditionIndex, o.ProductKey) = (null, "NPPR9-FWDCX-D2C8J-H872K-2YT43"), media: config);
        Assert.Contains("for %%K in (Enterprise) do", File(key, "install.cmd"), StringComparison.Ordinal);
        Assert.Contains("for %%K in (Education) do", File(Generate(NoEdition, media: config), "install.cmd"), StringComparison.Ordinal);
        Assert.DoesNotContain(Asked, Detail(key), StringComparison.Ordinal);
        Assert.DoesNotContain(Asked, Detail(Generate()), StringComparison.Ordinal);

        var none = Generate(NoEdition);
        Assert.DoesNotContain("ntl_match", File(none, "install.cmd"), StringComparison.Ordinal);
        Assert.Contains(Asked, Detail(none), StringComparison.Ordinal);
        Assert.Contains(Asked, Detail(Generate(o => (o.EditionIndex, o.EditionName) = (null, "Windows 11 Éducation"))), StringComparison.Ordinal);
        Assert.Contains(Asked, Detail(Generate(o => (o.EditionIndex, o.ProductKey) = (null, "AAAAA-BBBBB-CCCCC-DDDDD-EEEEE"))), StringComparison.Ordinal);
    }

    [Fact]
    public void WhatTheScriptCannotDo_IsSaid()
    {
        string[] Warnings(Action<UnattendOptions> configure) => [.. Generate(configure).Issues.Where(i => i.Severity == IssueSeverity.Warning).Select(i => i.Code).Where(c => c is UnattendIssueCodes.DiskRuleNeedsStorage or UnattendIssueCodes.DiskRuleIgnoresFragment)];
        Assert.Equal([UnattendIssueCodes.DiskRuleNeedsStorage], Warnings(o => o.TargetDisk = new() { Choice = TargetDiskChoice.NvmeThenSsd }));
        Assert.Equal([UnattendIssueCodes.DiskRuleNeedsStorage], Warnings(o => o.TargetDisk = new() { Choice = TargetDiskChoice.Only, SerialNumbers = ["S4EWNX0M123456"] }));
        Assert.Empty(Warnings(o => o.TargetDisk = new() { Choice = TargetDiskChoice.Only, KeepOtherPartitions = true }));

        void Compact(UnattendOptions o) => o.Fragments =
        [
            new UnattendFragment
            {
                Pass = UnattendPass.WindowsPE,
                Xml = "<component name=\"Microsoft-Windows-Setup\"><EnableNetwork>true</EnableNetwork><ImageInstall><OSImage><Compact>true</Compact></OSImage></ImageInstall><UserData><ProductKey><Key>X</Key></ProductKey></UserData></component>",
            },
        ];
        var issue = Generate(Compact).Issues.Single(i => i.Code == UnattendIssueCodes.DiskRuleIgnoresFragment);
        Assert.Equal(("Réglage avancé sans effet avec la règle du disque : ImageInstall, UserData.", "unattend.fragments[0].xml"), (issue.Message, issue.Path));
        Assert.Empty(Warnings(o =>
        {
            Compact(o);
            o.TargetDisk = new();
        }));
    }

    /// <summary>La dernière commande installe Windows et redémarre : celles d'un fragment passent avant.</summary>
    [Theory]
    [InlineData(" wcm:action=\"add\"")]
    [InlineData("")]
    public void CommandsOfAFragment_RunBeforeTheDisk(string action)
    {
        void Fragment(UnattendOptions o)
        {
            o.WinPECommands = [new UnattendCommand { CommandLine = "cmd.exe /c echo avant" }];
            o.Fragments =
            [
                new UnattendFragment
                {
                    Pass = UnattendPass.WindowsPE,
                    Xml = "<component name=\"Microsoft-Windows-Setup\"><RunSynchronous><RunSynchronousCommand" + action + "><Order>1</Order><Path>cmd.exe /c echo fragment</Path></RunSynchronousCommand></RunSynchronous></component>",
                },
            ];
        }

        var document = Generate(Fragment);
        var commands = XDocument.Parse(document.Text).Root!.Elements(Ns + "settings").Single(s => s.Attribute("pass")!.Value == "windowsPE").Descendants(Ns + "RunSynchronousCommand")
            .OrderBy(c => (int)c.Element(Ns + "Order")!).ToList();
        Assert.Equal(Enumerable.Range(1, commands.Count), commands.Select(c => (int)c.Element(Ns + "Order")!));
        var paths = commands.Select(c => c.Element(Ns + "Path")!.Value).ToList();
        Assert.Equal(SetupDiskScript.Commands.Select(c => c.CommandLine), paths.TakeLast(SetupDiskScript.Commands.Count));
        Assert.Contains("cmd.exe /c echo fragment", paths.SkipLast(SetupDiskScript.Commands.Count));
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
            ["dism /Get-ImageInfo", "wpeutil UpdateBootInfo", "reg query", "disks", "diskpart /s", "dism /Apply-Image", "apply /Index:3", "bcdboot", "bcdedit /set", "wpeutil reboot"],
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

    /// <summary>L'édition de la clé est cherchée dans l'image ; aucune ou plusieurs : elle est demandée, et rien n'est effacé sans réponse.</summary>
    [CmdFact]
    public void TheEditionOfTheKey_IsFoundInTheImage()
    {
        if (WindowsPrograms.Cscript is null)
        {
            return;
        }

        var found = Run(disk: 10, firmware: "0x2", editions: ["Core", "Professional", "Enterprise"]);
        Assert.Contains("Edition Enterprise : 1 dans l'image", found.Log, StringComparison.Ordinal);
        Assert.Contains("apply /Index:3", found.Calls);
        foreach (var editions in new string[][] { ["Core", "Professional"], ["Enterprise", "Enterprise"] })
        {
            var asked = Run(disk: 10, firmware: "0x2", editions: editions);
            Assert.Contains("Edition absente de l'image ou non choisie", asked.Log, StringComparison.Ordinal);
            Assert.DoesNotContain(asked.Calls, c => c.StartsWith("diskpart", StringComparison.Ordinal));
        }
    }

    /// <summary>robocopy arrêté net par Windows rend un nombre négatif : une seule ligne par dossier le dit.</summary>
    [CmdFact]
    public void ACrashOfTheCopy_IsInTheLog()
    {
        if (WindowsPrograms.Cscript is null)
        {
            return;
        }

        var crashed = Run(disk: 10, firmware: "0x2", extras: -1073741819);

        Assert.Equal(2, Regex.Count(crashed.Log, "AVERTISSEMENT : des fichiers de sources"));
        Assert.Contains("Installation terminee", crashed.Log, StringComparison.Ordinal);
    }

    [CmdFact]
    public void DriversAndFilesNotCopied_AreInTheLog()
    {
        if (WindowsPrograms.Cscript is null)
        {
            return;
        }

        var copied = Run(disk: 10, firmware: "0x2", extras: 1);
        Assert.Contains("robocopy", string.Join('\n', copied.Calls), StringComparison.Ordinal);
        Assert.DoesNotContain("AVERTISSEMENT : des", copied.Log, StringComparison.Ordinal);
        var failed = Run(disk: 10, firmware: "0x2", extras: 8);
        Assert.Contains("AVERTISSEMENT : des pilotes n'ont pas pu etre ajoutes", failed.Log, StringComparison.Ordinal);
        Assert.Contains("AVERTISSEMENT : des fichiers de sources\\$OEM$\\$$ n'ont pas ete copies", failed.Log, StringComparison.Ordinal);
        Assert.Contains("AVERTISSEMENT : des fichiers de sources\\$OEM$\\$1 n'ont pas ete copies", failed.Log, StringComparison.Ordinal);
        Assert.Contains("Installation terminee", failed.Log, StringComparison.Ordinal);
    }

    /// <param name="disk">Résultat du choix du disque.</param>
    /// <param name="firmware">Mode de démarrage.</param>
    /// <param name="failing">Programme en échec.</param>
    /// <param name="editions">Éditions de l'image, dont la clé d'une édition Entreprise choisit l'une.</param>
    /// <param name="extras">Le support a des pilotes et un dossier <c>$OEM$</c>, que robocopy copie avec ce code ; 8 = pilotes refusés aussi.</param>
    private static (List<string> Calls, string Log, bool HasAnswerFile) Run(int disk, string firmware, string? failing = null, string[]? editions = null, int extras = 0)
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
                    text = Regex.Replace(text, @"(?m)(^|\\"" |\) do |\('|SWM )" + program + " (?=[/A-Za-z\"-])", "$1cmd /d /c " + native.Replace("$", "$$", StringComparison.Ordinal) + "\\mock.cmd " + program + " ");
                }

                return text.Replace("\npause", "\nrem", StringComparison.Ordinal)
                    .Replace("\"%~d1\"", "\"" + native + "\\media\"", StringComparison.Ordinal)
                    .Replace("X:\\", native + "\\", StringComparison.Ordinal)
                    .Replace("set /p ", "<nul set /p ", StringComparison.Ordinal)
                    .Replace("W:\\", native + "\\W\\", StringComparison.Ordinal);
            }

            foreach (var name in extras == 0 ? [] : new[] { "media/$WinPEDriver$", "media/sources/$OEM$/$$", "media/sources/$OEM$/$1" })
            {
                Directory.CreateDirectory(Path.Combine(folder, name));
            }

            for (var i = 0; i < (editions?.Length ?? 0); i++)
            {
                System.IO.File.AppendAllText(Path.Combine(folder, "editions.txt"), $"Index : {i + 1}\r\nName : Windows\r\n\r\n");
                System.IO.File.WriteAllText(Path.Combine(folder, $"edition-{i + 1}.txt"), $"Index : {i + 1}\r\nName : Windows\r\nEdition : {editions![i]}\r\nInstallation : Client\r\n");
            }

            var document = Generate(o =>
            {
                o.TargetDisk = new() { Choice = TargetDiskChoice.Largest };
                o.EditionIndex = editions is null ? 3 : null;
                o.ProductKey = editions is null ? null : "NPPR9-FWDCX-D2C8J-H872K-2YT43";
            });
            var text = Mocked(document.Text);
            foreach (var line in text.Split("\r\n").Where(l => !l.Contains("mock.cmd", StringComparison.Ordinal)))
            {
                Assert.DoesNotMatch(@"(?i)(^|\) do |\('| )(dism|diskpart|bcdboot|bcdedit|wpeutil|drvload) [/A-Za-z]", line);
            }

            System.IO.File.WriteAllText(Path.Combine(folder, "Windows/Panther/unattend.xml"), text, Encoding.ASCII);
            System.IO.File.WriteAllText(
                Path.Combine(folder, "mock.cmd"),
                "@echo off\r\n>>" + native + "\\calls.log echo %1 %2\r\nif \"%1\"==\"disks\" goto disks\r\n"
                + "if \"%1 %2\"==\"dism /English\" goto info\r\nif \"%1 %2\"==\"dism /Apply-Image\" (echo apply %4>>" + native + "\\calls.log)\r\n"
                + "if \"%1\"==\"robocopy\" exit /b " + extras + "\r\nif \"%1 " + extras + "\"==\"dism 8\" if \"%3\"==\"/Add-Driver\" exit /b 5\r\nif \"%1\"==\"reg\" echo     PEFirmwareType    REG_DWORD    " + firmware + "\r\nif \"%1\"==\"" + (failing ?? "-") + "\" exit /b 5\r\nexit /b 0\r\n"
                + ":disks\r\necho INVENTAIRE\r\n>" + native + "\\NTLike\\disk.txt echo DISK=4\r\n>" + native + "\\NTLike\\partition.txt echo select disk 4\r\nexit /b " + disk + "\r\n"
                + ":info\r\nset NTL_I=%~5\r\nif \"%NTL_I%\"==\"\" type " + native + "\\editions.txt\r\nif not \"%NTL_I%\"==\"\" type " + native + "\\edition-%NTL_I:~7%.txt\r\nexit /b 0\r\n");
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
