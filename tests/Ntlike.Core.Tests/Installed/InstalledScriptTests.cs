using System.Text.Json.Nodes;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.Serialization;
using Ntlike.Core.Tests.Dism.Planning;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Media.Usb;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Installed;

/// <summary>Script d'un preset sur un ordinateur simulé : comparaison, correction, puis comparaison à nouveau.</summary>
public sealed class InstalledScriptTests
{
    private static JsonObject App(string name, string kind = "Store", string folder = "") => new() { ["name"] = name, ["kind"] = kind, ["folder"] = folder };

    private static JsonObject State(string key, string name, string state) => new() { [key] = name, ["State"] = state };

    /// <summary>Un poste qui diffère du preset sur chaque section, et le preset.</summary>
    private static Preset Fill(InstalledSandbox pc)
    {
        pc.Add("provisioned", "Clipchamp.Clipchamp_4.0_neutral_~_yxz26nhyzhsrt");
        pc.Add("installed", App("Clipchamp.Clipchamp_4.0_x64__yxz26nhyzhsrt"));
        pc.Add("installed", App("Microsoft.WindowsCalculator_11_x64__8wekyb3d8bbwe"));
        pc.Add("capabilities", State("Name", "App.StepsRecorder~~~~0.0.1.0", "Installed"));
        pc.Add("capabilities", State("Name", "OpenSSH.Server~~~~0.0.1.0", "NotPresent"));
        pc.Add("features", State("FeatureName", "SMB1Protocol", "Enabled"));
        pc.Add("features", State("FeatureName", "TelnetClient", "Disabled"));
        const string packages = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages\";
        pc.Number(packages + "Microsoft-Windows-Kernel-LA57-FoD-Package~31bf3856ad364e35~amd64~~10.0.1", "CurrentState", 112);
        pc.Number(packages + "Microsoft-Windows-Autre-Package~31bf3856ad364e35~amd64~~10.0.1", "CurrentState", 112);
        pc.Number(@"SYSTEM\ControlSet001\Services\DiagTrack", "Start", 2);
        pc.Number(@"SYSTEM\ControlSet001\Services\DiagTrack", "Type", 16);
        pc.Number(@"SYSTEM\CurrentControlSet\Services\Spooler", "Start", 2);
        pc.CreateFile(@"Windows\SystemApps\ParentalControls_cw5n1h2txyewy\a.exe");
        pc.CreateFile(@"Program Files\Jeu\jeu.exe");
        pc.Number(@"SOFTWARE\Policies\Essai", "A", 0);
        return new Preset
        {
            Name = "Poste",
            Components = new ComponentOptions
            {
                RemoveAppx = ["Clipchamp.Clipchamp"],
                RemoveCapabilities = ["App.StepsRecorder*"],
                DisableFeatures = ["SMB1Protocol"],
                RemovePackages = ["Microsoft-Windows-Kernel-LA57-FoD*"],
                RemovePaths = [@"Program Files\Jeu"],
            },
            Features = new FeatureOptions { AddCapabilities = ["OpenSSH.Server~~~~0.0.1.0"], EnableFeatures = ["TelnetClient"] },
            Services = new ServiceOptions { Remove = ["DiagTrack"], Changes = [new ServiceChange { Name = "Spooler", StartMode = ServiceStartMode.Disabled }] },
            Registry = new RegistryOptions
            {
                Operations =
                [
                    new RegistryOperation { Key = @"HKLM\SOFTWARE\Policies\Essai", Name = "A", Type = RegistryValueType.DWord, Data = "1" },
                    new RegistryOperation { Key = @"HKLM\SOFTWARE\Policies\Essai", Name = "Liste", Type = RegistryValueType.MultiString, Data = "a\nb" },
                ],
            },
        };
    }

