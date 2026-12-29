using System.Text.Json.Nodes;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Media;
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
        Assert.Equal("11 différences", result.Verdict);
        Assert.Equal(string.Empty, pc.Calls);
        Assert.Equal(JsonNode.Parse(before)!.ToJsonString(), pc.State.ToJsonString());
        Assert.True(pc.Exists(@"Program Files\Jeu\jeu.exe"));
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

        // Mise à jour : une application et un dossier reviennent, la version change ; un réglage aussi, qui n'est pas un retrait.
        pc.Add("provisioned", "Clipchamp.Clipchamp_5.0_neutral_~_yxz26nhyzhsrt");
        pc.CreateFile(@"Program Files\Jeu\jeu.exe");
        pc.Number(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", 7000);
        pc.Number(@"SOFTWARE\Policies\Essai", "A", 0);
        var run = pc.Run(preset, "Again");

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
    public void Updates_AcceptANewerCumulative()
    {
        using var pc = new InstalledSandbox();
        pc.State["cim"] = new JsonObject { ["Win32_QuickFixEngineering"] = new JsonArray(new JsonObject { ["HotFixID"] = "KB5070000" }) };
        var preset = new Preset
        {
            Name = "Poste",
            Updates = new UpdateOptions { Packages = [new UpdatePackage { Path = @"D:\MAJ\windows11.0-kb5065426-x64.msu", Kind = UpdateKind.Cumulative }, new UpdatePackage { Path = @"D:\MAJ\windows11.0-kb5079999-x64.msu", Kind = UpdateKind.Cumulative }] },
        };

        Assert.Contains("KB5079999", Assert.Single(pc.Compare(preset).Differences).Name, StringComparison.Ordinal);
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
