using Ntlike.Core.Components;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Services;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Trials;
using Ntlike.Core.Utilities;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Trials;

/// <summary>Résultats tirés de ce que la machine dit, comparaison de deux essais et page du rapport.</summary>
public sealed class TrialChecksTests
{
    private const string Report = """
        {"format":1,"kind":"ntlike-computer","verdict":"failed",
         "reasons":["Non joint au domaine exemple.lan","Nom PC-9 au lieu de PC-ESSAI","2 pilotes manquants : A, B","Espace libre : 3 Go","Secret encore présent : C:\\Windows\\Panther\\unattend.xml","Éditeur : code 1603","Copier les fonds : accès refusé","PostSetup arrêté par une erreur","1 différence avec le preset : Xbox"],
         "waiting":["Jonction au domaine exemple.lan en attente du client FOG","Première session attendue"],
         "name":{"current":"PC-9","expected":"PC-ESSAI"},"domain":{"joined":false,"expected":"exemple.lan"},
         "devices":[{"name":"","id":"PCI\\VEN_1","code":28},{"name":"Carte son","id":"HDAUDIO","code":10}],
         "software":[{"name":"Éditeur","state":"failed","message":"code 1603"},{"name":"7-Zip","state":"missing"},{"name":"VLC","state":"succeeded","seconds":65}],
         "phases":[{"name":"PostSetup","seconds":600,"exitCode":3,"restarts":2}]}
        """;

    [Fact]
    public void EveryProblem_IsSaidOnce_AndTheIsolatedNetworkIsNotAFault()
    {
        var preset = TrialRunnerTests.Preset();
        preset.Domain = new DomainJoinOptions { Mode = DomainJoinMode.Unattend, Domain = "exemple.lan" };
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip", Kind = SoftwareKind.Winget });
        preset.Components.RemoveAppx.Add("Microsoft.Xbox*");
        preset.Components.Protect = ["printing"];
        preset.Unattend.ProductKey = "XXXXX-XXXXX-XXXXX-XXXXX-XXXXX";
        var facts = Facts() with
        {
            Name = "PC-9",
            Free = 3L << 30,
            BuildId = "autre",
            Report = Report,
            Comparison = """{"kind":"ntlike-installed","differences":[{"section":"components","kind":"present","name":"Microsoft.XboxApp"}],"notes":["Non lu, tâches : refusé"]}""",
            Accounts = [new("ADMIN", true, false)],
            Services = [new("Spooler", "Disabled", false, false, 0), new("Casse", "Auto", false, false, 1067), new("Attend", "Auto", false, true, 5), new("Marche", "Auto", true, false, 0)],
            Secrets = [new("Mot de passe", @"C:\a.log", "texte"), new("Mot de passe", @"C:\b.log", "base64")],
            SecretsSearched = 2,
            AutoLogonPassword = true,
            License = new(5, "Windows"),
            Events = [new("Kernel-Power", 41, 1, "arrêt"), new("Disk", 7, 3, "bloc")],
            Errors = ["Journal : refusé"],
        };
        var plan = Plan(preset, build: "20261229-100000-ABCDEF");
        var checks = TrialChecks.Windows(plan, TrialScenario.PowerCut, facts);
        Assert.Equal(
        [
            "Failed Image de cette construction : autre",
            "Failed Post-installation : arrêtée par une erreur",
            "Failed Nom : PC-9",
            "Failed admin : utilisateur",
            "Failed Microsoft.XboxApp : présent",
            "Failed Éditeur : code 1603",
            "Failed Mot de passe : présent : C:\\a.log",
            "Failed Mot de passe d'ouverture de session : encore dans le registre",
            "Failed Secret laissé : C:\\Windows\\Panther\\unattend.xml",
            "Failed Copier les fonds : accès refusé : ",
        ], Lines(checks, TrialCheckState.Failed));
        Assert.Equal(
        [
            "Review Impression : désactivé : Spooler",
            "Review Casse : arrêté, code 1067",
            "Review PCI\\VEN_1 : sans pilote",
            "Review Carte son : erreur 10",
            "Review Espace libre : 3 Go sur 80 Go",
            "Review Erreur Disk 7 : bloc (3 fois)",
            "Review Non lu : Journal : refusé",
            "Review Première session attendue : ",
        ], Lines(checks, TrialCheckState.Review));
        Assert.Equal(
        [
            "Skipped Domaine : réseau isolé",
            "Skipped Non comparé : Non lu, tâches : refusé",
            "Skipped 7-Zip : réseau isolé",
            "Skipped Activation : réseau isolé",
            "Skipped Jonction au domaine exemple.lan en attente du client FOG : réseau isolé",
        ], Lines(checks, TrialCheckState.Skipped));
    }

