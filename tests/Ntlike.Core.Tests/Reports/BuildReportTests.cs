using System.Text.RegularExpressions;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.Serialization;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Linux;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Reports;

/// <summary>Rapport d'une construction : contenu, page, comparaison, inventaires.</summary>
public sealed partial class BuildReportTests
{
    private static readonly DateTimeOffset Date = new(2026, 12, 28, 14, 30, 0, TimeSpan.Zero);

    [Fact]
    public void The_report_says_what_was_asked_and_what_became_of_it()
    {
        var before = Snapshot(bytes: 20_000, "Microsoft.BingNews", "Microsoft.Tenace");
        var after = Snapshot(bytes: 12_000, "Microsoft.Tenace");
        after.Packages["Package_for_KB5000001~31bf~amd64~~1.0"] = "KB5000001";
        var report = BuildReport.From(
            Journal(
                Step("apps", new("components", ReportStatus.Removed, "Microsoft.BingNews"), new("components", ReportStatus.Removed, "Microsoft.Tenace"), new("components", ReportStatus.NotFound, "Absente*")),
                Step("maj", new ReportEntry("updates", ReportStatus.Added, "KB5000001"))),
            [ReportImages.Compare("Pro", before, after)]);

        Assert.Equal(["components", "updates"], report.Sections.Select(s => s.Id));
        Assert.Equal([ReportStatus.Removed, ReportStatus.Returned, ReportStatus.NotFound], report.Sections[0].Entries.Select(e => e.Status));
        Assert.Equal([(ReportStatus.Removed, "Microsoft.BingNews"), (ReportStatus.Added, "Package_for_KB5000001~31bf~amd64~~1.0")], report.Images[0].Differences.Select(d => (d.Status, d.Name)));
        Assert.Equal("KB5000001", report.Images[0].Differences[1].After);
    }

