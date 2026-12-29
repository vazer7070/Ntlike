using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.TestSupport;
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
        var commands = plan.Steps.CommandLines();
        Assert.DoesNotContain(commands, c => c.Contains("/Image:", StringComparison.Ordinal));
        Assert.Contains(commands, c => c.Contains("/Online", StringComparison.Ordinal) && c.Contains("/Add-Package", StringComparison.Ordinal) && c.Contains("/NoRestart", StringComparison.Ordinal));
        Assert.Contains(commands, c => c.Contains("/Online /Add-ProvisionedAppxPackage", StringComparison.Ordinal));
        Assert.Contains(commands, c => c.Contains(@"/add-driver ""D:\Pilotes\*.inf"" /subdirs /install", StringComparison.Ordinal));
        Assert.All(commands.Where(c => c.Contains("-Action Apply", StringComparison.Ordinal)), c => Assert.Contains("-Computer \"PC-12\"", c, StringComparison.Ordinal));
        Assert.Contains(commands, c => c.Contains("-Section registry", StringComparison.Ordinal) && c.Contains("-Users", StringComparison.Ordinal));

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
    public void Plan_SaysThatLanguagesHaveNoEffect()
    {
        var preset = new Preset { Name = "Langues" };
        preset.Languages.Add.Add("inconnue");
        preset.Languages.Sources.Add(string.Empty);

        var plan = Build(preset);

        Assert.Equal("Sans effet sur un Windows installé : langues.", Assert.Single(plan.Issues, i => i.Code == InstalledIssueCodes.Ignored).Message);
        Assert.DoesNotContain(plan.Issues, i => i.Path?.StartsWith("languages", StringComparison.Ordinal) == true);
    }

    /// <summary>Ni les langues, ni les capacités d'une image ne passent entre les deux passes d'une mise à jour : le script du Windows installé ajoute les capacités avant elle.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Plan_NeverRunsTheLanguageStepsOfAnImage(bool online)
    {
        var preset = new Preset { Name = "Langues" };
        preset.Languages.Add = ["de-DE"];
        preset.Languages.Default = "de-DE";
        preset.Features.CapabilitySource = @"D:\Langues\26100.iso";
        preset.Features.AddCapabilities = ["OpenSSH.Server~~~~0.0.1.0"];
        preset.Updates.Packages = [new UpdatePackage { Path = @"D:\MAJ\windows11.0-kb5079999-x64.msu", Kind = UpdateKind.Cumulative }];

        var plan = Build(preset, online ? Pc : Pc with { Root = @"E:\", Online = false });

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        Assert.DoesNotContain(plan.Steps, s => s.Id.Contains("languages", StringComparison.Ordinal) || s.Id.Contains("capabilities-add", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Steps.ActionsOf<PowerShellAction>(), a => a.Script.Contains("NtlSources", StringComparison.Ordinal));
        var ids = plan.Steps.Select(s => s.Id.Split(':')[1]).ToList();
        Assert.Equal(["prepare", "installed-capabilities", "updates-cu", "cleanup"], ids);
        Assert.DoesNotContain(plan.Issues, i => i.Path?.StartsWith("features", StringComparison.Ordinal) == true || i.Message.Contains("après", StringComparison.Ordinal));
        Assert.Contains(plan.Issues, i => i.Code == InstalledIssueCodes.Ignored && i.Message.Contains("langues", StringComparison.Ordinal));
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
        var commands = plan.Steps.CommandLines();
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
    public void Scripts_ArePowerShell51()
    {
        ScriptChecks.AssertPowerShell51(new PowerShellScriptExporter().Export(Build(Full(), restorePoint: true)));
        ScriptChecks.AssertPowerShell51(InstalledHost.Compose("Disk", new Dictionary<string, object?> { ["NtlDisk"] = @"D:\l'image.vhdx", ["NtlAttach"] = true }));
    }
}
