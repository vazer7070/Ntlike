using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Drivers;
using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Drivers.Hardware;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Tests.Updates;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Installed;

public sealed class InstalledPlanTests
{
    internal static readonly InstalledWindows Pc = new()
    {
        Root = @"C:\",
        Online = true,
        Computer = "PC-12",
        EditionId = "Professional",
        Release = "25H2",
        Build = 26200,
        Revision = 6584,
        InstallationType = "Client",
        Language = "fr-FR",
    };

    internal static Preset Full() => new()
    {
        Name = "Poste",
        Components = new ComponentOptions { RemoveAppx = ["Clipchamp.Clipchamp"], DisableFeatures = ["SMB1Protocol"], RemovePackages = ["Microsoft-Windows-Kernel-LA57-FoD*"], RemovePaths = [@"Program Files\Jeu"] },
        Features = new FeatureOptions { AddCapabilities = ["OpenSSH.Server~~~~0.0.1.0"], AddAppx = [new AppxProvisioning { PackagePath = @"D:\Apps\Outil_1.0_x64__abc.msix" }] },
        Services = new ServiceOptions { Remove = ["DiagTrack"] },
        Updates = new UpdateOptions { Packages = [new UpdatePackage { Path = @"D:\MAJ\windows11.0-kb5079999-x64.msu", Kind = UpdateKind.Cumulative }] },
        Drivers = new DriverOptions { Sources = [new DriverSource { Path = @"D:\Pilotes" }] },
        Registry = new RegistryOptions
        {
            Tweaks = ["system.disable-hibernation"],
            Operations = [new RegistryOperation { Key = @"HKLM\SOFTWARE\Essai", Name = "Jeton", Type = RegistryValueType.String, Data = "MotDePasse!42", Sensitive = true }],
        },
        PostSetup = new PostSetupOptions
        {
            Software = [new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Msi, Source = @"D:\Logiciels\outil.msi" }],
            Scripts = [new ScriptItem { Name = "Script", Content = "Write-Host 1" }],
        },
        Domain = new DomainJoinOptions { Mode = DomainJoinMode.Unattend, Domain = "exemple.local" },
    };

    internal static BuildPlan Build(Preset preset, InstalledWindows? windows = null, bool restorePoint = false, bool users = false, IPlanInputs? inputs = null) =>
        new PlanBuilder(DefaultToolLocator.Instance, inputs ?? NoPlanInputs.Instance).Build(preset, new BuildRequest
        {
            WorkspaceRoot = TestContexts.Workspace,
            Timestamp = TestContexts.FixedTime,
            Installed = new InstalledRequest { Windows = windows ?? Pc, RestorePoint = restorePoint, Users = users },
        });

    [Fact]
    public void Plan_IsOnline_NamesTheComputer_AndPutsUpdatesBeforeTheSecondRemoval()
    {
        var plan = Build(Full(), restorePoint: true, users: true);

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues.Select(i => $"{i.Code} {i.Message} {i.Path}")));
        Assert.Contains("PC-12", plan.Title, StringComparison.Ordinal);
        Assert.All(plan.Steps, s => Assert.StartsWith("PC-12", s.TargetLabel, StringComparison.Ordinal));
        var commands = plan.Steps.CommandLines().ToList();
        Assert.DoesNotContain(commands, c => c.Contains("/Image:", StringComparison.Ordinal));
        Assert.Contains(commands, c => c.Contains("/Online", StringComparison.Ordinal) && c.Contains("/Add-Package", StringComparison.Ordinal) && c.Contains("/NoRestart", StringComparison.Ordinal));
        Assert.Contains(commands, c => c.Contains("/Online /Add-ProvisionedAppxPackage", StringComparison.Ordinal));
        Assert.Contains(commands, c => c.Contains(@"/add-driver ""D:\Pilotes\*.inf"" /subdirs /install", StringComparison.Ordinal));
        Assert.All(commands.Where(c => c.Contains("-Action Apply", StringComparison.Ordinal)), c => Assert.Contains("-Computer \"PC-12\"", c, StringComparison.Ordinal));
        Assert.Contains(commands, c => c.Contains("-Section registry", StringComparison.Ordinal) && c.Contains("-Users", StringComparison.Ordinal));

        // Les capacités sont ajoutées par le script, avant la mise à jour qui les actualise, et jamais par une étape qui arrête tout.
        Assert.DoesNotContain(commands, c => c.Contains("/Add-Capability", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Issues, i => i.Code == UpdateIssueCodes.CapabilitiesBeforeCumulative);
        var added = commands.FindIndex(c => c.Contains("/Add-Package", StringComparison.Ordinal));
        Assert.InRange(commands.FindIndex(c => c.Contains("-Section capabilities", StringComparison.Ordinal)), 0, added);
        Assert.InRange(commands.FindIndex(c => c.Contains("-Section features", StringComparison.Ordinal)), 0, added);
        Assert.All(plan.Steps.Where(s => s.Phase == PlanPhase.Updates), s => Assert.Equal(FailurePolicy.Continue, s.OnFailure));

        var titles = plan.Steps.Select(s => s.Title).ToList();
        Assert.Equal("Préparation de PC-12", titles[0]);
        Assert.Equal("Point de restauration", titles[1]);
        Assert.True(titles.IndexOf("Applications") < titles.IndexOf("Applications revenues"));
        Assert.Equal("Nettoyage", titles[^1]);
        Assert.Contains("Logiciel : Outil", titles);
        Assert.Single(titles, t => t.Contains("hibernation", StringComparison.Ordinal));
    }

    [Fact]
    public void Plan_TellsOnceWhatHasNoEffect_AndWarnsOnlyAboutLosses()
    {
        var plan = Build(Full());

        var ignored = Assert.Single(plan.Issues, i => i.Code == InstalledIssueCodes.Ignored);
        Assert.Equal("Sans effet sur un Windows installé : domaine, scripts de post-installation.", ignored.Message);
        Assert.DoesNotContain(plan.Issues, i => i.Path?.StartsWith("domain", StringComparison.Ordinal) == true);
        Assert.Single(plan.Issues, i => i.Code == InstalledIssueCodes.Irreversible);
    }

    [Fact]
    public void Plan_RefusesAnInvalidLanguage()
    {
        var preset = new Preset { Name = "Langues" };
        preset.Languages.Add.Add("inconnue");

        var plan = Build(preset);

        Assert.True(plan.HasErrors);
        Assert.Contains(plan.Issues, i => i.Path == "languages.add[0]");
        Assert.DoesNotContain(plan.Issues, i => i.Code == InstalledIssueCodes.Ignored);
    }

    /// <summary>Le script du Windows installé ajoute les capacités avant la mise à jour cumulative : elle passe en une fois si aucune langue n'est à ajouter.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Plan_AddsTheCumulativeOnce_WithoutALanguage(bool online)
    {
        var preset = new Preset { Name = "Capacités" };
        preset.Features.CapabilitySource = @"D:\Langues\26100.iso";
        preset.Features.AddCapabilities = ["OpenSSH.Server~~~~0.0.1.0"];
        preset.Updates.Packages = [new UpdatePackage { Path = @"D:\MAJ\windows11.0-kb5079999-x64.msu", Kind = UpdateKind.Cumulative }];

        var plan = Build(preset, online ? Pc : Pc with { Root = @"E:\", Online = false });

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        Assert.DoesNotContain(plan.Steps.ActionsOf<PowerShellAction>(), a => a.Script.Contains("NtlSources", StringComparison.Ordinal));
        Assert.Equal(["prepare", "installed-capabilities", "updates-cu", "updates.release", "cleanup"], plan.Steps.Select(s => s.Id.Split(':')[1]));
        Assert.DoesNotContain(plan.Issues, i => i.Path?.StartsWith("features", StringComparison.Ordinal) == true || i.Message.Contains("après", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Issues, i => i.Code == InstalledIssueCodes.Ignored);
    }

    /// <summary>À partir de la build 28000, .NET Framework 3.5 s'installe par son programme, comme au premier démarrage d'une image.</summary>
    [Theory]
    [InlineData(26200, @"D:\Logiciels\ndp35.exe", true, 0, 0)]
    [InlineData(28000, @"D:\Logiciels\ndp35.exe", true, 1, 0)]
    [InlineData(28000, @"D:\Logiciels\ndp35.msi", true, 1, 0)]
    [InlineData(28000, @"D:\Logiciels\ndp35.exe", false, 0, 1)]
    [InlineData(28000, null, true, 0, 1)]
    public void Plan_InstallsNetFx3WithItsProgram_WhenItIsNoLongerAFeature(int build, string? installer, bool online, int steps, int warnings)
    {
        var preset = new Preset { Name = "NetFx3", Features = new FeatureOptions { EnableFeatures = ["NetFx3"], NetFx3Installer = installer } };

        var plan = Build(preset, online ? Pc with { Build = build } : Pc with { Build = build, Root = @"E:\", Online = false });

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues.Select(i => i.Message)));
        var run = plan.Steps.CommandLines().Where(c => c.Contains("ndp35", StringComparison.Ordinal)).ToList();
        Assert.Equal(steps, run.Count);
        Assert.All(run, c => Assert.Contains(installer!.EndsWith(".msi", StringComparison.Ordinal) ? "/qn" : "/quiet", c, StringComparison.Ordinal));
        Assert.Equal(warnings, plan.Issues.Count(i => i.Code == Ntlike.Core.Components.ComponentIssueCodes.NetFx3NotAFeature && i.Severity == IssueSeverity.Warning));
    }

    /// <summary>Une source de langues sert aux capacités si elle les a, et seulement pour la bonne version de Windows.</summary>
    [Fact]
    public void Plan_PassesTheSourcesThatHoldTheCapabilities()
    {
        const string cab = @"LanguagesAndOptionalFeatures\OpenSSH-Server-Package~31bf3856ad364e35~amd64~~.cab";
        const string old = @"D:\22621.1.220506-1250.ni_release_amd64fre_CLIENT_LOF_PACKAGES_OEM.iso";
        var inputs = new InMemoryPlanInputs().AddImage(@"D:\bonne.iso", cab).AddImage(old, cab)
            .AddImage(@"D:\autre.iso", @"LanguagesAndOptionalFeatures\Microsoft-Windows-DNS-Tools-FoD-Package~31bf3856ad364e35~amd64~~.cab");
        var preset = new Preset { Name = "Sources", Features = new FeatureOptions { AddCapabilities = ["OpenSSH.Server~~~~0.0.1.0"] } };
        preset.Languages.Sources = [@"D:\absente.iso", old, @"D:\autre.iso", @"D:\bonne.iso"];

        var plan = Build(preset, inputs: inputs);

        var script = plan.Steps.ActionsOf<WriteTextFileAction>().First(a => a.Path.EndsWith(".ps1", StringComparison.Ordinal)).Content;
        Assert.Contains("\"languageSources\":[\"D:\\\\bonne.iso\"]", script, StringComparison.Ordinal);
        Assert.DoesNotContain(plan.Issues, i => i.Code == InstalledIssueCodes.Ignored);
        Assert.Contains(plan.Issues, i => i.Code == Ntlike.Core.Languages.LanguageIssueCodes.SourceUnusable);
        Assert.Contains(plan.Issues, i => i.Code == Ntlike.Core.Languages.LanguageIssueCodes.SourceVersion);
    }

    [Fact]
    public void Plan_HoldsTheSecretOnlyInASensitiveFile()
    {
        var plan = Build(Full());
        var hex = Convert.ToHexStringLower(System.Text.Encoding.Unicode.GetBytes("MotDePasse"));

        var text = PlanTextRenderer.Render(plan);
        Assert.DoesNotContain("MotDePasse", text, StringComparison.Ordinal);
        Assert.DoesNotContain(hex, text, StringComparison.Ordinal);
        var holders = plan.Steps.Actions().OfType<WriteTextFileAction>().Where(a => a.Content.Contains(hex, StringComparison.Ordinal)).ToList();
        Assert.True(Assert.Single(holders).Sensitive);
        var step = plan.Steps.Single(s => s.Actions.Contains(holders[0]));
        Assert.Contains(step.Finally.OfType<DeletePathAction>(), a => a.Path == holders[0].Path);
    }

    [Fact]
    public void Plan_OfAnotherVolume_UsesTheFolder_AndSaysWhatNeedsAStartedWindows()
    {
        var plan = Build(Full(), Pc with { Root = @"E:\", Online = false, Computer = "PC-40" }, restorePoint: true);

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        var commands = plan.Steps.CommandLines().ToList();
        Assert.DoesNotContain(commands, c => c.Contains("/Online", StringComparison.Ordinal));
        Assert.Contains(commands, c => c.Contains(@"/Image:""E:\\""", StringComparison.Ordinal) && c.Contains("/Add-Driver", StringComparison.Ordinal));
        Assert.All(commands.Where(c => c.Contains("-Action Apply", StringComparison.Ordinal)), c => Assert.Contains(@"-Mount ""E:\\""", c, StringComparison.Ordinal));
        Assert.Contains(plan.Issues, i => i.Code == InstalledIssueCodes.OnlineOnly && i.Message.Contains("logiciels", StringComparison.Ordinal));
        Assert.Contains(plan.Issues, i => i.Code == InstalledIssueCodes.NoRestorePoint);
        Assert.DoesNotContain(plan.Steps, s => s.Phase == PlanPhase.Software);
    }

    [Fact]
    public void Plan_OfAnEmptyPreset_DoesNothing()
    {
        var plan = Build(new Preset { Name = "Vide" });

        Assert.Empty(plan.Steps);
        Assert.Contains(plan.Issues, i => i.Code == InstalledIssueCodes.NothingToDo && i.Severity == IssueSeverity.Info);
    }

    [Fact]
    public async Task AnUpdateTheComputerHas_IsNeitherCopiedNorAdded()
    {
        const string folder = @"D:\MAJ";
        var preset = new Preset { Name = "Poste", Updates = new UpdateOptions { Packages = [new UpdatePackage { Path = folder + @"\windows11.0-kb5079999-x64.msu", Kind = UpdateKind.Cumulative }] } };
        var inputs = new InMemoryPlanInputs().AddFile(folder + @"\windows11.0-kb5079999-x64.msu", 900L << 20).AddFile(folder + @"\autre-kb5070000-x64.msu", 900L << 20);
        var plan = Build(preset, inputs: inputs);
        var actions = plan.Steps.Where(s => s.Phase == PlanPhase.Updates).SelectMany(s => s.Actions).ToList();

        // La copie dans un dossier à part et l'ajout ont le même contrôle : l'un ne va pas sans l'autre.
        Assert.Contains(actions, a => a.Guard is UpdatePackageGuard { IsPreparation: true });

        // La copie ne reste pas sur le disque du poste.
        var release = plan.Steps.FindIndex(s => s.Id.Contains(":updates.release:", StringComparison.Ordinal));
        Assert.InRange(release, plan.Steps.FindLastIndex(s => s.Phase == PlanPhase.Updates) + 1, plan.Steps.Count - 1);
        Assert.Equal(WinPath.Combine(plan.Layout.TempDirectory, "Updates"), Assert.IsType<DeletePathAction>(Assert.Single(plan.Steps[release].Actions)).Path);
        var present = new PackagesOnly(new ImageCbsPackageInfo("Package_for_RollupFix~31bf3856ad364e35~amd64~~26200.9999.1.1") { State = 112, Kb = 5079999 });
        foreach (var action in actions)
        {
            Assert.Null(await action.Guard!.PrepareAsync(action, new RealContext(present), default));
        }

        // Ce que le contrôle réécrit reste pour le Windows démarré.
        Assert.All(actions.Select(a => a.Guard).OfType<UpdatePackageGuard>().SelectMany(g => g.Calls).Where(c => c.Arguments.Length > 0), c =>
        {
            Assert.DoesNotContain("/Image:", c.Arguments, StringComparison.Ordinal);
            Assert.Contains("/Online /NoRestart", c.Arguments, StringComparison.Ordinal);
        });
        var script = UpdatePlanner.ApplicableScript("dism.exe", [.. actions.Select(a => a.Guard).OfType<UpdatePackageGuard>().Last().Calls]);
        Assert.Contains("exit 3010", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Plan_SaysWhatOnlyAnImageGets_AndNothingOfThatStopsTheCorrection()
    {
        var preset = new Preset
        {
            Name = "Poste",
            Components = { RemoveAppx = ["Clipchamp.Clipchamp"], CleanApps = true, UnhidePackages = true, RemovePackages = ["Paquet*"] },
            Updates = new UpdateOptions { StartComponentCleanup = true, ResetBase = true, ResetBaseAtFirstStart = true, Defender = { InImage = true, Kit = @"D:\kit.exe" }, Components = [WindowsComponent.Wsl] },
        };

        var plan = Build(preset);

        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues.Select(i => $"{i.Code} {i.Message}")));
        Assert.DoesNotContain(plan.Issues, i => i.Code is UpdateIssueCodes.ResetBase or "NTL-UPD-107" or "NTL-UPD-108" || i.Path == "components.unhidePackages");
        var ignored = Assert.Single(plan.Issues, i => i.Code == InstalledIssueCodes.Ignored);
        var text = ignored.Message + ignored.Detail;
        Assert.All(["nettoyage du magasin", "anciennes versions", "paquets masqués", "Microsoft Defender", "composants de Windows"], t => Assert.Contains(t, text, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Drivers_AreChosenAsForAnImage_AndEachCallHasItsLine()
    {
        const string network = @"PCI\VEN_8086&DEV_15FB";
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\Pilotes\net\net.inf", HardwareSamples.Inf([network]))
            .AddText(@"D:\Pilotes\net\autre.inf", HardwareSamples.Inf([@"PCI\VEN_10EC&DEV_8168"]))
            .AddText(@"D:\Pilotes\double\net.inf", HardwareSamples.Inf([network]))
            .AddText(@"D:\Pilotes\audio\audio.inf", HardwareSamples.Inf([@"PCI\VEN_8086&DEV_1111"]));
        var preset = new Preset { Name = "Poste", Drivers = new DriverOptions { SkipDuplicates = true, ForceUnsigned = true, Sources = [new DriverSource { Path = @"D:\Pilotes" }] } };

        var plan = Build(preset, inputs: inputs);

        var step = Assert.Single(plan.Steps, s => s.Phase == PlanPhase.Drivers);
        var script = Assert.IsType<PowerShellAction>(Assert.Single(step.Actions)).Script;
        Assert.Contains("/add-driver", script, StringComparison.Ordinal);
        Assert.Single([@"D:\Pilotes\net", @"D:\Pilotes\double"], f => !script.Contains($"{f}\\*.inf", StringComparison.Ordinal) && !script.Contains($"{f}\\net.inf", StringComparison.Ordinal));
        Assert.Contains(plan.Issues, i => i.Code == DriverIssueCodes.DuplicatesSkipped && i.Message.Contains("PC-12", StringComparison.Ordinal));
        Assert.Contains(plan.Issues, i => i.Code == DriverIssueCodes.ForceUnsignedIgnored);
        Assert.DoesNotContain("ForceUnsigned", script, StringComparison.OrdinalIgnoreCase);
        ScriptChecks.AssertPowerShell51(script);
    }

    /// <summary>pnputil n'a <c>/add-driver</c> que depuis le build 14393 : avant, un appel par pilote.</summary>
    [Fact]
    public void Drivers_OfAnOlderWindows_UseTheFormerOptions()
    {
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\Pilotes\net\net.inf", HardwareSamples.Inf([@"PCI\VEN_8086&DEV_15FB"]))
            .AddText(@"D:\Pilotes\audio\audio.inf", HardwareSamples.Inf([@"PCI\VEN_8086&DEV_1111"]))
            .AddText(@"D:\Un\seul.inf", HardwareSamples.Inf([@"PCI\VEN_8086&DEV_2222"]));
        static Preset From(string path) => new() { Name = "Poste", Drivers = new DriverOptions { Sources = [new DriverSource { Path = path }] } };
        var server = Pc with { Build = 9600, EditionId = "ServerStandard", InstallationType = "Server", Release = string.Empty };

        var script = Assert.IsType<PowerShellAction>(Assert.Single(Assert.Single(Build(From(@"D:\Pilotes"), server, inputs: inputs).Steps, s => s.Phase == PlanPhase.Drivers).Actions)).Script;
        Assert.Contains(@"-i -a ""D:\Pilotes\net\net.inf""", script, StringComparison.Ordinal);
        Assert.Contains(@"-i -a ""D:\Pilotes\audio\audio.inf""", script, StringComparison.Ordinal);
        Assert.DoesNotContain("/add-driver", script, StringComparison.Ordinal);
        Assert.Contains(Build(From(@"D:\Un"), server, inputs: inputs).Steps.CommandLines(), c => c.EndsWith(@"-i -a ""D:\Un\seul.inf""", StringComparison.Ordinal));
        Assert.Contains(Build(From(@"D:\Un"), inputs: inputs).Steps.CommandLines(), c => c.Contains("/add-driver", StringComparison.Ordinal));
    }

    [Fact]
    public void Packs_AreIgnoredOnlyWhenTheirDriversAreNotThere()
    {
        var preset = Full();
        preset.Drivers.Packs = [new DriverPackReference { Model = "Latitude 5450" }];
        static string Ignored(BuildPlan plan) => plan.Issues.Single(i => i.Code == InstalledIssueCodes.Ignored).Message;

        Assert.Contains("packs de pilotes", Ignored(Build(preset)), StringComparison.Ordinal);
        preset.Drivers.Sources.Add(new DriverSource { Path = WinPath.Combine(DriverPackStore.DefaultRoot(TestContexts.Workspace), "Dell") });
        Assert.DoesNotContain("packs de pilotes", Ignored(Build(preset)), StringComparison.Ordinal);
    }

    [Fact]
    public void Logo_IsCopied_BeforeTheRegistryNamesIt()
    {
        var preset = new Preset { Name = "Poste", Settings = { Oem = new OemInformation { Manufacturer = "Exemple", LogoPath = @"D:\logo.bmp" } } };

        var steps = Build(preset).Steps;

        var copy = steps.FindIndex(s => s.Actions.OfType<CopyAction>().Any(a => a is { Source: @"D:\logo.bmp", Destination: @"C:\Windows\System32\oemlogo.bmp" }));
        Assert.InRange(copy, 1, steps.FindIndex(s => s.Title == "Réglages"));
        Assert.Equal(FailurePolicy.Continue, steps[copy].OnFailure);
    }

    [Ntlike.Core.Tests.Media.Usb.UnixPowerShellTheory]
    [InlineData(true, "/etc/hosts", "info", "Déjà présent")]
    [InlineData(false, "/etc/absent-de-ntlike", "failed", "")]
    public void Software_SaysWhatItBecame(bool present, string file, string status, string detail)
    {
        var preset = new Preset { Name = "Poste", PostSetup = { Software = [new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Command, Arguments = "exit 5", Detection = new SoftwareDetection { Kind = DetectionKind.File, Path = @"C:\Outil\outil.exe" } }] } };
        var step = Assert.Single(Build(preset).Steps, s => s.Phase == PlanPhase.Software);
        Assert.Empty(step.Report);
        var script = step.Actions.OfType<WriteTextFileAction>().Single(a => a.Path.EndsWith("installer.ps1", StringComparison.Ordinal)).Content;

        var folder = Directory.CreateTempSubdirectory("ntlike-logiciel-").FullName;
        PwshResult run;
        try
        {
            run = PwshRunner.Run(script.Replace(@"C:\Outil\outil.exe", file, StringComparison.Ordinal), new Dictionary<string, string> { ["SystemRoot"] = folder, ["ProgramData"] = folder, ["TEMP"] = folder });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        var line = Assert.Single(run.Output.Split('\n').Select(l => ReportEntry.TryParse(l.TrimEnd())).OfType<ReportEntry>());
        Assert.Equal((ReportSections.Software, "Outil", status), (line.Section, line.Name, line.Status.ToString().ToLowerInvariant()));
        Assert.StartsWith(detail, line.Detail ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(present, run.Succeeded);
    }

    [Fact]
    public void Scripts_ArePowerShell51()
    {
        ScriptChecks.AssertPowerShell51(new PowerShellScriptExporter().Export(Build(Full(), restorePoint: true)));
        ScriptChecks.AssertPowerShell51(InstalledHost.Compose("Disk", InstalledHost.DiskVariables(@"D:\l'image.vhdx", @"C:\NTLike\lecture.vhdx", "F", attach: true)));
    }
}