    [Fact]
    public void RightMachine_SaysWhatWasCompared()
    {
        var preset = TrialRunnerTests.Preset();
        preset.Components.RemoveAppx.AddRange(["Microsoft.Xbox*", "!Microsoft.XboxIdentityProvider"]);
        preset.Components.Protect = ["printing"];
        var facts = Facts() with
        {
            SystemLocale = "fr-FR",
            TimeZone = "Romance Standard Time",
            Languages = ["fr-FR"],
            Services = [new("Spooler", "Auto", true, false, 0)],
            SecretsSearched = 1,
            License = new(1, "Windows"),
        };
        var checks = TrialChecks.Windows(Plan(preset), TrialScenario.Normal, facts);
        Assert.All(checks, c => Assert.Equal(TrialCheckState.Right, c.State));
        Assert.Contains(checks, c => c is { Section: "Composants", Actual: "1 demande" });
        Assert.Contains(checks, c => c is { Name: "Impression", Actual: "1 service" });
        Assert.Contains(checks, c => c is { Name: "admin", Section: "Comptes" });
        Assert.Contains(checks, c => c.Name == "Fuseau horaire");

        // Installée sans les réponses du preset : son nom et ses comptes n'y sont pas attendus.
        var foreign = Plan(new Preset());
        Assert.DoesNotContain(TrialChecks.Windows(foreign, TrialScenario.Normal, facts), c => c.Section is "Comptes" or "Région");
    }

    /// <summary>Le fichier de réponses l'emporte sur la langue par défaut de l'image, et sa clé sur la sienne : l'essai attend ce que l'ordinateur doit avoir.</summary>
    [Theory]
    [InlineData("fr-FR", 0)]
    [InlineData("de-DE", 1)]
    public async Task LanguagesAndEdition_AreThoseOfTheInstalledImage(string answered, int defaults)
    {
        var preset = TrialRunnerTests.Preset();
        preset.Languages.Add = ["de-DE"];
        preset.Languages.Features = [LanguageFeature.Basic];
        preset.Languages.Remove = ["es-*"];
        preset.Languages.Default = "de-DE";
        preset.Settings.Edition = "Education";
        (preset.Unattend.UILanguage, preset.Unattend.UserLocale, preset.Unattend.SystemLocale) = (answered, answered, answered);

        var checks = TrialChecks.Windows(Plan(preset), TrialScenario.Normal, Facts());
        Assert.Contains(checks, c => c is { Section: "Fonctionnalités", Name: "Conforme au preset", Actual: "3 demandes" });
        Assert.Contains(checks, c => c is { Section: "Réglages", Name: "Conforme au preset" } && c.Actual == (defaults == 0 ? "1 demande" : "2 demandes"));

        // En marche comme éteinte, la machine est comparée à l'image, pas au preset.
        var script = TrialRunner.CheckJob(preset, new Dictionary<string, string>(), null, quick: false).Files["Installed.ps1"];
        Assert.Equal(defaults == 1, script.Contains("\"systemLocale\": \"de-DE\"", StringComparison.Ordinal) || script.Contains("\"systemLocale\":\"de-DE\"", StringComparison.Ordinal));
        var disk = new TrialDiskReaderTests.Disk();
        await new TrialDiskReader(disk, new TrialDiskReaderTests.Keys(), null!).ReadAsync(Plan(preset), @"D:\systeme.vhdx", "éteinte");
        Assert.Equal(defaults == 1 ? "de-DE" : null, disk.Compared!.Languages.Default);
    }

