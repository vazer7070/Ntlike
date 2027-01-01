using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Downloads.Updates;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Updates;

/// <summary>
/// Du catalogue au rapport de la construction, avec un catalogue et un DISM simulés : ce que chaque édition reçoit vraiment, et ce que le
/// rapport en dit.
/// </summary>
public sealed class UpdateAcceptanceTests : IDisposable
{
    private readonly CatalogSite _site = new();
    private readonly TempDirectory _directory = new();

    /// <summary>Paquets de chaque édition ; le DISM simulé y ajoute les siens.</summary>
    private readonly Dictionary<int, List<ImageCbsPackageInfo>> _images = [];

    /// <summary>Ajouts demandés à DISM : index monté, fichier.</summary>
    private readonly List<(int Index, string File)> _added = [];

    /// <summary>Édition pour laquelle DISM refuse la mise à jour cumulative (0x800F0922).</summary>
    private int _refusing;

    public void Dispose()
    {
        _site.Dispose();
        _directory.Dispose();
    }

    /// <summary>Deux éditions de même version et de même date, plus récentes que la mise à jour .NET : une seule l'a.</summary>
    [Fact]
    public async Task OfTwoImagesOfTheSameDate_OnlyTheOneWithoutThePackageReceivesIt()
    {
        Publish(1, "2025-12 Cumulative Update for .NET Framework 3.5 and 4.8.1 for Windows 11, version 25H2 for x64 (KB5072000)", "windows11.0-kb5072000-x64-ndp481_3.msu");
        _images[2] = [Package("Package_for_DotNetRollup_481", "10.0.9321.3", 5072000)];

        var (issues, report) = await BuildAsync(UpdateKind.DotNet, Image(1), Image(2));

        Assert.Contains(issues, i => i.Code == UpdateIssueCodes.OnlineUnverified && i.Message.Contains("KB5072000", StringComparison.Ordinal));
        Assert.DoesNotContain(issues, i => i.Code == UpdateIssueCodes.OnlineAlreadyThere);
        Assert.Equal([1], _added.Select(a => a.Index));
        Assert.Equal([(1, ReportStatus.Added), (2, ReportStatus.Info)], Lines(report, 5072000));
        Assert.StartsWith("Déjà présent, installé", Assert.Single(report.Entries(ReportStatus.Info), e => e.Name.Contains("KB5072000", StringComparison.Ordinal)).Detail);
    }

    /// <summary>Trois couples version et architecture dans une source, dont deux avec le même numéro d'article.</summary>
    [Fact]
    public async Task EveryEditionOfAMixedSource_ReceivesItsOwnUpdate_AndTheReportNamesIt()
    {
        const string client = "windows11.0-kb5072033-x64_1.msu", arm = "windows11.0-kb5072033-arm64_2.msu", server = "windows11.0-kb5072099-x64_3.msu";
        Publish(1, "2025-12 Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB5072033) (26200.7462)", client);
        Publish(2, "2025-12 Cumulative Update for Windows 11, version 25H2 for arm64-based Systems (KB5072033) (26200.7462)", arm);
        Publish(3, "2025-12 Cumulative Update for Microsoft server operating system version 24H2 for x64-based Systems (KB5072099) (26100.7462)", server);

        var (_, report) = await BuildAsync(
            UpdateKind.Cumulative, Image(1), Image(2, i => (i.Build, i.InstallationType, i.Name) = (26100, "Server", "Windows Server 2025")), Image(3, i => i.Architecture = ImageArchitecture.Arm64), Image(4));

        Assert.Equal([(1, client), (2, server), (3, arm), (4, client)], _added);
        Assert.Equal([(1, ReportStatus.Added), (3, ReportStatus.Added), (4, ReportStatus.Added)], Lines(report, 5072033));
        Assert.Equal([(2, ReportStatus.Added)], Lines(report, 5072099));

        // Ce que l'image contient à la fin est relu, édition par édition.
        var content = report.Entries(ReportStatus.Info).Where(e => e.Name == VerifyUpdatesAction.ContentName).ToDictionary(IndexOf, e => e.Detail!);
        Assert.Equal([1, 2, 3, 4], content.Keys.Order());
        Assert.All(content, c => Assert.Contains(c.Key == 2 ? "KB5072099" : "KB5072033", c.Value));
    }

