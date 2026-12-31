using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Trials;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Trials;

/// <summary>Ce qu'un essai prévoit, et ce qu'il dit avant de commencer.</summary>
public sealed class TrialPlannerTests
{
    private const string Iso = @"D:\Images\poste.iso";

    private static readonly WorkspaceLayout Layout = new(@"D:\NTLike");

    [Fact]
    public void OwnImage_NeedsNothingMore()
    {
        var plan = Plan(TrialRunnerTests.Preset(), build: "20261229-100000-ABCDEF");
        Assert.Empty(plan.Issues);
        Assert.Equal(TrialAnswer.None, plan.Answer);
        var machine = Assert.Single(plan.Scenarios).Machine;
        Assert.Equal($@"D:\NTLike\Essais\{plan.Id}\1\systeme.vhdx", machine.SystemDisk);
        Assert.Equal($"NTLike-Essai-{plan.Id}-1", machine.Name);
        Assert.Equal((4096, 2, 80, TrialSecureBoot.Windows, true, string.Empty), (plan.Hardware.MemoryMb, plan.Hardware.Processors, plan.Hardware.DiskSizeGb, plan.Hardware.SecureBoot, plan.Hardware.Tpm, plan.Hardware.Switch));
        Assert.True(plan.Isolated);
    }

    [Theory]
    [InlineData(@"D:\a.iso", TrialMediaKind.Iso)]
    [InlineData(@"D:\a.ESD", TrialMediaKind.Wim)]
    [InlineData(@"D:\a.qcow2", TrialMediaKind.Disk)]
    [InlineData("", TrialMediaKind.Network)]
    [InlineData(@"D:\a.txt", null)]
    public void Kind_ComesFromTheExtension(string image, TrialMediaKind? kind) => Assert.Equal(kind, TrialPlanner.KindOf(image));

    [Fact]
    public void ErrorsAreOnlyWhatCannotStart()
    {
        Assert.Contains(Plan(new Preset(), image: @"D:\note.txt").Issues, i => i is { Code: TrialIssues.Image, Severity: IssueSeverity.Error });
        Assert.Contains(TrialPlanner.Create(Request(new Preset(), Iso), new InMemoryPlanInputs()).Issues, i => i.Code == TrialIssues.Image && i.Message.Contains("introuvable", StringComparison.Ordinal));
        Assert.Contains(Plan(new Preset(), image: string.Empty).Issues, i => i is { Code: TrialIssues.Network, Severity: IssueSeverity.Error });
        Assert.Contains(TrialPlanner.Create(Request(new Preset(), Iso) with { Engine = TrialEngine.Qemu }, Inputs()).Issues, i => i is { Code: TrialIssues.Engine, Severity: IssueSeverity.Error });
    }