    [Fact]
    public void Facts_AcceptWhatWindowsPowerShellWrites()
    {
        var facts = TrialFacts.Parse("""{"name":"PC","accounts":[null],"events":null,"services":[{"name":"a","start":"Auto","running":true,"waits":false,"exitCode":0}],"license":null}""");
        Assert.Empty(facts.Accounts);
        Assert.Empty(facts.Events);
        Assert.Single(facts.Services);
        Assert.Throws<TrialHostException>(() => TrialFacts.Parse("abc"));
    }

    [Fact]
    public void ProtectedFunction_IsComparedWithTheSourceImage()
    {
        var preset = TrialRunnerTests.Preset();
        preset.Components.Protect = ["printing", "store", "winget"];
        var facts = Facts() with { Services = [new("Spooler", "Auto", true, false, 0)], ServiceNames = ["Spooler", "InstallService"], Applications = ["Microsoft.StorePurchaseApp"] };
        ProtectedItem Item(RemovalList list, string name, bool active = true) => new(list, name, name, active);
        var source = new ProtectedImageContent
        {
            Functions = new Dictionary<string, IReadOnlyList<ProtectedItem>>
            {
                ["printing"] = [Item(RemovalList.Services, "Spooler"), Item(RemovalList.Services, "PrintNotify"), Item(RemovalList.Services, "ancien", active: false)],
                ["store"] = [Item(RemovalList.Appx, "Microsoft.WindowsStore"), Item(RemovalList.Appx, "Microsoft.StorePurchaseApp"), Item(RemovalList.Services, "InstallService")],
                ["winget"] = [],
            },
        };
        IEnumerable<string> Kept(ProtectedImageContent? image) => TrialChecks.Windows(Plan(preset), TrialScenario.Normal, facts, null, image).Where(c => c.Section == "Fonctions gardées").Select(c => $"{c.State} {c.Actual}");

        Assert.Equal(["Failed absent : PrintNotify", "Failed absent : Microsoft.WindowsStore", "Skipped absente de l'image d'origine"], Kept(source));

        // Sans la liste d'origine, ce qui n'est pas trouvé est dit, jamais tu.
        Assert.Equal(["Right 1 service", "Review non trouvé : Microsoft.WindowsStore, ses services", "Review non trouvé : Microsoft.DesktopAppInstaller, Microsoft.Winget.Platform.Source, ses services"], Kept(null));

        // La construction a gardé la liste ; de deux éditions, seul ce qu'elles ont en commun compte.
        var files = new InMemoryFileSystem();
        var plan = Plan(preset, build: "B1");
        Assert.Null(TrialChecks.SourceOf(plan, files));
        var folder = BuildJournals.FolderOf(@"D:\NTLike", "B1");
        files.CreateDirectory(folder);
        ProtectionReport.WriteJson(files, WinPath.Combine(folder, "protections-1.json"), source);
        ProtectionReport.WriteJson(files, WinPath.Combine(folder, "protections-2.json"), new ProtectedImageContent { Functions = new Dictionary<string, IReadOnlyList<ProtectedItem>> { ["printing"] = [Item(RemovalList.Services, "Spooler")] } });
        var read = TrialChecks.SourceOf(plan, files)!;
        Assert.Equal(["printing"], read.Functions.Keys);
        Assert.Equal("Spooler", Assert.Single(read.Functions["printing"]).Name);
    }

    [Fact]
    public void InstalledEdition_IsComparedWithTheOneOfThePreset()
    {
        var preset = TrialRunnerTests.Preset();
        var plan = Plan(preset) with { Edition = new WimImageInfo { Index = 6, Name = "Windows 11 Pro", EditionId = "Professional" } };
        TrialCheck Of(string installed) => Assert.Single(TrialChecks.Windows(plan, TrialScenario.Normal, Facts() with { Edition = installed }), c => c.Name == "Édition");
        Assert.Equal(TrialCheckState.Right, Of("professional").State);
        Assert.Equal((TrialCheckState.Failed, "Professional (Windows 11 Pro)", "Core"), (Of("Core").State, Of("Core").Expected, Of("Core").Actual));
        Assert.Contains(TrialChecks.Offline(plan, new TrialFacts { Edition = "Core" }, null, "éteinte"), c => c is { Name: "Édition", State: TrialCheckState.Failed });

        // Une clé de produit peut changer l'édition.
        preset.Unattend.ProductKey = "AAAAA-AAAAA-AAAAA-AAAAA-AAAAA";
        Assert.Equal(TrialCheckState.Review, Of("Enterprise").State);
    }