    /// <summary>Les capacités viennent des sources du preset : dossier des paquets d'un ISO monté, puis dossier choisi pour elles.</summary>
    [UnixPowerShellFact]
    public void Capabilities_ComeFromTheSourcesOfThePreset()
    {
        const string cab = "OpenSSH-Server-Package~31bf3856ad364e35~amd64~~.cab";
        using var pc = new InstalledSandbox();
        pc.Add("capabilities", State("Name", "OpenSSH.Server~~~~0.0.1.0", "NotPresent"));
        var iso = pc.CreateSource("langues.iso", @"LanguagesAndOptionalFeatures\" + cab, @"Autre\lisezmoi.txt");
        var folder = pc.CreateSource("dossier", cab);
        var preset = new Preset { Name = "Poste", Features = new FeatureOptions { AddCapabilities = ["OpenSSH.Server~~~~0.0.1.0"], CapabilitySource = folder } };
        preset.Languages.Sources = [iso, pc.Mount + "-absente"];

        var run = pc.Run(preset, "Apply");

        Assert.Contains("ajoute OpenSSH.Server~~~~0.0.1.0 /langues.iso.contenu/LanguagesAndOptionalFeatures|/dossier /LimitAccess", pc.Calls, StringComparison.Ordinal);
        Assert.Contains("démonte langues.iso", pc.Calls, StringComparison.Ordinal);
        Assert.Contains("source introuvable", run.Output + run.Error, StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void Capabilities_WithoutASource_ComeFromWindowsUpdate()
    {
        using var pc = new InstalledSandbox();
        pc.Add("capabilities", State("Name", "OpenSSH.Server~~~~0.0.1.0", "NotPresent"));

        pc.Run(new Preset { Name = "Poste", Features = new FeatureOptions { AddCapabilities = ["OpenSSH.Server~~~~0.0.1.0"] } }, "Apply");

        Assert.Contains("ajoute OpenSSH.Server~~~~0.0.1.0 \n", pc.Calls, StringComparison.Ordinal);
    }

    /// <summary>Depuis Windows 11 26H1, .NET Framework 3.5 est un programme : le script le reconnaît, et n'essaie pas de l'activer.</summary>
    [UnixPowerShellFact]
    public void NetFx3_IsRecognizedWhenItIsNoLongerAFeature()
    {
        using var pc = new InstalledSandbox();
        var preset = new Preset { Name = "Poste", Features = new FeatureOptions { EnableFeatures = ["NetFx3"] } };

        Assert.Single(pc.Compare(preset).Differences);
        var run = pc.Run(preset, "Apply");
        Assert.DoesNotContain("inconnue", run.Output + run.Error, StringComparison.Ordinal);
        Assert.Contains("programme d'installation reste à lancer", run.Output, StringComparison.Ordinal);

        pc.Number(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v3.5", "Install", 1);
        Assert.Empty(pc.Compare(preset).Differences);
    }

    [UnixPowerShellFact]
    public void Check_FindsEverySection_AndChangesNothing()
    {
        using var pc = new InstalledSandbox();
        var preset = Fill(pc);
        var before = pc.State.ToJsonString();

        var result = pc.Compare(preset);

        Assert.Empty(result.Notes);
        Assert.False(result.Incomplete);
        Assert.Equal("PC-12", result.Computer.Name);
        Assert.Equal("26200.6584", result.Computer.Version);
        Assert.Equal(
            [
                "present Clipchamp.Clipchamp",
                "present App.StepsRecorder~~~~0.0.1.0",
                "missing OpenSSH.Server~~~~0.0.1.0",
                "different SMB1Protocol",
                "different TelnetClient",
                "present Microsoft-Windows-Kernel-LA57-FoD-Package~31bf3856ad364e35~amd64~~10.0.1",
                "present Program Files\\Jeu",
                "present DiagTrack",
                "different Spooler",
                @"different HKLM\SOFTWARE\Policies\Essai : A",
                @"different HKLM\SOFTWARE\Policies\Essai : Liste",
            ],
            result.Differences.Select(d => $"{d.Kind.ToString().ToLowerInvariant()} {d.Name.Replace('/', '\\')}"));
        Assert.Equal("automatique au lieu de désactivé", result.Differences.Single(d => d.Name == "Spooler").State);
        Assert.Equal("désactivée au lieu d'activée", result.Differences.Single(d => d.Name == "TelnetClient").State);
        Assert.Equal("11 différences", result.Verdict);
        Assert.Equal(string.Empty, pc.Calls);
        Assert.Equal(JsonNode.Parse(before)!.ToJsonString(), pc.State.ToJsonString());
        Assert.True(pc.Exists(@"Program Files\Jeu\jeu.exe"));
    }

    /// <summary>DISM refuse la liste des applications sur Server Core, celle des capacités avant Windows 10 : elles y sont vides, et tout le reste est comparé.</summary>
    [UnixPowerShellTheory]
    [InlineData("Server Core", "20348", new[] { "apps" }, false)]
    [InlineData("Server Core", "9600", new[] { "apps", "capabilities" }, false)]
    [InlineData("Server", "9600", new[] { "capabilities" }, false)]
    [InlineData("Client", "26200", new[] { "apps" }, true)]
    [InlineData("Server", "26100", new[] { "capabilities" }, true)]
    public void AListThatThisWindowsDoesNotHave_IsEmpty(string installation, string build, string[] lists, bool incomplete)
    {
        using var pc = new InstalledSandbox();
        var preset = Fill(pc);
        pc.Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallationType", installation);
        pc.Text(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", build);
        foreach (var list in lists)
        {
            pc.Add("lists", list);
        }

        preset.Components.RemovePaths.Add(@"Windows\SystemApps\ParentalControls_cw5n1h2txyewy");

        var result = pc.Compare(preset);

        var found = result.Differences.Select(d => d.Name.Replace('/', '\\')).ToList();
        Assert.Equal(incomplete, result.Incomplete);
        Assert.Equal(!lists.Contains("apps"), found.Contains("Clipchamp.Clipchamp"));
        Assert.Equal(!lists.Contains("capabilities"), found.Contains("App.StepsRecorder~~~~0.0.1.0"));
        Assert.Contains("SMB1Protocol", found);
        Assert.Contains(@"Program Files\Jeu", found);
        if (!incomplete)
        {
            Assert.Empty(result.Notes);
            Assert.Contains("OpenSSH.Server~~~~0.0.1.0", found);
        }
    }

    [UnixPowerShellFact]
    public void Apply_MakesTheComputerCompliant_ThenHasNothingToDo()
    {
        using var pc = new InstalledSandbox();
        var preset = Fill(pc);

        var run = pc.Run(preset, "Apply", "-Report -Computer PC-12");

        // Une fonctionnalité désactivée et un service retiré demandent un redémarrage.
        Assert.True(run.ExitCode == InstalledSandbox.Restart, run.Output + run.Error);
        var report = InstalledSandbox.ReportOf(run);
        Assert.DoesNotContain(report, e => e.Status == ReportStatus.Refused);
        Assert.Contains(report, e => e.Status == ReportStatus.Removed && e.Name == "DiagTrack");
        Assert.Contains(report, e => e.Status == ReportStatus.Added && e.Name.StartsWith("OpenSSH", StringComparison.Ordinal));
        Assert.Contains("arrête DiagTrack\nsc delete DiagTrack\n", pc.Calls, StringComparison.Ordinal);
        Assert.Contains("sc config Spooler start= disabled\narrête Spooler\n", pc.Calls, StringComparison.Ordinal);
        Assert.False(pc.Exists(@"Program Files\Jeu"));
        Assert.Contains("SOFTWARE\\Policies\\Essai\tListe\tm\ta\\nb", pc.Registry);
        Assert.Contains(pc.Registry, l => l.Contains("Microsoft-Windows-Autre-Package", StringComparison.Ordinal) && l.EndsWith("112", StringComparison.Ordinal));
        Assert.Contains("Microsoft.WindowsCalculator", pc.State["installed"]!.ToJsonString(), StringComparison.Ordinal);

        Assert.True(pc.Compare(preset).IsCompliant);
        var again = pc.Run(preset, "Apply", "-Report");
        Assert.Equal(0, again.ExitCode);
        Assert.Empty(InstalledSandbox.ReportOf(again));
        Assert.Contains("Déjà conforme.", again.Output, StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void Apply_RefusesAnotherComputer()
    {
        using var pc = new InstalledSandbox();
        var run = pc.Run(Fill(pc), "Apply", "-Computer AUTRE");

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("Cet ordinateur est PC-12, pas AUTRE.", run.Error, StringComparison.Ordinal);
        Assert.Equal(string.Empty, pc.Calls);
    }

    [UnixPowerShellFact]
    public void Apply_RefusalOfWindows_IsReported_AndTheRestIsDone()
    {
        using var pc = new InstalledSandbox();
        var preset = Fill(pc);
        pc.Add("refused", "Clipchamp.Clipchamp_4.0_x64__yxz26nhyzhsrt");

        var run = pc.Run(preset, "Apply");

        Assert.Equal(7, run.ExitCode);
        Assert.Contains("0x80073CFA", run.Output, StringComparison.Ordinal);
        Assert.Contains("DiagTrack", pc.Log, StringComparison.Ordinal);
        Assert.Equal(["Clipchamp.Clipchamp"], pc.Compare(preset).Differences.Select(d => d.Name));
    }

    [UnixPowerShellFact]
    public void Apply_OneSection_LeavesTheOthers()
    {
        using var pc = new InstalledSandbox();
        var preset = Fill(pc);

        var run = pc.Run(preset, "Apply", "-Section registry -Report");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(2, InstalledSandbox.ReportOf(run).Count);
        Assert.Equal(9, pc.Compare(preset).Differences.Count);
    }

    [UnixPowerShellFact]
    public void Keep_RemovesAgainOnlyWhatThePresetRemoves()
    {
        using var pc = new InstalledSandbox();
        var preset = Fill(pc);
        pc.Run(preset, "Apply", "-Report");
        Assert.Equal(0, pc.Run(preset, "Register").ExitCode);
        Assert.Contains("26200.6584", pc.KeepState, StringComparison.Ordinal);

        // Sans mise à jour, la tâche laisse ce qu'une personne a réinstallé.
        pc.Add("installed", App("Clipchamp.Clipchamp_4.0_x64__yxz26nhyzhsrt"));
        var idle = pc.Run(preset, "Again", "-IfUpdated");
        Assert.Equal(0, idle.ExitCode);
        Assert.Contains("Windows n'a pas été mis à jour.", idle.Output, StringComparison.Ordinal);
        Assert.Contains("Clipchamp", pc.State["installed"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("-Action Again -IfUpdated'", InstalledScript.Generate(preset), StringComparison.Ordinal);

        // Mise à jour : une application et un dossier reviennent, la version change ; un réglage aussi, qui n'est pas un retrait.
        pc.Add("provisioned", "Clipchamp.Clipchamp_5.0_neutral_~_yxz26nhyzhsrt");
        pc.CreateFile(@"Program Files\Jeu\jeu.exe");
        pc.Number(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", 7000);
        pc.Number(@"SOFTWARE\Policies\Essai", "A", 0);
        var run = pc.Run(preset, "Again", "-IfUpdated");

        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Contains("Windows est passé de 26200.6584 à 26200.7000.", run.Output, StringComparison.Ordinal);
        Assert.Contains("26200.7000", pc.KeepState, StringComparison.Ordinal);
        Assert.False(pc.Exists(@"Program Files\Jeu"));
        Assert.Equal([@"HKLM\SOFTWARE\Policies\Essai : A"], pc.Compare(preset).Differences.Select(d => d.Name));

        Assert.Contains("Rien n'est revenu.", pc.Run(preset, "Again").Output, StringComparison.Ordinal);
        Assert.Equal(0, pc.Run(preset, "Unregister").ExitCode);
        Assert.False(pc.KeepExists);
        Assert.EndsWith("retire la tâche\n", pc.Calls, StringComparison.Ordinal);
    }

    /// <summary>La tâche ne refait que les retraits : ce que le preset ajoute ou règle, et qu'une personne a défait, n'est pas remis.</summary>
    [UnixPowerShellFact]
    public void Keep_NeitherAddsNorSetsAnythingAgain()
    {
        using var pc = new InstalledSandbox();
        var preset = Fill(pc);
        pc.Run(preset, "Apply");
        Assert.Equal(0, pc.Run(preset, "Register").ExitCode);

        var server = pc.State["capabilities"]!.AsArray().Single(c => c!["Name"]!.GetValue<string>().StartsWith("OpenSSH", StringComparison.Ordinal))!;
        var telnet = pc.State["features"]!.AsArray().Single(f => f!["FeatureName"]!.GetValue<string>() == "TelnetClient")!;
        Assert.Equal(("Installed", "Enabled"), (server["State"]!.GetValue<string>(), telnet["State"]!.GetValue<string>()));
        (server["State"], telnet["State"]) = ("NotPresent", "Disabled");
        pc.Number(@"SYSTEM\CurrentControlSet\Services\Spooler", "Start", 2);
        pc.Number(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", 7000);
        var run = pc.Run(preset, "Again", "-IfUpdated");

        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Contains("à 26200.7000.", run.Output, StringComparison.Ordinal);
        Assert.Equal(["OpenSSH.Server", "Spooler", "TelnetClient"], pc.Compare(preset).Differences.Select(d => d.Name.Split('~')[0]).Order(StringComparer.Ordinal));
    }

    /// <summary>Une tâche à activer échappe à la désactivation, sans être activée de nouveau ; Sysmon n'est pas démarré.</summary>
    [UnixPowerShellFact]
    public void Keep_NeitherStartsSysmonNorEnablesTasks()
    {
        using var pc = new InstalledSandbox();
        pc.Add("features", new JsonObject { ["FeatureName"] = "Sysmon", ["State"] = "Enabled" });
        pc.Key(@"SYSTEM\ControlSet001\Services\Spooler");
        pc.Add("tasks", new JsonObject { ["Path"] = @"\Dossier\Autre", ["Enabled"] = true });
        pc.Add("tasks", new JsonObject { ["Path"] = @"\Dossier\Voulue", ["Enabled"] = false });
        var preset = new Preset
        {
            Name = "Poste",
            Components = new ComponentOptions { EnableTasks = [@"\Dossier\Voulue"], DisableTasks = [@"\Dossier\*"] },
            Features = new FeatureOptions { EnableFeatures = ["Sysmon"], StartSysmon = true },
        };
        Assert.Equal(0, pc.Run(preset, "Register").ExitCode);

        var run = pc.Run(preset, "Again");

        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Contains(@"Modifié : \Dossier\Autre", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Sysmon", run.Output + pc.Calls, StringComparison.Ordinal);
        Assert.Equal(["Surveillance de Sysmon", @"\Dossier\Voulue"], pc.Compare(preset).Differences.Select(d => d.Name).Order(StringComparer.Ordinal));
    }

    [UnixPowerShellFact]
    public void Keep_TriesAgainAfterAFailure_EvenWithoutAnUpdate()
    {
        using var pc = new InstalledSandbox();
        var preset = Fill(pc);
        pc.Run(preset, "Register");
        pc.Add("refused", "Clipchamp.Clipchamp_4.0_x64__yxz26nhyzhsrt");

        Assert.Equal(7, pc.Run(preset, "Again").ExitCode);
        Assert.Contains("\"failed\":1", pc.KeepState, StringComparison.Ordinal);

        pc.State["refused"] = new JsonArray();
        Assert.Contains("Retiré : Clipchamp.Clipchamp", pc.Run(preset, "Again", "-IfUpdated").Output, StringComparison.Ordinal);
        Assert.Contains("\"failed\":0", pc.KeepState, StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void Apply_SaysWhatThisScriptDoesNotInstall()
    {
        using var pc = new InstalledSandbox();
        var preset = new Preset
        {
            Name = "Poste",
            Features = new FeatureOptions { AddAppx = [new AppxProvisioning { PackagePath = @"D:\Apps\Outil_1.0_x64__abc.msix" }] },
            Updates = new UpdateOptions { Packages = [new UpdatePackage { Path = @"D:\MAJ\windows11.0-kb5079999-x64.msu", Kind = UpdateKind.Cumulative }], Online = new OnlineUpdateOptions { Enabled = true } },
            Settings = new SystemSettingsOptions { Oem = new OemInformation { LogoPath = @"D:\logo.bmp" } },
            PostSetup = new PostSetupOptions { Software = [new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Msi, Source = @"\\srv\7z.msi", Detection = new SoftwareDetection { Kind = DetectionKind.Msi, ProductCode = "{1}" } }] },
        };

        var run = pc.Run(preset, "Apply");

        Assert.True(run.ExitCode == 10, run.Output + run.Error);
        Assert.Matches("Non fait par ce script : Logo OEM, Outil, 7-Zip, .*KB5079999.*\\.", run.Output);
        Assert.Contains("Mises à jour du catalogue non vérifiées.", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Déjà conforme", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(pc.Registry, l => l.Contains("oemlogo", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Logo OEM", pc.Compare(preset).Differences.Select(d => d.Name));

        // Une section seule ne parle que d'elle.
        Assert.DoesNotContain("Non fait", pc.Run(preset, "Apply", "-Section registry").Output, StringComparison.Ordinal);
        pc.CreateFile(@"Windows\System32\oemlogo.bmp");
        pc.Run(preset, "Apply", "-Section registry");
        Assert.Contains(pc.Registry, l => l.Contains("oemlogo", StringComparison.OrdinalIgnoreCase));
    }

    [UnixPowerShellFact]
    public void Check_WithAnUnreadableSection_IsIncomplete_NotCompliant()
    {
        using var pc = new InstalledSandbox();
        pc.CreateFile(@"Users\Default\NTUSER.DAT");
        pc.Add("locked", @"HKLM\NTLIKE_INSTALLED_COPY");
        pc.Add("locked", @"HKLM\NTLIKE_INSTALLED_USER");
        var preset = Personal(@"HKCU\Software\Essai");

        var result = pc.Compare(preset);
        Assert.True(result.Incomplete);
        Assert.False(result.IsCompliant);
        Assert.Equal("Lecture incomplète", result.Verdict);
        var check = pc.Run(preset);
        Assert.Equal(10, check.ExitCode);
        Assert.Contains("PC-12 : lecture incomplète, conformité à Poste inconnue.", check.Output, StringComparison.Ordinal);

        // Une correction qui n'a rien pu écrire n'est pas « déjà conforme ».
        var apply = pc.Run(preset, "Apply");
        Assert.Equal(7, apply.ExitCode);
        Assert.Contains("Réglages des nouveaux comptes : fichier verrouillé", apply.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Déjà conforme", apply.Output, StringComparison.Ordinal);
        Assert.Contains(InstalledSandbox.ReportOf(pc.Run(preset, "Apply", "-Report")), e => e.Status == ReportStatus.Refused);
    }

    [UnixPowerShellFact]
    public void Hives_LeftByAnInterruptedRun_AreUnloadedFirst()
    {
        using var pc = new InstalledSandbox();
        pc.CreateFile(@"Users\Default\NTUSER.DAT");
        pc.Key(@"NTLIKE_INSTALLED_USER\Software");

        var run = pc.Run(Personal(@"HKCU\Software\Essai"), "Apply");

        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.StartsWith("reg.exe unload HKLM\\NTLIKE_INSTALLED_USER\nreg.exe load HKLM\\NTLIKE_INSTALLED_USER", pc.Calls, StringComparison.Ordinal);
    }

    private static Preset Personal(string key) => new()
    {
        Name = "Poste",
        Registry = new RegistryOptions { Operations = [new RegistryOperation { Key = key, Name = "B", Type = RegistryValueType.String, Data = "oui" }] },
    };

    [UnixPowerShellFact]
    public void ClassesOfAccounts_AreWrittenInTheirOwnHive_AndByNewAccountsThemselves()
    {
        using var pc = new InstalledSandbox();
        pc.CreateFile(@"Users\Default\NTUSER.DAT");
        const string profiles = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\";
        pc.Text(profiles + "S-1-5-21-1-2-3-1001", "ProfileImagePath", @"C:\Users\alice");
        pc.Key(@"HKU\S-1-5-21-1-2-3-1001\Software");
        var closed = Path.Combine(pc.Mount, "Users", "bob");
        pc.Text(profiles + "S-1-5-21-1-2-3-1002", "ProfileImagePath", closed);
        pc.CreateFile(@"Users\bob\NTUSER.DAT");
        pc.CreateFile(@"Users\bob\AppData\Local\Microsoft\Windows\UsrClass.dat");
        var preset = Personal(@"HKCU\Software\Classes\.essai");

        Assert.Equal([@"HKCU\Software\Classes (Nouveaux comptes)"], pc.Compare(preset).Differences.Select(d => d.Name));
        var run = pc.Run(preset, "Apply", "-Users");

        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Contains("HKU\\S-1-5-21-1-2-3-1001_Classes\\.essai\tB\ts\toui", pc.Registry);
        Assert.Contains("NTLIKE_USER_1002_Classes\\.essai\tB\ts\toui", pc.Registry);
        Assert.Contains("reg.exe unload HKLM\\NTLIKE_USER_1002_Classes", pc.Calls, StringComparison.Ordinal);
        Assert.Contains(pc.Registry, l => l.StartsWith("NTLIKE_INSTALLED_USER\\Software\\Microsoft\\Windows\\CurrentVersion\\RunOnce\tNTLikeClasses\tx\t", StringComparison.Ordinal));
        Assert.Contains(@"Software\Classes\.essai", File.ReadAllText(Path.Combine(pc.Mount, "Windows", "Setup", "NTLike", "Classes.ps1")), StringComparison.Ordinal);
        Assert.True(pc.Compare(preset).IsCompliant);
    }

    [UnixPowerShellFact]
    public void ClassesOfNewAccounts_AreAlreadyDoneByTheImage()
    {
        using var pc = new InstalledSandbox();
        pc.CreateFile(@"Users\Default\NTUSER.DAT");
        File.WriteAllText(pc.CreateFile(@"Windows\Setup\NTLike\Scripts\UserFirstLogon.ps1"), @"$k = 'Software\Classes\.essai'");

        Assert.True(pc.Compare(Personal(@"HKCU\Software\Classes\.essai")).IsCompliant);
        Assert.False(pc.Compare(Personal(@"HKCU\Software\Classes\.autre")).IsCompliant);
    }

    [UnixPowerShellFact]
    public void ASecretThatChanged_IsWritten_AndNeverShown()
    {
        using var pc = new InstalledSandbox();
        pc.Text(@"SOFTWARE\Essai", "Jeton", "ancien");
        var preset = new Preset
        {
            Name = "Poste",
            Registry = new RegistryOptions { Operations = [new RegistryOperation { Key = @"HKLM\SOFTWARE\Essai", Name = "Jeton", Type = RegistryValueType.String, Data = "MotDePasse!42", Sensitive = true }] },
        };

        var check = pc.Compare(preset);
        Assert.True(check.IsCompliant);
        Assert.Equal([@"Valeur secrète non vérifiée : HKLM\SOFTWARE\Essai : Jeton"], check.Notes);

        PowerShellRun Apply()
        {
            var secrets = pc.Write("valeurs.secrets", $"v0={Convert.ToHexStringLower(System.Text.Encoding.Unicode.GetBytes("MotDePasse!42\0"))}\r\n");
            return pc.Run(preset, "Apply", $"-Section registry -Report -SecretFile '{secrets}'");
        }

        var run = Apply();
        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Contains("SOFTWARE\\Essai\tJeton\ts\tMotDePasse!42", pc.Registry);
        Assert.Single(InstalledSandbox.ReportOf(run));
        Assert.DoesNotContain("MotDePasse", run.Output + run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("ancien", run.Output + run.Error, StringComparison.Ordinal);
        Assert.Empty(InstalledSandbox.ReportOf(Apply()));
    }

    [UnixPowerShellFact]
    public void AValueOfAnotherType_IsADifference_AndIsFixed()
    {
        using var pc = new InstalledSandbox();
        pc.Text(@"SOFTWARE\Essai", "A", "1");
        var preset = new Preset
        {
            Name = "Poste",
            Registry = new RegistryOptions { Operations = [new RegistryOperation { Key = @"HKLM\SOFTWARE\Essai", Name = "A", Type = RegistryValueType.DWord, Data = "1" }] },
        };

        Assert.Equal("1 (REG_SZ)", Assert.Single(pc.Compare(preset).Differences).Actual);
        Assert.Equal(0, pc.Run(preset, "Apply").ExitCode);
        Assert.Contains("SOFTWARE\\Essai\tA\td\t1", pc.Registry);
        Assert.True(pc.Compare(preset).IsCompliant);
    }

    [UnixPowerShellFact]
    public void AWriteThatWindowsIgnores_IsNotAnnouncedAsDone()
    {
        using var pc = new InstalledSandbox();
        pc.Number(@"SOFTWARE\Essai", "A", 0);
        pc.Text(@"SOFTWARE\Essai", "MUET", "");
        var preset = new Preset
        {
            Name = "Poste",
            Registry = new RegistryOptions { Operations = [new RegistryOperation { Key = @"HKLM\SOFTWARE\Essai", Name = "A", Type = RegistryValueType.DWord, Data = "1" }] },
        };

        var run = pc.Run(preset, "Apply");

        Assert.Equal(7, run.ExitCode);
        Assert.Contains("écriture refusée par Windows", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Modifié", run.Output, StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void PersonalSettings_ReachNewAccounts_AndExistingOnesOnRequest()
    {
        using var pc = new InstalledSandbox();
        pc.CreateFile(@"Users\Default\NTUSER.DAT");
        const string profiles = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\";
        pc.Text(profiles + "S-1-5-21-1-2-3-1001", "ProfileImagePath", @"C:\Users\alice");
        pc.Key(@"HKU\S-1-5-21-1-2-3-1001\Software");
        var preset = new Preset
        {
            Name = "Poste",
            Registry = new RegistryOptions { Operations = [new RegistryOperation { Key = @"HKCU\Software\Essai", Name = "B", Type = RegistryValueType.String, Data = "oui" }] },
        };

        Assert.Equal([@"HKCU\Software\Essai : B (Nouveaux comptes)"], pc.Compare(preset).Differences.Select(d => d.Name));
        Assert.Equal([@"HKCU\Software\Essai : B (Nouveaux comptes)", @"HKCU\Software\Essai : B (alice)"], pc.Compare(preset, "-Users").Differences.Select(d => d.Name));

        var run = pc.Run(preset, "Apply", "-Users -Report");
        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.Contains("HKU\\S-1-5-21-1-2-3-1001\\Software\\Essai\tB\ts\toui", pc.Registry);
        Assert.Contains("reg.exe unload HKLM\\NTLIKE_INSTALLED_USER", pc.Calls, StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void Software_UsesItsDetection_AndItsConditions()
    {
        using var pc = new InstalledSandbox();
        pc.Add("detected", "{11111111-1111-1111-1111-111111111111}");
        SoftwareItem Item(string name, string code, params string[] models) => new()
        {
            Name = name,
            Kind = SoftwareKind.Msi,
            Source = $@"\\srv\{name}.msi",
            Detection = new SoftwareDetection { Kind = DetectionKind.Msi, ProductCode = code },
            Conditions = models.Length == 0 ? null : new DeploymentConditions { Models = [.. models] },
        };
        var preset = new Preset
        {
            Name = "Poste",
            PostSetup = new PostSetupOptions { Software = [Item("Présent", "{11111111-1111-1111-1111-111111111111}"), Item("Absent", "{22222222-2222-2222-2222-222222222222}"), Item("Pour d'autres", "{33333333-3333-3333-3333-333333333333}", "Autre"), new SoftwareItem { Name = "Sans détection", Kind = SoftwareKind.Exe, Source = @"\\srv\x.exe" }] },
        };

        var result = pc.Compare(preset);

        Assert.Equal(["Absent"], result.Differences.Select(d => d.Name));
        Assert.Equal(["Présence non vérifiable sans détection : Sans détection"], result.Notes);
    }

    [UnixPowerShellFact]
    public void Updates_OfAnUnknownRevision_AreNotAssumedInstalled()
    {
        using var pc = new InstalledSandbox();
        pc.State["cim"] = new JsonObject { ["Win32_QuickFixEngineering"] = new JsonArray(new JsonObject { ["HotFixID"] = "KB5070000" }) };
        var preset = new Preset
        {
            Name = "Poste",
            Updates = new UpdateOptions { Packages = [new UpdatePackage { Path = @"D:\MAJ\windows11.0-kb5065426-x64.msu", Kind = UpdateKind.Cumulative }, new UpdatePackage { Path = @"D:\MAJ\windows11.0-kb5079999-x64.msu", Kind = UpdateKind.Cumulative }] },
        };

        var result = pc.Compare(preset);

        Assert.Contains("KB5079999", Assert.Single(result.Differences).Name, StringComparison.Ordinal);
        Assert.Matches("^Mise à jour non vérifiable : .*KB5065426", Assert.Single(result.Notes));
    }

    [UnixPowerShellTheory]
    [InlineData(6584, true)]
    [InlineData(7000, true)]
    [InlineData(6000, false)]
    public void Updates_CompareTheRevisionOfACumulative(int installed, bool present)
    {
        using var directory = new TempDirectory();
        using var pc = new InstalledSandbox();
        pc.Number(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", installed);

        // Une mise à jour .NET, plus récente, a un numéro plus grand.
        pc.State["cim"] = new JsonObject { ["Win32_QuickFixEngineering"] = new JsonArray(new JsonObject { ["HotFixID"] = "KB5070000" }) };
        var file = Downloaded(directory, "2025-09 Cumulative Update for Windows 11 Version 25H2 for x64-based Systems (KB5065426) (26200.6584)", "windows11.0-kb5065426-x64.msu");
        var preset = new Preset { Name = "Poste", Updates = new UpdateOptions { Packages = [new UpdatePackage { Path = file, Kind = UpdateKind.Cumulative }] } };

        var result = pc.Compare(preset);

        Assert.Empty(result.Notes);
        Assert.Equal(present ? 0 : 1, result.Differences.Count);
    }

    /// <summary>Fichier d'une mise à jour téléchargée, avec la liste qui donne son titre.</summary>
    private static string Downloaded(TempDirectory directory, string title, string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(directory.FullName, "KB")).FullName;
        var file = Path.Combine(folder, name);
        File.WriteAllText(file, "x");
        File.WriteAllText(Path.Combine(directory.FullName, UpdateStore.ManifestName), NtlikeJson.Serialize(new[] { new StoredUpdate { Id = "1", Folder = "KB", Title = title } }));
        return file;
    }

    [UnixPowerShellFact]
    public void Updates_OfAnotherEdition_AreNotMissing()
    {
        using var pc = new InstalledSandbox();
        UpdatePackage Package(string kb, params string[] editions) => new() { Path = $@"D:\MAJ\windows11.0-kb{kb}-x64.msu", Kind = UpdateKind.Other, Editions = [.. editions] };
        var preset = new Preset { Name = "Poste", Updates = new UpdateOptions { Packages = [Package("5000001", "Enterprise*"), Package("5000002", "Prof*"), Package("5000003")] } };

        Assert.Equal(2, pc.Compare(preset).Differences.Count);

        // Sans ordinateur connu (snapin, tâche), le script lit l'édition lui-même.
        var run = pc.RunScript(InstalledScript.Generate(preset), "Check", string.Empty);
        Assert.Contains("PC-12 : 2 différence(s)", run.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("5000001", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void DriversRemovedFromOtherImages_StayOnTheComputer()
    {
        var preset = new Preset { Name = "Poste", Drivers = new DriverOptions { RemoveDrivers = ["oem1.inf"], RemoveDriverTargets = ImageTargets.WinRE } };
        Assert.DoesNotContain("oem1.inf", InstalledScript.Generate(preset), StringComparison.Ordinal);
        preset.Drivers.RemoveDriverTargets = ImageTargets.All;
        Assert.Contains("oem1.inf", InstalledScript.Generate(preset), StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void TasksAreSwitched_AndATaskOfBothListsIsEnabled()
    {
        using var pc = new InstalledSandbox();
        pc.Add("tasks", new JsonObject { ["Path"] = @"\Dossier\Autre", ["Enabled"] = true });
        pc.Add("tasks", new JsonObject { ["Path"] = @"\Dossier\Voulue", ["Enabled"] = false });
        pc.Add("tasks", new JsonObject { ["Path"] = @"\Libre", ["Enabled"] = false });
        var preset = new Preset { Name = "Poste", Components = new ComponentOptions { EnableTasks = [@"\Dossier\Voulue"] } };

        var difference = Assert.Single(pc.Compare(preset).Differences);
        Assert.Equal((@"\Dossier\Voulue", "activée", "désactivée"), (difference.Name, difference.Expected, difference.Actual));

        preset.Components.DisableTasks = [@"\Dossier\*"];
        Assert.Equal([@"\Dossier\Autre", @"\Dossier\Voulue"], pc.Compare(preset).Differences.Select(d => d.Name));
        Assert.Equal(0, pc.Run(preset, "Apply").ExitCode);
        Assert.True(pc.Compare(preset).IsCompliant);
    }

    [UnixPowerShellFact]
    public void ADependencyIsRemovedFromAnInstalledService()
    {
        const string fax = @"SYSTEM\CurrentControlSet\Services\Fax";
        using var pc = new InstalledSandbox();
        pc.Number(fax, "Type", 16);
        pc.List(fax, "DependOnService", "RpcSs", "Spooler");
        var preset = new Preset { Name = "Poste" };
        preset.Services.RemoveDependencies = [new ServiceDependencyRemoval { Name = "Fax", Dependencies = ["spooler"] }, new ServiceDependencyRemoval { Name = "Absent", Dependencies = ["Spooler"] }];

        var difference = Assert.Single(pc.Compare(preset).Differences);
        Assert.Equal(("services", "Fax", "ne dépend plus de Spooler", "dépend de RpcSs, Spooler"), (difference.Section, difference.Name, difference.Expected, difference.Actual));
        var run = pc.Run(preset, "Apply");
        Assert.True(run.ExitCode == 0, run.Output + run.Error);
        Assert.True(pc.Compare(preset).IsCompliant);

        // Plus aucune dépendance : la valeur part.
        preset.Services.RemoveDependencies[0].Dependencies.Add("RpcSs");
        Assert.Single(pc.Compare(preset).Differences);
        Assert.Equal(0, pc.Run(preset, "Apply").ExitCode);
        Assert.True(pc.Compare(preset).IsCompliant);
    }

    [Fact]
    public void Generate_IsPowerShell51_AndHoldsNoSecret()
    {
        var preset = new Preset
        {
            Name = "Poste d'essai",
            Components = new ComponentOptions { RemoveAppx = ["Clipchamp.Clipchamp"], RemoveSystemApps = ["ParentalControls*"], DisableTasks = [@"\Microsoft\Windows\X\*"] },
            Registry = new RegistryOptions
            {
                Tweaks = ["system.disable-hibernation"],
                Operations = [new RegistryOperation { Key = @"HKLM\SOFTWARE\Essai", Name = "Secret", Type = RegistryValueType.String, Data = "MotDePasse!42", Sensitive = true }],
            },
            PostSetup = new PostSetupOptions { Software = [new SoftwareItem { Name = "L'outil", Kind = SoftwareKind.Exe, Source = @"\\srv\x.exe", Detection = new SoftwareDetection { Kind = DetectionKind.File, Path = @"C:\x.exe" } }] },
        };

        var script = InstalledScript.Generate(preset);

        Assert.DoesNotContain("MotDePasse", script, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToHexStringLower(System.Text.Encoding.Unicode.GetBytes("MotDePasse")), script, StringComparison.Ordinal);
        ScriptChecks.AssertPowerShell51(script);
    }
}