    /// <summary>La deuxième édition refuse sa mise à jour : la construction s'arrête, et son rapport nomme l'étape, l'édition, la cause et le journal.</summary>
    [Fact]
    public async Task ARefusedUpdate_IsInTheReportWithItsEdition_ItsCauseAndTheLog()
    {
        Publish(1, "2025-12 Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB5072033) (26200.7462)", "windows11.0-kb5072033-x64_1.msu");
        _refusing = 2;

        var (_, report) = await BuildAsync(UpdateKind.Cumulative, Image(1), Image(2));

        Assert.Equal(BuildState.Failed, report.State);
        var step = Assert.Single(report.Steps, s => s.State == JournalStepState.Failed);
        Assert.Contains("KB5072033", step.Title);
        Assert.Contains("#2", step.Image);
        Assert.Contains("0x800F0922", step.Error);
        Assert.Contains("0x800F0922", report.Error);
        Assert.Equal(["../../Logs/construction.log"], report.Logs);
    }

    private static ImageCbsPackageInfo Package(string name, string version, int kb, string architecture = "amd64") =>
        new($"{name}~31bf3856ad364e35~{architecture}~~{version}") { State = 112, Kb = kb };

    private static WimImageInfo Image(int index, Action<WimImageInfo>? edit = null)
    {
        var image = TestContexts.Windows11Pro(index);
        (image.ServicePackBuild, image.Created) = (6584, new DateTime(2025, 12, 20));
        edit?.Invoke(image);
        return image;
    }

    private void Publish(int number, string title, string file) => _site.Updates.Add(new SiteUpdate(CatalogSite.Id(number), title, "12/9/2025") { Files = [(file, [(byte)number])] });

    private static int IndexOf(ReportEntry entry) => int.Parse(Regex.Match(entry.Image!, @"#(\d+)").Groups[1].Value, CultureInfo.InvariantCulture);

    private static List<(int Index, ReportStatus Status)> Lines(BuildReport report, int kb) =>
        [.. report.Sections.Single(s => s.Id == ReportSections.Updates).Entries.Where(e => e.Name.StartsWith($"KB{kb}", StringComparison.Ordinal)).Select(e => (IndexOf(e), e.Status)).Order()];