    /// <summary>Sans contrôleur, la jonction garde son mot de passe pour le démarrage suivant ; partout ailleurs, il est un défaut.</summary>
    [Fact]
    public void PasswordOfAWaitingJoin_IsNotLeftBehind()
    {
        const string Kept = @"C:\Windows\Setup\NTLike\State\Waiting\DomainJoin.ps1.secrets";
        var plan = Plan(TrialRunnerTests.Preset());
        IReadOnlyList<(TrialCheckState State, string Actual)> Secrets(params string[] places) =>
            [.. TrialChecks.Windows(plan, TrialScenario.Normal, Facts() with { SecretsSearched = 1, Secrets = [.. places.Select(p => new TrialSecretFact("Jonction", p, "base64"))] })
                .Where(c => c is { Section: "Secrets", Name: "Jonction" }).Select(c => (c.State, c.Actual))];

        Assert.True(plan.Isolated);
        Assert.Equal([(TrialCheckState.Skipped, "réseau isolé")], Secrets(Kept));
        Assert.Equal([(TrialCheckState.Skipped, "réseau isolé"), (TrialCheckState.Failed, @"présent : C:\a.log")], Secrets(Kept, @"C:\a.log"));
    }

    [Fact]
    public void AnswersOfTheTrial_AreNotSecretsOfTheImage()
    {
        var facts = Facts() with
        {
            AutoLogonPassword = true,
            AnswerFiles = [@"C:\Windows\Panther\unattend.xml"],
            Report = """{"format":1,"kind":"ntlike-computer","verdict":"right","reasons":["Secret encore présent : C:\\Windows\\Panther\\unattend.xml","Secret encore présent : C:\\Temp\\notes.txt"],"name":{"current":"PC-ESSAI"}}""",
        };
        IEnumerable<string> Secrets(TrialPlan plan) => TrialChecks.Windows(plan, TrialScenario.Normal, facts).Where(c => c.Section == "Secrets").Select(c => c.Actual);
        var minimal = Plan(new Preset());
        Assert.Equal(TrialAnswer.Minimal, minimal.Answer);
        Assert.Equal([@"C:\Temp\notes.txt"], Secrets(minimal));
        Assert.Equal(4, Secrets(Plan(TrialRunnerTests.Preset())).Count());
    }

    [Theory]
    [InlineData("B2", "B2", TrialCheckState.Right)]
    [InlineData("B2", "B1", TrialCheckState.Review)]
    [InlineData("B2", "", TrialCheckState.Review)]
    [InlineData(null, "B1", TrialCheckState.Review)]
    [InlineData(null, "", TrialCheckState.Skipped)]
    public void NetworkTrial_SaysWhichImageItReceived(string? last, string received, TrialCheckState state)
    {
        var preset = TrialRunnerTests.Preset();
        preset.Trial.Switch = "Labo";
        var plan = TrialPlanner.Create(new TrialRequest { Preset = preset, Build = last is null ? null : new BuildJournal { Workspace = @"D:\NTLike", Id = last }, Layout = new WorkspaceLayout(@"D:\NTLike") }, new InMemoryPlanInputs());
        Assert.Empty(plan.Image.BuildId);
        var check = Assert.Single(TrialChecks.Windows(plan, TrialScenario.Normal, Facts() with { BuildId = received }), c => c.Section == "Image");
        Assert.Equal((state, last ?? string.Empty, received.Length == 0 ? "image sans marque" : received), (check.State, state == TrialCheckState.Skipped ? string.Empty : check.Expected, check.Actual));
    }