    [Fact]
    public void RisksAreSaid_AndNeverStopTheTrial()
    {
        var preset = TrialRunnerTests.Preset();
        preset.Trial = new TrialOptions { MemoryMb = 1024, DiskSizeGb = 20, Tpm = false, Scenarios = [TrialScenario.Maintenance, TrialScenario.Normal] };
        preset.Domain = new DomainJoinOptions { Mode = DomainJoinMode.Unattend, Domain = "exemple.lan", Username = "join", Password = SecretValue.FromPlain("x") };
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Winget });
        preset.Unattend.TargetDisk = new TargetDiskOptions { Choice = TargetDiskChoice.NvmeThenSsd };
        var plan = Plan(preset);
        Assert.False(plan.HasErrors);
        Assert.Equal(
            [TrialIssues.Hardware, TrialIssues.Hardware, TrialIssues.Requirements, TrialIssues.Isolated, TrialIssues.Disk, TrialIssues.Maintenance],
            plan.Issues.Select(i => i.Code));
        Assert.All(plan.Issues, i => Assert.True(i.Message.Length <= 120, i.Message));
        Assert.Equal(TrialScenario.Normal, Assert.Single(plan.Scenarios).Scenario);

        preset.Trial.Scenarios = [TrialScenario.Maintenance];
        Assert.Contains(Plan(preset).Issues, i => i is { Code: TrialIssues.Scenario, Severity: IssueSeverity.Error });
    }

    [Theory]
    [InlineData(TargetDiskChoice.Smallest, 0, 120, true)]
    [InlineData(TargetDiskChoice.Largest, 0, 40, true)]
    [InlineData(TargetDiskChoice.Number, 1, 120, true)]
    [InlineData(TargetDiskChoice.Number, 0, 120, false)]
    public void SecondDisk_IsPlacedSoThatTheRuleMustChoose(TargetDiskChoice choice, int number, int size, bool first)
    {
        var preset = TrialRunnerTests.Preset(TrialScenario.TwoDisks);
        (preset.Unattend.TargetDisk.Choice, preset.Unattend.DiskId) = (choice, number);
        Assert.Equal(new TrialDataDisk(size, first), Assert.Single(Plan(preset).Scenarios).Machine.DataDisk);
    }

    [Fact]
    public void Scenarios_ThatMakeNoSense_AreLeftOut()
    {
        var preset = TrialRunnerTests.Preset(TrialScenario.TwoDisks, TrialScenario.Reinstall, TrialScenario.PowerCut);
        var plan = Plan(preset, image: @"D:\Images\poste.vhdx");
        Assert.Equal(TrialScenario.PowerCut, Assert.Single(plan.Scenarios).Scenario);
        Assert.Equal(2, plan.Issues.Count(i => i.Code == TrialIssues.Scenario));

        preset.Unattend.TargetDisk.Choice = TargetDiskChoice.Only;
        Assert.Contains(Plan(preset).Issues, i => i.Code == TrialIssues.Disk);

        var linux = new Preset { System = PresetSystem.Linux, Trial = new TrialOptions { Scenarios = [TrialScenario.Normal, TrialScenario.Reinstall] } };
        plan = Plan(linux);
        Assert.Equal(TrialSecureBoot.MicrosoftUefiCa, plan.Hardware.SecureBoot);
        Assert.Equal([TrialIssues.Unanswered, TrialIssues.Scenario], plan.Issues.Select(i => i.Code));
    }

    [Fact]
    public void QemuHasNoTpm_AndMaintenanceNeedsItsFiles()
    {
        var linux = new Preset { System = PresetSystem.Linux };
        Assert.False(TrialPlanner.Create(Request(linux, Iso) with { Engine = TrialEngine.Qemu }, Inputs()).Hardware.Tpm);

        // Un fichier absent retire le scénario ; à côté du preset, son chemin est relatif.
        var preset = TrialRunnerTests.Preset(TrialScenario.Normal, TrialScenario.Maintenance);
        preset.Trial.Update = @"maj\kb.msu";
        var request = Request(preset, Iso) with { PresetDirectory = @"D:\Presets" };
        var plan = TrialPlanner.Create(request, Inputs());
        Assert.Contains(plan.Issues, i => i.Code == TrialIssues.Maintenance && i.Message.Contains("introuvable", StringComparison.Ordinal));
        Assert.Equal(TrialScenario.Normal, Assert.Single(plan.Scenarios).Scenario);
        plan = TrialPlanner.Create(request, Inputs().AddFile(@"D:\Presets\maj\kb.msu", 1));
        Assert.Equal(2, plan.Scenarios.Count);
    }

    [Fact]
    public void Secrets_AreReadOnlyWhenTheTrialStarts_AndNeverShown()
    {
        var preset = TrialRunnerTests.Preset();
        preset.Unattend.WriteToMedia = false;
        var plan = Plan(preset);
        Assert.Equal(TrialAnswer.Preset, plan.Answer);
        var secrets = plan.Resolve(SecretResolver.Basic);
        Assert.Equal("admin", Assert.Single(secrets.Accounts).ToString());
        Assert.Contains("Secret-9876", secrets.Searched.Values);
        Assert.Contains("<Name>admin</Name>", secrets.Answer, StringComparison.Ordinal);
        Assert.Equal("(secrets)", secrets.ToString());

        // Sept caractères : la recherche de Windows en exige huit, et refuserait aussi les autres.
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "court", Password = SecretValue.FromPlain("Court-7") });
        Assert.Equal(["Secret-9876"], Plan(preset).Resolve(SecretResolver.Basic).Searched.Values);

        // Un compte donné sert aussi au fichier de réponses minimal, et une machine gardée le demande.
        var foreign = new Preset { Trial = new TrialOptions { KeepMachine = true } };
        Assert.Contains(Plan(foreign).Issues, i => i.Code == TrialIssues.NoAccount);
        plan = TrialPlanner.Create(Request(foreign, Iso) with { User = "moi", Password = SecretValue.FromPlain("Choisi-123") }, Inputs());
        Assert.DoesNotContain(plan.Issues, i => i.Code == TrialIssues.NoAccount);
        secrets = plan.Resolve(SecretResolver.Basic);
        Assert.Equal(("moi", "Choisi-123"), (Assert.Single(secrets.Accounts).User, secrets.Accounts[0].Password));
        Assert.Contains("<Name>moi</Name>", secrets.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public void ImageWithoutPowerShellDirect_IsSaid()
    {
        var preset = TrialRunnerTests.Preset();
        preset.Services.Changes.Add(new ServiceChange { Name = "vmicvmsession", StartMode = ServiceStartMode.Disabled });
        Assert.Contains("vmicvmsession", Assert.Single(Plan(preset).Issues, i => i.Code == TrialIssues.NoAccount).Message, StringComparison.Ordinal);
        preset.Services = new ServiceOptions { Remove = ["vmic*"] };
        Assert.Contains(Plan(preset).Issues, i => i.Code == TrialIssues.NoAccount);
        preset.Services.Remove = ["vmic*", "!vmicvmsession"];
        Assert.DoesNotContain(Plan(preset).Issues, i => i.Code == TrialIssues.NoAccount);
    }

    /// <summary>PowerShell Direct n'existe pas dans un Windows antérieur à Windows 10 et Server 2016.</summary>
    [Theory]
    [InlineData(9600, true)]
    [InlineData(14393, false)]
    public void WindowsThatHyperVCannotEnter_IsSaid(int build, bool isTooOld)
    {
        var edition = Edition(1, "Windows Server", "ServerStandard");
        (edition.InstallationType, edition.Build) = ("Server", build);
        var plan = TrialPlanner.Create(Request(TrialRunnerTests.Preset(), Iso), Inputs().SetEditions(Iso, edition));
        Assert.Equal(isTooOld, plan.OpensNoSession);
        Assert.Equal(isTooOld ? 1 : 0, plan.Issues.Count(i => i is { Code: TrialIssues.NoAccount, Severity: IssueSeverity.Warning, Message.Length: <= 120 }));
    }

    [Fact]
    public void KeysAreSent_UnlessTheIsoStartsWithoutOne()
    {
        // L'ISO d'une construction attend une touche, sauf avec output.isoNoPrompt ; un fichier de réponses n'y change rien.
        Assert.True(Plan(TrialRunnerTests.Preset(), build: "20261229-100000-ABCDEF").Scenarios[0].Machine.AsksForKey);
        Assert.True(Plan(new Preset()).Scenarios[0].Machine.AsksForKey);
        var plan = TrialPlanner.Create(Request(new Preset(), Iso), Inputs().AddImage(Iso, "autounattend.xml"));
        Assert.Equal((TrialAnswer.None, true), (plan.Answer, plan.Scenarios[0].Machine.AsksForKey));
        Assert.False(TrialPlanner.Create(Request(new Preset(), Iso), Inputs().SetPrompt(Iso, false)).Scenarios[0].Machine.AsksForKey);
    }

    [Theory]
    [InlineData("efisys.bin", true)]
    [InlineData("efisys_noprompt.bin", false)]
    [InlineData("efisys_noprompt_EX.bin", false)]
    [InlineData("autre.img", null)]
    [InlineData(null, null)]
    public void Prompt_IsReadInTheIso(string? boot, bool? waits)
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-iso-");
        try
        {
            const string Folder = "efi/microsoft/boot/";
            var iso = new TestIso("ESSAI") { UefiBoot = boot is null ? null : Folder + boot }.File("sources/install.wim", "image");
            foreach (var name in new[] { "efisys.bin", "efisys_noprompt.bin", "efisys_noprompt_EX.bin", "autre.img" })
            {
                iso.File(Folder + name, new string(name[^5], 3000) + name);
            }

            Assert.Equal(waits, PhysicalPlanInputs.Instance.WaitsForKey(iso.Save(Path.Combine(folder.FullName, "essai.iso"))));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(TrialEngine.HyperV, "qcow2", false)]
    [InlineData(TrialEngine.HyperV, "img", false)]
    [InlineData(TrialEngine.HyperV, "vmdk", false)]
    [InlineData(TrialEngine.HyperV, "VHD", true)]
    [InlineData(TrialEngine.HyperV, "vhdx", true)]
    [InlineData(TrialEngine.Qemu, "qcow2", true)]
    [InlineData(TrialEngine.Qemu, "vmdk", true)]
    public void Disk_MustSuitTheProgram(TrialEngine engine, string extension, bool isAccepted)
    {
        var image = $@"D:\Images\poste.{extension}";
        var plan = TrialPlanner.Create(Request(new Preset { System = PresetSystem.Linux }, image) with { Engine = engine }, Inputs().AddFile(image, 1));
        Assert.Equal(!isAccepted, plan.Issues.Any(i => i is { Code: TrialIssues.Image, Severity: IssueSeverity.Error }));
        Assert.Equal(isAccepted, !plan.HasErrors);
    }

    [Fact]
    public void Edition_IsTheOneOfThePreset_AndIsSaidWhenItCannotBeFound()
    {
        const string Wim = @"D:\Images\install.wim";
        var inputs = Inputs().AddFile(Wim, 5L << 30).SetEditions(Wim, Edition(1, "Windows 11 Home", "Core"), Edition(3, "Windows 11 Pro", "Professional"));
        TrialPlan Of(Preset preset, int? index = null, BuildJournal? build = null) => TrialPlanner.Create(Request(preset, Wim) with { Index = index, Build = build }, inputs);

        var preset = TrialRunnerTests.Preset();
        preset.Unattend.EditionName = "windows 11 pro";
        var plan = Of(preset);
        Assert.Equal((3, "Professional", 3), (plan.Index, plan.Edition?.EditionId, plan.Scenarios[0].Machine.MediaIndex));
        Assert.DoesNotContain(plan.Issues, i => i.Code == TrialIssues.Edition);
        Assert.Equal([1, 3], plan.Editions.Select(e => e.Index));
        Assert.Equal(1, Of(preset, index: 1).Index);

        // Numéro de l'image d'origine : la construction a supprimé les autres éditions, puis renuméroté.
        (preset.Unattend.EditionName, preset.Unattend.EditionIndex) = (null, 6);
        preset.Output.RemoveOtherEditions = true;
        inputs.SetEditions(Wim, Edition(1, "Windows 11 Home", "Core"), Edition(2, "Windows 11 Pro", "Professional"));
        Assert.Equal(2, Of(preset, build: new BuildJournal { Workspace = @"D:\NTLike", Id = "B1", Indexes = [1, 6], Editions = ["Windows 11 Home", "Windows 11 Pro"] }).Index);

        // Nommée comme dans l'image d'origine, puis renommée par la construction : le journal garde les deux noms.
        (preset.Unattend.EditionName, preset.Unattend.EditionIndex) = ("Windows 11 Pro", null);
        var request = TestContexts.IsoRequest(1, 6);
        request.KnownImages = [Edition(1, "Windows 11 Famille", "Core"), Edition(6, "Windows 11 Professionnel", "Professional")];
        (request.KnownImages[0].ImageName, request.KnownImages[1].ImageName) = ("Windows 11 Home", "Windows 11 Pro");
        var journal = BuildJournal.For(new PlanBuilder().Build(new Preset { Name = "Poste" }, request));
        Assert.Equal([("Windows 11 Famille", "Windows 11 Home"), ("Windows 11 Professionnel", "Windows 11 Pro")], journal.Editions.Zip(journal.ImageNames));
        inputs.SetEditions(Wim, Edition(1, "Accueil", "Core"), Edition(2, "Poste", "Professional"));
        Assert.Equal(2, Of(preset, build: journal).Index);
        (preset.Unattend.EditionName, preset.Unattend.EditionIndex) = (null, 6);
        inputs.SetEditions(Wim, Edition(1, "Windows 11 Home", "Core"), Edition(2, "Windows 11 Pro", "Professional"));

        // Rien ne la dit : la première, avec une remarque ; un numéro absent est une erreur.
        plan = Of(preset);
        Assert.Equal(1, plan.Index);
        Assert.Equal("Édition n° 1 (Windows 11 Home) essayée : le preset n'en désigne aucune de cette image.", Assert.Single(plan.Issues, i => i is { Code: TrialIssues.Edition, Severity: IssueSeverity.Warning }).Message);
        Assert.Contains(Of(preset, index: 9).Issues, i => i is { Code: TrialIssues.Edition, Severity: IssueSeverity.Error });

        // Une seule édition, ou une image d'une seule langue : rien à dire.
        inputs.SetEditions(Wim, Edition(1, "Windows 11 Pro", "Professional"));
        Assert.DoesNotContain(Of(preset).Issues, i => i.Code == TrialIssues.Edition);

        // Une ISO sans réponses reçoit le fichier minimal avec l'édition choisie.
        inputs.SetEditions(Iso, Edition(1, "Windows 11 Home", "Core"), Edition(6, "Windows 11 Pro", "Professional"));
        plan = TrialPlanner.Create(Request(new Preset(), Iso) with { Index = 6 }, inputs);
        Assert.Equal((TrialAnswer.Minimal, 2), (plan.Answer, plan.Editions.Count));
        Assert.Contains("<Value>6</Value>", plan.Resolve(SecretResolver.Basic).Answer, StringComparison.Ordinal);

        // Avec les réponses du preset, l'essai ne choisit pas : il attend celle du preset.
        preset = TrialRunnerTests.Preset();
        preset.Unattend.EditionIndex = 6;
        plan = TrialPlanner.Create(Request(preset, Iso), inputs);
        Assert.Equal(("Professional", 0), (plan.Edition?.EditionId, plan.Editions.Count));
    }

    [Fact]
    public void BuiltInAdministrator_IsTriedUnderTheNameOfTheImage()
    {
        var preset = TrialRunnerTests.Preset();
        preset.Unattend.LocalAccounts.Clear();
        (preset.Unattend.AdministratorPassword, preset.Unattend.EnableBuiltInAdministrator, preset.Unattend.UILanguage) = (SecretValue.FromPlain("Secret-9876"), true, "de-DE");
        var inputs = Inputs().SetEditions(Iso, Edition(1, "Windows 11 Pro", "Professional", "sv-SE"));
        var accounts = TrialPlanner.Create(Request(preset, Iso), inputs).Resolve(SecretResolver.Basic).Accounts;
        Assert.Equal(["Administrator", "Administratör"], accounts.Select(a => a.User));
        Assert.All(accounts, a => Assert.Equal("Secret-9876", a.Password));

        // Sans la langue de l'image, celle du fichier de réponses.
        preset.Unattend.UILanguage = "fr-FR";
        Assert.Equal(["Administrator", "Administrateur"], Plan(preset).Resolve(SecretResolver.Basic).Accounts.Select(a => a.User));
        preset.Unattend.UILanguage = "en-US";
        Assert.Equal(["Administrator"], Plan(preset).Resolve(SecretResolver.Basic).Accounts.Select(a => a.User));
    }

    [Fact]
    public void Space_IsComparedWithWhatIsCertainlyWritten()
    {
        var inputs = Inputs().SetEditions(Iso, Edition(1, "Windows 11 Pro", "Professional", size: 20L << 30)).AddFile(@"D:\Images\poste.vhd", 30L << 30);
        IEnumerable<string> Said(Preset preset, string image, TrialEngine engine = TrialEngine.HyperV) =>
            TrialPlanner.Create(Request(preset, image) with { Engine = engine }, inputs).Issues.Where(i => i.Code == TrialIssues.Space).Select(i => i.Message);

        // Le disque de 80 Go de la machine n'est pas exigé.
        inputs.Space = new VolumeSpace(@"D:\", 21L << 30);
        Assert.Empty(Said(TrialRunnerTests.Preset(), Iso));
        Assert.Contains("Espace libre sur D:\\", Assert.Single(Said(TrialRunnerTests.Preset(), @"D:\Images\poste.vhd")), StringComparison.Ordinal);
        Assert.Empty(Said(TrialRunnerTests.Preset(), @"D:\Images\poste.vhdx"));

        // Des machines gardées s'ajoutent.
        var kept = TrialRunnerTests.Preset(TrialScenario.Normal, TrialScenario.Reinstall);
        kept.Trial.KeepMachine = true;
        Assert.Single(Said(kept, Iso));

        inputs.Space = new VolumeSpace(@"D:\", 4L << 30);
        Assert.Single(Said(TrialRunnerTests.Preset(), Iso));
        Assert.Empty(Said(TrialRunnerTests.Preset(), @"D:\Images\poste.vhdx"));
        Assert.Single(Said(new Preset { System = PresetSystem.Linux }, @"D:\Images\poste.vhdx", TrialEngine.Qemu));
        inputs.Space = null;
        Assert.Empty(Said(TrialRunnerTests.Preset(), Iso));
    }

    [Fact]
    public void LowMemory_IsRefusedByWindows11_AndNeverLoweredBelowItsLimit()
    {
        var preset = TrialRunnerTests.Preset();
        Assert.Equal(4096, Plan(preset).Scenarios[0].Machine.LeastMemoryMb);
        preset.Trial.MemoryMb = 3072;
        var issue = Assert.Single(Plan(preset).Issues);
        Assert.Equal((TrialIssues.Requirements, "trial.memoryMb"), (issue.Code, issue.Path));

        // Sans la vérification du matériel, ou sans installation, rien ne l'exige.
        preset.Unattend.BypassHardwareRequirements = true;
        Assert.Empty(Plan(preset).Issues);
        Assert.Equal(1536, Plan(preset).Scenarios[0].Machine.LeastMemoryMb);
        preset.Unattend.BypassHardwareRequirements = false;
        Assert.DoesNotContain(Plan(preset, image: @"D:\Images\poste.vhdx").Issues, i => i.Code == TrialIssues.Requirements);
    }

    [Theory]
    [InlineData("Client", 26200, true)]
    [InlineData("Client", 19045, false)]
    [InlineData("Server", 26100, false)]
    [InlineData("Server Core", 14393, false)]
    public void OnlyWindows11_ChecksTheHardware(string installation, int build, bool isChecked)
    {
        var preset = TrialRunnerTests.Preset();
        preset.Trial.Tpm = false;
        preset.Trial.MemoryMb = 3072;
        var edition = Edition(1, "Windows", "Edition");
        (edition.InstallationType, edition.Build) = (installation, build);
        var plan = TrialPlanner.Create(Request(preset, Iso), Inputs().SetEditions(Iso, edition));
        Assert.Equal(isChecked ? 2 : 0, plan.Issues.Count(i => i.Code == TrialIssues.Requirements));
        Assert.Equal(isChecked ? 4096 : 1536, plan.Scenarios[0].Machine.LeastMemoryMb);
    }

    [Theory]
    [InlineData("Server", false)]
    [InlineData("Client", true)]
    public void AdministratorPassword_IsEnoughForWindowsServer(string installation, bool waits)
    {
        var preset = TrialRunnerTests.Preset();
        preset.Unattend.LocalAccounts = [];
        preset.Unattend.AdministratorPassword = SecretValue.FromPlain("x");
        var edition = Edition(1, "Windows", "Edition");
        (edition.InstallationType, edition.Build) = (installation, 20348);
        var plan = TrialPlanner.Create(Request(preset, Iso), Inputs().SetEditions(Iso, edition));
        Assert.Equal(waits, plan.Issues.Any(i => i is { Code: TrialIssues.Unanswered, Path: "unattend.localAccounts" }));
    }

    /// <summary>Un nom demandé au premier démarrage le fait attendre, comme un compte ou un disque manquant.</summary>
    [Theory]
    [InlineData(ComputerNameMode.Prompt, "Client", true, true)]
    [InlineData(ComputerNameMode.Prompt, "Client", false, false)]
    [InlineData(ComputerNameMode.Prompt, "Server", true, true)]
    [InlineData(ComputerNameMode.Random, "Client", true, false)]
    public void AComputerNameAskedAtTheFirstStart_IsSaid(ComputerNameMode mode, string installation, bool isAnswered, bool waits)
    {
        var preset = TrialRunnerTests.Preset();
        preset.Unattend.Enabled = isAnswered;
        preset.Unattend.ComputerNameMode = mode;
        var edition = Edition(1, "Windows", "Edition");
        (edition.InstallationType, edition.Build) = (installation, installation == "Server" ? 20348 : 26100);
        var issue = TrialPlanner.Create(Request(preset, Iso), Inputs().SetEditions(Iso, edition)).Issues.SingleOrDefault(i => i.Path == "unattend.computerNameMode");
        Assert.Equal(waits ? (TrialIssues.Unanswered, IssueSeverity.Warning, true) : (null, IssueSeverity.Info, false),
            (issue?.Code, issue?.Severity ?? IssueSeverity.Info, issue?.Message.EndsWith("le premier démarrage attendra quelqu'un.", StringComparison.Ordinal) ?? false));
        Assert.True((issue?.Message.Length ?? 0) <= 120);

        // La question vient de l'image : le fichier la pose, et ne laisse pas Windows choisir en silence.
        Assert.DoesNotContain("Aucun nom", issue?.Message ?? string.Empty, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(TrialEngine.Qemu)]
    [InlineData(TrialEngine.HyperV)]
    public void LinuxThatNeedsTheNetwork_IsSaidWhenTheMachineHasNone(TrialEngine engine)
    {
        var preset = new Preset { System = PresetSystem.Linux, Linux = new LinuxOptions { Install = new LinuxInstallOptions { Enabled = true, Offline = false } } };
        IEnumerable<string> Codes() => TrialPlanner.Create(Request(preset, Iso) with { Engine = engine }, Inputs()).Issues.Select(i => i.Code);
        Assert.Equal([TrialIssues.Isolated], Codes());
        preset.Linux.Domain.Enabled = true;
        Assert.Equal([TrialIssues.Isolated, TrialIssues.Isolated], Codes());
        preset.Linux.Install.Offline = true;
        Assert.Equal([TrialIssues.Isolated], Codes());
        preset.Trial.Switch = "NAT";
        Assert.Empty(Codes());
    }

    [Fact]
    public void Editions_AreReadInTheFile()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-wim-");
        try
        {
            var wim = TestWim.Create(("Windows 11 Famille", "Core", "fr-FR", 18_000_000_000), ("Windows 11 Professionnel", "Professional", "fr-FR", 19_000_000_000));
            var file = Path.Combine(folder.FullName, "install.wim");
            File.WriteAllBytes(file, wim);
            var iso = new TestIso("ESSAI").File("sources/install.wim", wim).Save(Path.Combine(folder.FullName, "essai.iso"));
            foreach (var path in new[] { file, iso })
            {
                var editions = PhysicalPlanInputs.Instance.ReadEditions(path)!;
                Assert.Equal([(1, "Windows 11 Famille", "Core"), (2, "Windows 11 Professionnel", "Professional")], editions.Select(e => (e.Index, e.Name, e.EditionId!)));
                Assert.Equal(("fr-FR", 19_000_000_000), (editions[1].DefaultLanguage, editions[1].SizeBytes));
            }

            File.WriteAllText(file, "autre chose");
            Assert.Null(PhysicalPlanInputs.Instance.ReadEditions(file));
            Assert.Null(PhysicalPlanInputs.Instance.ReadEditions(Path.Combine(folder.FullName, "absent.iso")));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static WimImageInfo Edition(int index, string name, string id, string language = "fr-FR", long size = 0) => new() { Index = index, Name = name, EditionId = id, Languages = [language], DefaultLanguage = language, SizeBytes = size };

    private static TrialPlan Plan(Preset preset, string image = Iso, string build = "") => TrialPlanner.Create(Request(preset, image) with { Build = build.Length == 0 ? null : new BuildJournal { Workspace = @"D:\NTLike", Id = build } }, Inputs());

    private static TrialRequest Request(Preset preset, string image) => new() { Image = image, Preset = preset, Layout = Layout, Date = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero) };

    private static InMemoryPlanInputs Inputs() => new InMemoryPlanInputs().AddFile(Iso, 5L << 30).AddFile(@"D:\Images\poste.vhdx", 5L << 30).AddFile(@"D:\note.txt", 1);
}