    /// <summary>Cherche, planifie et construit ; rend les messages de la recherche et le rapport écrit par la construction.</summary>
    private async Task<(IReadOnlyList<ValidationIssue> Issues, BuildReport Report)> BuildAsync(UpdateKind kind, params WimImageInfo[] images)
    {
        var preset = new Preset { Name = "Poste" };
        (preset.Updates.Online.Enabled, preset.Updates.Online.Kinds) = (true, [kind]);
        var request = TestContexts.WimRequest(indexes: [.. images.Select(i => i.Index)]);
        request.KnownImages = [.. images];
        var resolved = await new OnlineUpdateResolver(_site.CreateCatalog(_directory.Combine("catalogue")), _site.CreateDownloader()).ResolveAsync(preset, request, OnlineUpdateMode.Search);

        var inputs = new InMemoryPlanInputs().AddFile(request.SourcePath, 5L << 30);
        var files = new InMemoryFileSystem().AddFile(request.SourcePath, "wim");
        foreach (var path in resolved.Updates.SelectMany(u => u.Paths))
        {
            inputs.AddFile(path, 700L << 20);
            files.AddFile(path, "msu");
        }

        var plan = new PlanBuilder(inputs: inputs).Build(resolved.Preset, request);
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues.Select(i => i.Message)));
        var inventory = new PackagesOnly();
        var journal = BuildJournal.For(plan);
        var result = await new PlanExecutor(Dism(inventory, files), files, new FakeDismService(), registry: new InMemoryRegistryEditor(), services: new Inventory(inventory))
            .ExecuteAsync(plan, new ExecutionOptions { Journal = journal, LogFile = WinPath.Combine(plan.Layout.Root, "Logs", "construction.log") });

        Assert.True(result.Success == (_refusing == 0), result.Error + string.Concat(result.Steps.Select(s => "\n" + s.Error)));
        return (resolved.Issues, BuildReport.Parse(files.ReadAllText(WinPath.Combine(journal.Folder, BuildReportWriter.JsonName)))!);
    }

    /// <summary>DISM qui monte une édition et y range les paquets ajoutés, seul ou par le script d'une mise à jour .NET.</summary>
    private FakeProcessRunner Dism(PackagesOnly inventory, InMemoryFileSystem files)
    {
        var (mounted, folder) = (0, string.Empty);
        void Show() => inventory.ByFolder[Path.GetFileName(folder)] = [.. _images[mounted]];
        void Add(string path)
        {
            var file = UpdateClassifier.Classify(path, UpdateKind.Auto);
            _added.Add((mounted, file.FileName));
            _images[mounted].Add(Package(
                file.Kind == UpdateKind.DotNet ? "Package_for_DotNetRollup_481" : "Package_for_RollupFix",
                file.Kind == UpdateKind.DotNet ? "10.0.9321.3" : "26100.7462.1.5",
                file.KbNumber!.Value,
                file.Architecture == ImageArchitecture.Arm64 ? "arm64" : "amd64"));
            Show();
        }

        return new FakeProcessRunner()
            .OnAsync(r => r.Arguments.Contains("/Mount-Image", StringComparison.Ordinal), (request, _, _) =>
            {
                mounted = int.Parse(Regex.Match(request.Arguments, @"/Index:(\d+)").Groups[1].Value, CultureInfo.InvariantCulture);
                folder = Regex.Match(request.Arguments, "/MountDir:\"?([^\"]+)\"?").Groups[1].Value;
                _images.TryAdd(mounted, []);
                Show();
                return Task.FromResult(FakeProcessRunner.Ok());
            })
            .OnAsync(r => r.Arguments.Contains("/Add-Package", StringComparison.Ordinal), (request, _, _) =>
            {
                if (mounted == _refusing)
                {
                    return Task.FromResult(FakeProcessRunner.Exit(unchecked((int)0x800F0922)));
                }

                Add(Regex.Match(request.Arguments, "/PackagePath:\"([^\"]+)\"").Groups[1].Value);
                return Task.FromResult(FakeProcessRunner.Ok());
            })
            .OnAsync(r => ScriptOf(r).Contains("/Add-Package", StringComparison.Ordinal), (request, output, _) =>
            {
                var script = ScriptOf(request);
                foreach (var path in Regex.Matches(script, "/PackagePath:\"([^\"]+)\"").Select(m => m.Groups[1].Value).Distinct())
                {
                    Add(path);
                }

                // Le vrai script écrit la ligne « Added » de chaque mise à jour que DISM accepte.
                foreach (Match line in Regex.Matches(script, "Added = '([^\n]*?)'; Refused"))
                {
                    output?.Invoke(line.Groups[1].Value.Replace("''", "'", StringComparison.Ordinal));
                }

                return Task.FromResult(FakeProcessRunner.Ok());
            });

        string ScriptOf(ProcessRequest request) =>
            files.Files.Where(f => f.Key.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) && request.Arguments.Contains(f.Key, StringComparison.OrdinalIgnoreCase)).Select(f => f.Value.Content).FirstOrDefault() ?? string.Empty;
    }

    private sealed class Inventory(IImageInventory inventory) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType.IsInstanceOfType(inventory) ? inventory : null;
    }
}