    [Fact]
    public void TrialThatStopped_OrDidNotCheck_IsNeverEquivalent()
    {
        var before = Trial(("Comptes", "admin", TrialCheckState.Right), ("Logiciels", "VLC", TrialCheckState.Right));
        var stopped = Trial(("Comptes", "admin", TrialCheckState.Right), ("Logiciels", "VLC", TrialCheckState.Right)) with { Stopped = "Essai arrêté avant la fin" };
        Assert.Equal(("Moins bien : Essai arrêté avant la fin", true), Compare(before, stopped));
        Assert.Equal(("Mieux : Conforme", false), Compare(stopped, before));

        // Non contrôlé ou absent : moins bien que conforme, et l'inverse.
        Assert.Equal(("1 moins bien", true), Compare(before, Trial(("Comptes", "admin", TrialCheckState.Right), ("Logiciels", "VLC", TrialCheckState.Skipped))));
        Assert.Equal(("1 moins bien", true), Compare(before, Trial(("Comptes", "admin", TrialCheckState.Right))));
        Assert.Equal(("1 mieux", false), Compare(Trial(("Comptes", "admin", TrialCheckState.Right)), before));

        // Un scénario que le second essai n'avait pas à faire ne compte pas.
        var more = before with { Results = [.. before.Results, new TrialResult { Scenario = TrialScenario.TwoDisks, Checks = [new TrialCheck("Disques", "Second disque intact", TrialCheckState.Right)] }] };
        Assert.Equal(("Résultats équivalents", false), Compare(more, before));

        static (string Verdict, bool IsWorse) Compare(TrialReport a, TrialReport b) => TrialComparison.Compare(a, b) is var c ? (c.Verdict, c.IsWorse) : default;
    }

    [Fact]
    public void TwoImages_AreCompared()
    {
        var before = Trial(("Comptes", "admin", TrialCheckState.Right), ("Logiciels", "VLC", TrialCheckState.Failed), ("Pilotes", "Son", TrialCheckState.Right));
        var after = Trial(("Comptes", "admin", TrialCheckState.Right), ("Logiciels", "VLC", TrialCheckState.Right), ("Pilotes", "Son", TrialCheckState.Review));
        var comparison = TrialComparison.Compare(before, after);
        Assert.Equal(("1 moins bien, 1 mieux", true), (comparison.Verdict, comparison.IsWorse));
        Assert.Equal(["Son", "VLC"], comparison.Differences.Select(d => d.Name));
        Assert.Contains("1 moins bien, 1 mieux", TrialReportHtml.Render(comparison), StringComparison.Ordinal);
        Assert.Equal("Mêmes résultats", TrialComparison.Compare(before, before).Verdict);
    }