    [Fact]
    public void The_page_is_one_file_that_opens_anywhere()
    {
        var html = BuildReportHtml.Render(Full());

        Assert.StartsWith("<!DOCTYPE html>", html);
        foreach (var absent in new[] { "<script", "http:", "https:", "src=", "@import", "url(" })
        {
            Assert.DoesNotContain(absent, html, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var expected in new[] { "Poste &lt;élève&gt;", "KB5000001", "revenu", new string('a', 64), "0x800F0825", "../../Logs/2026.log" })
        {
            Assert.Contains(expected, html, StringComparison.Ordinal);
        }

        foreach (var tag in new[] { "table", "details", "h2", "tr", "td", "span", "dl" })
        {
            Assert.Equal(Regex.Count(html, $"<{tag}[ >]"), Regex.Count(html, $"</{tag}>"));
        }
    }

    [Fact]
    public void An_account_of_the_computer_is_not_named()
    {
        var report = Full();
        foreach (var text in new[] { report.ToJson(), BuildReportHtml.Render(report) })
        {
            Assert.DoesNotContain("m.dupont", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PC-ATELIER", text, StringComparison.Ordinal);
        }
    }

    /// <summary>Le rapport est écrit deux fois : dans le dossier de la construction, et à côté de l'ISO.</summary>
    [Theory]
    [InlineData(@"C:\NTLike\Output\poste.iso", "../Logs/a%20b.log")]
    [InlineData(@"C:\NTLike\poste.iso", "Logs/a%20b.log")]
    [InlineData(@"c:\Images\2026\poste.iso", "../../NTLike/Logs/a%20b.log")]
    [InlineData(@"D:\Images\poste.iso", null)]
    [InlineData(@"\\serveur\images\poste.iso", null)]
    public void The_links_to_the_logs_lead_to_them(string iso, string? link)
    {
        var files = new InMemoryFileSystem();
        var journal = Journal(Step("iso"));
        journal.Outputs = [new JournalOutput("ISO", iso, 1)];
        journal.Logs.Add(@"C:\NTLike\Logs\a b.log");
        var plan = new BuildPlan { Layout = new WorkspaceLayout(@"C:\NTLike"), PresetName = "Poste" };

        var beside = files.ReadAllText(BuildReportWriter.Write(files, plan, journal));

        Assert.Contains("href=\"../../Logs/a%20b.log\"", files.ReadAllText(WinPath.Combine(journal.Folder, BuildReportWriter.HtmlName)), StringComparison.Ordinal);
        Assert.Contains("a b.log", beside, StringComparison.Ordinal);
        Assert.Equal(link is null ? [] : [link], Regex.Matches(beside, "href=\"([^\"]*)\"").Select(m => m.Groups[1].Value));
    }

    /// <summary>L'image d'un support, traitée sur place : le rapport n'entre pas dans le support, qui peut devenir une ISO.</summary>
    [Theory]
    [InlineData(@"E:\support\sources\install.wim", @"E:\support\sources\boot.wim", @"C:\NTLike\Output")]
    [InlineData(@"E:\support\Sources\install.wim", @"E:\support\setup.exe", @"C:\NTLike\Output")]
    [InlineData(@"C:\Autre\Media\sources\install.esd", @"C:\Autre\Media\sources\setup.exe", @"C:\NTLike\Output")]
    [InlineData(@"E:\sources\install.wim", @"E:\sources\lisez-moi.txt", @"E:\sources")]
    [InlineData(@"E:\images\install.wim", @"E:\images\boot.wim", @"E:\images")]
    public void The_report_never_enters_a_media(string output, string other, string? expected)
    {
        var files = new InMemoryFileSystem();
        files.AddFile(output, "x");
        files.AddFile(other, "x");
        var journal = Journal(Step("image"));
        journal.Outputs = [new JournalOutput("Image d'installation", output, 1)];

        Assert.Equal(expected, Folder());

        // Une ISO hors du support garde le rapport près d'elle.
        journal.Outputs.Add(new JournalOutput("ISO", @"D:\ISO\poste.iso", 1));
        Assert.Equal(expected == @"C:\NTLike\Output" ? @"D:\ISO" : expected, Folder());

        string? Folder() => WinPath.GetDirectoryName(BuildReportWriter.Write(files, new BuildPlan { Layout = new WorkspaceLayout(@"C:\NTLike"), PresetName = "Poste" }, journal));
    }

    [Fact]
    public void A_log_kept_in_a_personal_folder_is_only_named()
    {
        var files = new InMemoryFileSystem();
        var journal = Journal(Step("iso"));
        journal.Outputs = [new JournalOutput("ISO", @"C:\Images\poste.iso", 1)];
        journal.Logs.Add(@"C:\Users\m.dupont\Journaux\2026.log");

        var beside = files.ReadAllText(BuildReportWriter.Write(files, new BuildPlan { Layout = new WorkspaceLayout(@"C:\NTLike"), PresetName = "Poste" }, journal));

        Assert.Contains("2026.log", beside, StringComparison.Ordinal);
        Assert.DoesNotContain("dupont", beside, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"Copie de C:\Users\Jean Dupont\Images\fond.jpg : accès refusé", @"Copie de C:\Users\…\Images\fond.jpg : accès refusé")]
    [InlineData(@"C:\Users\Jean d'Arc\a.txt", @"C:\Users\…\a.txt")]
    [InlineData(@"Dossier 'C:\Users\Jean Dupont' absent", @"Dossier 'C:\Users\…' absent")]
    [InlineData(@"C:\Users\m.dupont introuvable, voir D:\journal", @"C:\Users\… introuvable, voir D:\journal")]
    [InlineData("/home/marie dupont/iso et /srv/iso", "/home/…/iso et /srv/iso")]
    [InlineData("/home/marie et /srv/iso", "/home/… et /srv/iso")]
    [InlineData("C:\\Users\\marie\nautre ligne\\x", "C:\\Users\\…\nautre ligne\\x")]
    [InlineData(@"C:\Users\Public\Desktop\a.lnk", @"C:\Users\Public\Desktop\a.lnk")]
    public void An_account_with_a_space_is_hidden_whole(string text, string expected) => Assert.Equal(expected, BuildReport.Anonymous(text));

    /// <summary>Une mise à jour cumulative ajoutée en deux passes, ou trouvée déjà là par la seconde, n'a qu'une ligne par image.</summary>
    [Fact]
    public void An_update_has_one_line_per_image()
    {
        static ReportEntry Entry(ReportStatus status, string step, string image = "Pro", string? detail = null) => new("updates", status, "KB5072033") { StepId = step, Image = image, Detail = detail };
        var journal = Journal(
            Step("un", Entry(ReportStatus.Added, "un")),
            Step("deux", Entry(ReportStatus.Added, "deux"), Entry(ReportStatus.Info, "deux", detail: "Déjà présent, installé : KB5072033")),
            Step("trois", Entry(ReportStatus.Info, "trois", "Famille", "Déjà présent, installé : KB5072033")),
            Step("quatre", Entry(ReportStatus.Info, "quatre", "Famille", "Déjà présent, installé : KB5072033")));

        var entries = BuildReport.From(journal).Sections[0].Entries;

        Assert.Equal([("Pro", ReportStatus.Added), ("Famille", ReportStatus.Info)], entries.Select(e => (e.Image!, e.Status)));
    }

    /// <summary>L'image finale a une autre version que celle qui a été retirée : c'est la sienne qui est dite.</summary>
    [Fact]
    public void A_returned_app_has_the_version_of_the_final_image()
    {
        var after = Snapshot(1, "Microsoft.ZuneMusic", "Microsoft.Sans");
        (after.Apps["Microsoft.ZuneMusic"], after.Apps["Microsoft.Sans"]) = ("11.2511.8.0", string.Empty);
        var journal = Journal(Step(
            "apps",
            new("components", ReportStatus.Removed, "Microsoft.ZuneMusic_11.2502.2.0_neutral_~_8wekyb3d8bbwe"),
            new("components", ReportStatus.Removed, "Microsoft.Sans_1.0.0.0_neutral_~_8wekyb3d8bbwe"),
            new("components", ReportStatus.Removed, "Microsoft.Partie_1.0.0.0_neutral_~_8wekyb3d8bbwe")));

        var entries = BuildReport.From(journal, [ReportImages.Compare("Pro", null, after)]).Sections[0].Entries;

        Assert.Equal(
            [(ReportStatus.Returned, "Microsoft.ZuneMusic", "11.2511.8.0"), (ReportStatus.Returned, "Microsoft.Sans", null), (ReportStatus.Removed, "Microsoft.Partie_1.0.0.0_neutral_~_8wekyb3d8bbwe", null)],
            entries.Select(e => (e.Status, e.Name, e.Detail)));
    }

    [Fact]
    public void The_json_is_read_back()
    {
        var report = Full();
        Assert.Equal(report.ToJson(), BuildReport.Parse(report.ToJson())!.ToJson());
        var same = ReportComparison.Of(report, BuildReport.Parse(report.ToJson())!);
        Assert.Empty(same.Results.Concat(same.Entries).Concat(same.Images.SelectMany(i => i.Differences)));
        Assert.True(same.IsSame);
        Assert.Contains("\"Microsoft.Tenace\"", report.ToJson());
        Assert.True(BuildReport.Parse(report.ToJson())!.Images[0].Content!.Apps.ContainsKey("microsoft.tenace"));
        Assert.Null(BuildReport.Parse("{"));
        Assert.Null(BuildReport.Parse("""{ "format": 0, "id": "x" }"""));
    }

    [Fact]
    public void Two_reports_are_compared()
    {
        var a = Full();
        var b = BuildReport.From(
            Journal(Step("apps", new ReportEntry("components", ReportStatus.Removed, "Microsoft.Autre"))),
            [ReportImages.Compare("Pro", null, Snapshot(9_000, "Microsoft.Neuve"))]);

        var comparison = ReportComparison.Of(a, b);

        Assert.False(comparison.IsSame);
        Assert.Contains(comparison.Entries, d => d is { Kind: "Mises à jour", Status: ReportStatus.Removed, Name: "KB5000001", After: "non demandé" });
        Assert.Contains(comparison.Entries, d => d is { Kind: "Composants", Status: ReportStatus.Added, Name: "Microsoft.Autre" });
        Assert.Contains(comparison.Images[0].Differences, d => d is { Kind: "Applications", Status: ReportStatus.Added, Name: "Microsoft.Neuve" });
        Assert.Contains(comparison.Results, d => d.Name == "ISO" && d.After is null);
        Assert.Contains("Différentes", BuildReportHtml.Render(comparison));
    }

    [Theory]
    [InlineData("Package_for_KB5044033~31bf3856ad364e35~amd64~~26100.2605.1.9", "KB5044033")]
    [InlineData("Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.2605.1.9", "26100.2605.1.9")]
    [InlineData("Microsoft-Windows-Foundation-Package~31bf3856ad364e35~amd64~~10.0.26100.1", null)]
    public void An_update_is_named_by_its_number(string identity, string? expected) => Assert.Equal(expected, ImageSnapshot.KbOf(identity));

    [Fact]
    public async Task An_unreadable_part_of_the_image_is_said_and_the_rest_is_read()
    {
        var dism = new FakeDismService();
        dism.Appx.Add(new AppxPackageInfo { DisplayName = "Microsoft.BingNews", PackageName = "Microsoft.BingNews_1_x64", Version = "1.0" });

        var snapshot = await ImageSnapshot.ReadAsync("Pro", @"C:\Mount", dism, new Inventory());

        Assert.Equal("1.0", snapshot.Apps["microsoft.bingnews"]);
        Assert.Equal(["DiagTrack"], snapshot.Services.Keys);
        Assert.Equal(1234, snapshot.Bytes);
        Assert.Equal("tâches : ruche illisible", Assert.Single(snapshot.Problems));
    }

    [Theory]
    [InlineData(ResumePointKind.None)]
    [InlineData(ResumePointKind.Commit)]
    [InlineData(ResumePointKind.Copy)]
    public void The_resume_point_is_taken_after_the_updates(ResumePointKind kind)
    {
        var preset = new Preset { Name = "Poste", Updates = { Packages = [new() { Path = @"D:\maj\a.msu" }] }, Drivers = { Sources = [new() { Path = @"D:\pilotes" }] }, Build = { ResumePoint = kind } };
        var plan = new PlanBuilder(inputs: new InMemoryPlanInputs().AddText(@"D:\maj\a.msu", "x")).Build(preset, TestContexts.IsoRequest(6));
        var ids = plan.Steps.Select(s => StepFingerprint.Name(s.Id)).ToList();

        Assert.NotNull(plan.Steps[ids.IndexOf("install#6:commit")].Commits);
        var points = plan.Steps.Where(s => s.Commits is not null && !s.Id.StartsWith("install#6:commit:", StringComparison.Ordinal)).ToList();
        if (kind == ResumePointKind.None)
        {
            Assert.Empty(points);
            return;
        }

        var point = Assert.Single(points);
        Assert.Contains("/Commit-Image", Assert.IsType<RunProcessAction>(point.Actions[0]).Arguments);
        Assert.True(plan.Steps.ToList().FindLastIndex(s => s.Phase == PlanPhase.Updates) < plan.Steps.ToList().IndexOf(point));
        Assert.Equal(kind == ResumePointKind.Copy ? 1 : 0, point.Actions.OfType<CopyAction>().Count());
        Assert.Equal(kind == ResumePointKind.Copy, ids.Contains("install#6:resume-point.release"));
    }

    /// <summary>La reprise compare le plan recalculé au journal : il doit être le même pour un preset inchangé.</summary>
    [Fact]
    public void The_same_preset_gives_the_same_fingerprints()
    {
        foreach (var template in PresetTemplates.List())
        {
            Assert.Equal(Prints(), Prints());

            List<(string, string)> Prints()
            {
                var preset = PresetTemplates.Create(template.Id, Date);
                var request = preset.System == PresetSystem.Linux
                    ? new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = LinuxStepTrial.Image, Timestamp = Date }
                    : TestContexts.IsoRequest(6);
                return [.. new PlanBuilder().Build(preset, request).Steps.Select(s => (s.Id, StepFingerprint.Of(s)))];
            }
        }
    }

    /// <summary>Une construction entière, avec des échecs : le rapport nomme chaque demande, et aucun secret n'y est.</summary>
    [Fact]
    public async Task A_whole_build_writes_its_report()
    {
        var preset = new Preset
        {
            Name = "Poste",
            Components = { RemoveAppx = ["Microsoft.BingNews", "Absente"] },
            Services = { Changes = [new() { Name = "DiagTrack", StartMode = ServiceStartMode.Disabled }] },
            Registry = { Tweaks = ["shell.show-file-extensions"], Operations = [new() { Key = @"HKLM\SOFTWARE\Essai", Name = "Valeur", Type = RegistryValueType.String, Data = "Secret-42" }] },
            PostSetup = { Software = [new() { Name = "Outil", Kind = SoftwareKind.Msi, Source = @"D:\logiciels\outil.msi" }], Scripts = [new() { Name = "Fin", Content = "Write-Output fini" }] },
        };
        var files = new InMemoryFileSystem();
        files.AddFile(@"D:\logiciels\outil.msi", "x");
        var plan = new PlanBuilder(inputs: new InMemoryPlanInputs().AddText(@"D:\logiciels\outil.msi", "x")).Build(preset, TestContexts.WimRequest(indexes: 6));
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        var dism = new FakeDismService();
        dism.Appx.Add(new AppxPackageInfo { DisplayName = "Microsoft.BingNews", PackageName = "Microsoft.BingNews_1_x64" });
        var journal = BuildJournal.For(plan);

        var result = await new PlanExecutor(new FakeProcessRunner(), files, dism, registry: new InMemoryRegistryEditor()).ExecuteAsync(plan, new ExecutionOptions { Journal = journal, SensitiveValues = ["Secret-42"] });

        Assert.True(result.Success, result.Error + string.Concat(result.Steps.Select(s => "\n" + s.Error)));
        var report = BuildReport.Parse(files.ReadAllText(WinPath.Combine(journal.Folder, BuildReportWriter.JsonName)))!;
        var lines = report.Sections.SelectMany(s => s.Entries.Select(e => $"{s.Id} {e.Status} {e.Name}")).ToList();
        foreach (var expected in new[]
        {
            "components Returned Microsoft.BingNews", "components NotFound Absente", "services Changed DiagTrack", "settings Changed HKLM\\SOFTWARE\\Essai : Valeur",
            "settings Changed Afficher les extensions de fichiers", "software Added Outil", "commands Added Fin",
        })
        {
            Assert.Contains(expected, lines);
        }

        Assert.DoesNotContain(lines, l => l.Contains("Post-installation", StringComparison.Ordinal) || l.Contains("identité", StringComparison.Ordinal));
        Assert.DoesNotContain(files.Files.Where(f => f.Key.Contains("rapport", StringComparison.Ordinal)), f => f.Value.Content.Contains("Secret-42", StringComparison.Ordinal));
        Assert.Equal(result.ReportFile, files.Files.Keys.Single(f => f.EndsWith("Poste.rapport.html", StringComparison.Ordinal)));
    }

    /// <summary>L'inventaire et le contrôle des fonctions protégées se suivent : DISM met huit secondes par liste.</summary>
    [Fact]
    public async Task The_lists_of_an_unchanged_image_are_read_once()
    {
        var preset = new Preset { Name = "Poste", Components = { RemoveAppx = ["Microsoft.BingNews"], Protect = [.. ProtectionCatalog.Default.Entries.Select(f => f.Id)] } };
        var plan = new PlanBuilder().Build(preset, TestContexts.WimRequest(indexes: 6));
        var dism = new FakeDismService();
        dism.Appx.Add(new AppxPackageInfo { DisplayName = "Microsoft.BingNews", PackageName = "Microsoft.BingNews_1_x64" });
        dism.Capabilities.Add(new CapabilityInfo { Name = "OpenSSH.Client~~~~0.0.1.0", State = InstallState.Installed });
        dism.Features.Add(new FeatureInfo { Name = "NetFx3", State = FeatureState.Enabled });
        var runner = new FakeProcessRunner().OnAsync(r => r.Arguments.Contains("/Remove-ProvisionedAppxPackage", StringComparison.Ordinal), (_, _, _) =>
        {
            dism.Appx.Clear();
            dism.Capabilities.Clear();
            return Task.FromResult(FakeProcessRunner.Ok());
        });
        var files = new InMemoryFileSystem();
        var journal = BuildJournal.For(plan);

        var result = await new PlanExecutor(runner, files, dism, registry: new InMemoryRegistryEditor()).ExecuteAsync(plan, new ExecutionOptions { Journal = journal });

        // Avant les retraits, puis dans l'image terminée.
        Assert.True(result.Success, result.Error);
        Assert.Equal(2, dism.Calls.Count(c => c.StartsWith("capabilities ", StringComparison.Ordinal)));
        Assert.Equal(2, dism.Calls.Count(c => c.StartsWith("features ", StringComparison.Ordinal)));
        ImageSnapshot Inventory(bool isAfter) => NtlikeJson.Deserialize<ImageSnapshot>(files.ReadAllText(ImageSnapshotPlanner.File(journal.Folder, 6, isAfter)))!;
        Assert.Equal(["Microsoft.BingNews", "OpenSSH.Client~~~~0.0.1.0", "NetFx3"], [.. Inventory(false).Apps.Keys, .. Inventory(false).Capabilities.Keys, .. Inventory(false).Features.Keys]);
        Assert.Equal(["NetFx3"], [.. Inventory(true).Apps.Keys, .. Inventory(true).Capabilities.Keys, .. Inventory(true).Features.Keys]);
    }

    private static BuildReport Full()
    {
        var journal = Journal(
            Step("apps", new("components", ReportStatus.Removed, "Microsoft.Tenace"), new("components", ReportStatus.Refused, "Microsoft.Refusée") { Detail = @"0x800F0825 (C:\Users\m.dupont\image)" }),
            Step("maj", new ReportEntry("updates", ReportStatus.Added, "KB5000001")));
        journal.Steps[1].Warnings.Add(@"Fichier C:\Users\M.Dupont\Desktop\a.msu lent");
        journal.Error = @"Copie de D:\Users\m.dupont\x impossible";
        journal.Outputs = [new JournalOutput("ISO", @"C:\Users\m.dupont\sortie.iso", 5_000_000, new string('a', 64))];
        journal.Logs.Add(@"C:\NTLike\Logs\2026.log");
        return BuildReport.From(journal, [ReportImages.Compare("Pro", Snapshot(20_000, "Microsoft.Tenace"), Snapshot(12_000, "Microsoft.Tenace"))]);
    }

    private static BuildJournal Journal(params JournalStep[] steps) => new()
    {
        Id = "20261228-143000-abcdef",
        Preset = "Poste <élève>",
        Machine = "PC-ATELIER",
        Workspace = @"C:\NTLike",
        PlanDate = Date,
        Started = Date,
        Updated = Date.AddMinutes(42),
        Seconds = 2520,
        State = BuildState.Succeeded,
        Sources = [new JournalFile(@"C:\Users\m.dupont\Downloads\source.iso", 6_000_000, Date)],
        Editions = ["Windows 11 Pro"],
        Steps = [.. steps],
    };

    private static JournalStep Step(string id, params ReportEntry[] entries) => new()
    {
        Id = id,
        Title = "Étape " + id,
        Fingerprint = "x",
        State = JournalStepState.Succeeded,
        Seconds = 12,
        Report = [.. entries.Select(e => e with { Image = e.Image ?? "Pro", StepId = id })],
    };

    private static ImageSnapshot Snapshot(long bytes, params string[] apps)
    {
        var snapshot = new ImageSnapshot("Pro") { Bytes = bytes };
        foreach (var app in apps)
        {
            snapshot.Apps[app] = "1.0";
        }

        return snapshot;
    }

    private sealed class Inventory : IImageInventory
    {
        public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ImageServiceInfo>>([new ImageServiceInfo("DiagTrack")]);

        public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new IOException("ruche illisible");

        public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageSystemAppInfo>>([]);

        public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageCbsPackageInfo>>([]);

        public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageDriverInfo>>([]);

        public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => Task.FromResult(1234L);

        public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