    [Fact]
    public void Report_IsReadBack_AndItsPageStandsAlone()
    {
        var report = Trial(("Comptes", "<admin>", TrialCheckState.Failed), ("Logiciels", "VLC", TrialCheckState.Review));
        Assert.Equal("1 échec, 1 point à regarder", report.Verdict);
        Assert.Equal(report.Verdict, TrialReport.Parse(report.ToJson())!.Verdict);
        Assert.Null(TrialReport.Parse("""{"kind":"ntlike-build","id":"x"}"""));
        Assert.Null(TrialReport.Parse("x"));
        var html = TrialReportHtml.Render(report);
        Assert.Contains("&lt;admin&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<h2></h2>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("http", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Store_KeepsTheTrialWithItsBuild_AndFindsItByTheEndOfItsName()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-essais-");
        try
        {
            var files = LocalPathFileSystem.ForThisComputer();
            var (store, layout) = (new TrialStore(files), new WorkspaceLayout(folder.FullName));
            var alone = Trial(("a", "b", TrialCheckState.Right));
            var built = alone with { Id = "20261229-110000-FEDCBA", Started = alone.Started.AddHours(1), Image = alone.Image with { BuildId = "20261229-090000-111111" } };
            files.CreateDirectory(BuildJournals.FolderOf(layout.Root, built.Image.BuildId));
            store.Save(alone, layout);
            store.Save(built, layout);
            store.SaveScreen(store.FolderOf(alone, layout), 1, 3, [0x89, 0x50, 0x4E, 0x47]);
            Assert.True(files.FileExists(store.FolderOf(alone, layout) + "/captures/1-003.png"));
            Assert.Equal([built.Id, alone.Id], store.List(layout).Select(t => t.Report.Id));
            Assert.Equal(built.Id, Assert.Single(store.List(layout, built.Image.BuildId)).Report.Id);
            Assert.Contains("Constructions", store.List(layout)[0].Folder, StringComparison.Ordinal);
            Assert.Equal(built.Id, store.Find("fedcba", layout)!.Report.Id);
            Assert.Null(store.Find("absent", layout));
            Assert.Equal(alone.Id, store.Find(store.FolderOf(alone, layout), layout)!.Report.Id);
            store.Delete(store.Find(alone.Id, layout)!);
            Assert.False(files.DirectoryExists(store.FolderOf(alone, layout)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [NonWindowsFact]
    public void Linux_IsReadOnItsDisk()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-linux-");
        try
        {
            void Write(string path, string text)
            {
                var file = Path.Combine(folder.FullName, path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, text);
            }

            Write("etc/hostname", "poste-1\n");
            Write("etc/locale.conf", "LANG=fr_FR.UTF-8\n");
            Write("etc/timezone", "Europe/Berlin\n");
            Write("etc/passwd", "root:x:0:0::/root:/bin/bash\nadmin:x:1000:1000::/home/admin:/bin/bash\n");
            Write("etc/group", "sudo:x:27:admin\n");
            Write("etc/ntlike-build", "BUILD_ID=\"B1\"\n");
            Write("etc/systemd/system/a.service", "[Service]\nExecStart=/bin/true\n[Install]\nWantedBy=multi-user.target\n");
            Write("var/lib/dpkg/status", "Package: vim\nStatus: install ok installed\nArchitecture: amd64\nVersion: 1\n\nPackage: snapd\nStatus: install ok installed\nArchitecture: amd64\nVersion: 1\n");
            Write("var/lib/ntlike/run.sh", "x");
            Write("var/log/ntlike/results.json", """{"steps":[{"name":"010-a","title":"Créer les comptes","result":"ok","seconds":3},{"name":"020-b","title":"Copier","result":"failed","message":"plein","seconds":1}]}""");
            Write("var/log/installer.log", "mot : Secret-9876 fin");
            var preset = new Preset
            {
                System = PresetSystem.Linux,
                Linux = new LinuxOptions
                {
                    Identity = new LinuxIdentityOptions { HostName = "poste-1", Language = "fr_FR.utf8", TimeZone = "Europe/Paris", Accounts = [new LinuxAccount { Name = "admin", Administrator = true }, new LinuxAccount { Name = "eleve" }], RemoveAccounts = ["root"] },
                    Packages = new() { Install = ["vim", "curl=8.*", "@bureau"], Remove = ["snap*", "nano"] },
                    Services = new LinuxServiceOptions { Enable = ["a"], Disable = ["absent"] },
                },
            };
            using var root = new LinuxDirectoryRoot(folder.FullName);
            var reading = TrialLinuxChecks.Read(Plan(preset, build: "B1"), root, "Ubuntu", new Dictionary<string, string> { ["Mot de passe"] = "Secret-9876", ["Empreinte"] = "$6$abcdef" });
            Assert.True(reading.IsUnfinished);
            Assert.Equal(
            [
                "Failed Premier démarrage : pas fini",
                "Failed Copier : plein",
                "Failed Fuseau horaire : Europe/Berlin",
                "Failed eleve : absent",
                "Failed root : présent",
                "Failed curl : absent",
                "Failed snapd : présent",
                "Failed a : a.service désactivée",
                "Failed Mot de passe : présent : /var/log/installer.log",
            ], Lines(reading.Checks, TrialCheckState.Failed));
            Assert.Equal(["Right Image de cette construction : B1", "Right Système installé : Ubuntu", "Right Nom : poste-1", "Right Langue : fr_FR.UTF-8", "Right admin : administrateur", "Right Conforme au preset : 1 ajouté, 1 retiré"], Lines(reading.Checks, TrialCheckState.Right));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void LinuxStart_IsProvedByWhatItWrites()
    {
        static FakeLinuxRoot Image() => new FakeLinuxRoot().File("/etc/hostname", "poste").File("/var/log/wtmp").File("/var/log/journal/abc/system.journal", "ancien").File("/var/lib/systemd/random-seed", "graine");
        var before = TrialLinuxStart.Traces(Image());

        // Le disque est resté celui de l'image : GRUB ou le micrologiciel n'a rien lancé.
        Assert.False(TrialLinuxStart.HasStarted(TrialLinuxStart.Traces(Image()), before));
        Assert.False(TrialLinuxStart.HasStarted(TrialLinuxStart.Traces(Image().File("/etc/hostname", "autre")), before));
        Assert.True(TrialLinuxStart.HasStarted(TrialLinuxStart.Traces(Image().File("/var/log/journal/abc/system.journal", "ancien et nouveau")), before));
        Assert.True(TrialLinuxStart.HasStarted(TrialLinuxStart.Traces(Image().File("/var/lib/systemd/timers/stamp-apt-daily.timer")), before));

        // Après une installation, il n'y a pas d'avant ; la graine peut venir de l'installeur.
        Assert.False(TrialLinuxStart.HasStarted(TrialLinuxStart.Traces(new FakeLinuxRoot().File("/var/lib/systemd/random-seed", "graine").File("/var/log/wtmp")), null));
        Assert.True(TrialLinuxStart.HasStarted(TrialLinuxStart.Traces(new FakeLinuxRoot().File("/var/log/syslog", "Linux version")), null));
    }

    /// <summary>Un disque installé depuis l'image d'un autre preset : le nom attendu est celui du preset essayé, pas celui que l'image se donnait.</summary>
    [Fact]
    public void FixedNameOfTheTriedPreset_IsExpected_WhateverTheImageExpected()
    {
        var preset = TrialRunnerTests.Preset();
        preset.Unattend.ComputerName = "PC-AUTRE";
        var byRule = TrialRunnerTests.Preset();
        byRule.Unattend.ComputerNameMode = ComputerNameMode.Random;

        TrialCheck Name(Preset tried) => Assert.Single(TrialChecks.Windows(Plan(tried), TrialScenario.Normal, Facts()), c => c is { Section: "Nom et domaine", Name: "Nom" });

        Assert.Equal((TrialCheckState.Failed, "PC-AUTRE", "PC-ESSAI"), (Name(preset).State, Name(preset).Expected, Name(preset).Actual));
        Assert.Equal((TrialCheckState.Right, "PC-ESSAI"), (Name(byRule).State, Name(byRule).Expected));
    }

    private static IEnumerable<string> Lines(IEnumerable<TrialCheck> checks, TrialCheckState state) => checks.Where(c => c.State == state).Select(c => $"{c.State} {c.Name} : {c.Actual}");

    private static TrialFacts Facts() => new()
    {
        Name = "PC-ESSAI",
        Size = 80L << 30,
        Free = 40L << 30,
        Accounts = [new("admin", true, true)],
        Report = """{"format":1,"kind":"ntlike-computer","verdict":"right","name":{"current":"PC-ESSAI","expected":"PC-ESSAI"},"phases":[{"name":"PostSetup","seconds":60}]}""",
        Comparison = """{"kind":"ntlike-installed"}""",
    };

    private static TrialPlan Plan(Preset preset, string build = "") =>
        TrialPlanner.Create(new TrialRequest { Image = @"D:\poste.iso", Preset = preset, Build = build.Length == 0 ? null : new BuildJournal { Workspace = @"D:\NTLike", Id = build }, Layout = new WorkspaceLayout(@"D:\NTLike") }, new InMemoryPlanInputs().AddFile(@"D:\poste.iso", 1));

    private static TrialReport Trial(params (string Section, string Name, TrialCheckState State)[] checks) => new()
    {
        Id = "20261229-100000-ABCDEF",
        Started = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero),
        Image = new TrialImage { Path = @"D:\poste.iso" },
        Results = [new TrialResult { Checks = [.. checks.Select(c => new TrialCheck(c.Section, c.Name, c.State))] }],
    };
}
