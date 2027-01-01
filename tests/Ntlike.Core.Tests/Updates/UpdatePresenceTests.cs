using System.Text;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Deployment.Fog;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Updates;

/// <summary>Présence d'une mise à jour avant son ajout, paquets extraits gardés, relecture après l'intégration.</summary>
public sealed class UpdatePresenceTests : IDisposable
{
    private const string Token = "~31bf3856ad364e35~amd64~~";

    private static readonly ImageCbsPackageInfo Cumulative = new($"Package_for_RollupFix{Token}26100.6584.1.20") { State = 112, Kb = 5065426 };
    private static readonly ImageCbsPackageInfo Stack = new($"Package_for_ServicingStack_5074{Token}26100.5074.1.7") { State = 112, Kb = 5064531 };

    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [CabinetFact]
    public async Task APackageTheImageHas_IsNotAddedAgain()
    {
        var file = Save("windows11.0-kb5065426-x64.cab", RealFiles.Package("Package_for_RollupFix", "26100.6584.1.20", "KB5065426"));
        var context = new RealContext(new PackagesOnly(Cumulative, Stack), Cache());

        Assert.Null(await Guard(file).PrepareAsync(Action(file), context, default));

        var entry = Assert.Single(context.Entries);
        Assert.Equal((ReportStatus.Info, "KB5065426 (mise à jour cumulative)"), (entry.Status, entry.Name));
        Assert.StartsWith("Déjà présent, installé", entry.Detail);
    }

    [CabinetFact]
    public async Task ANewerPackage_IsAddedFromItsExtractedFolder_AndTheNextEditionReusesIt()
    {
        var file = Save("windows11.0-kb5072033-x64.cab", RealFiles.Package("Package_for_RollupFix", "26100.7462.1.5", "KB5072033"));
        var cache = Cache();
        var runner = new Counter();
        var context = new RealContext(new PackagesOnly(Cumulative), cache) { Processes = runner };

        var first = Assert.IsType<RunProcessAction>(await Guard(file).PrepareAsync(Action(file), context, default));
        var second = Assert.IsType<RunProcessAction>(await Guard(file).PrepareAsync(Action(file), context, default));

        Assert.Equal(first.Arguments, second.Arguments);
        Assert.Contains(cache.Folder, first.Arguments);
        Assert.Equal(1, runner.Count);
        Assert.True(cache.Size > 0);
        Assert.True(cache.Clear() > 0);
        Assert.Equal(0, cache.Size);
    }

    [CabinetFact]
    public async Task AFileOfTwoPackages_OnlyAddsTheMissingOne()
    {
        var combined = RealFiles.Cabinet(
            ("SSU-26100.5074-x64.cab", RealFiles.Package("Package_for_ServicingStack_5074", "26100.5074.1.7", "KB5064531")),
            ("Windows11.0-KB5072033-x64.cab", RealFiles.Package("Package_for_RollupFix", "26100.7462.1.5", "KB5072033")));
        var file = Save("windows11.0-kb5072033-x64.msu", combined);

        var all = Assert.IsType<PowerShellAction>(await Guard(file).PrepareAsync(Action(file), new RealContext(new PackagesOnly(), Cache()), default));
        var one = Assert.IsType<RunProcessAction>(await Guard(file).PrepareAsync(Action(file), new RealContext(new PackagesOnly(Cumulative, Stack), Cache()), default));

        Assert.True(all.Script.IndexOf("/1", StringComparison.Ordinal) is > 0 and var stack && stack < all.Script.IndexOf("/2", StringComparison.Ordinal) || OperatingSystem.IsWindows());
        Assert.EndsWith("2\"", one.Arguments);
    }

    private string Combined() => Save("windows10.0-kb5066791-x64.msu", RealFiles.Cabinet(
        ("SSU-19041.6456-x64.cab", RealFiles.Package("Package_for_ServicingStack_6456", "19041.6456.1.0", "KB5066791")),
        ("Windows10.0-KB5066791-x64.cab", RealFiles.Package("Package_for_RollupFix", "19041.6456.1.11", "KB5066791"))));

    [CabinetFact]
    public async Task TheRecoveryImage_OnlyGetsTheServicingStack()
    {
        static UpdatePackageGuard Recovery(string path) => new("/image", [new PackageCall(Info(path) with { Kind = UpdateKind.ServicingStack }, Arguments(path))]);
        var cache = Cache();
        var file = Combined();
        var stack = Assert.IsType<RunProcessAction>(await Recovery(file).PrepareAsync(Action(file), new RealContext(new PackagesOnly(), cache), default));
        Assert.EndsWith("1\"", stack.Arguments);

        // Sans pile reconnue, DISM reçoit le fichier d'origine.
        var alone = Save("windows10.0-kb5066792-x64.cab", RealFiles.Package("Package_for_RollupFix", "19041.6500.1.1", "KB5066792"));
        var action = Action(alone);
        Assert.Same(action, await Recovery(alone).PrepareAsync(action, new RealContext(new PackagesOnly(), cache), default));
    }

    /// <summary>Un .msu différentiel est une image WIM (Windows 11 24H2 et ultérieurs) ou un cabinet : la pile de maintenance que WinRE a déjà y est reconnue.</summary>
    [CabinetTheory]
    [InlineData("wim", "26100.5074.1.7", false)]
    [InlineData("wim", "26100.7010.1.3", true)]
    [InlineData("cabinet", "26100.5074.1.7", false)]
    [InlineData("cabinet", "26100.7010.1.3", true)]
    public async Task TheRecoveryImage_KeepsTheServicingStackOfADifferentialPackage(string container, string version, bool added)
    {
        (string, byte[])[] content =
        [
            ("DesktopDeployment.cab", RealFiles.Cabinet(("a.txt", "a"u8.ToArray()), ("b.txt", "b"u8.ToArray()))),
            ("SSU-26100-x64.cab", RealFiles.Package("Package_for_ServicingStack_1", version, "KB5072033")),
            ("Windows11.0-KB5072033-x64.psf", "différences"u8.ToArray()),
        ];
        var file = container == "wim"
            ? new TestWim().Image("Update", "26100.7462", content).Save(Path.Combine(_directory.FullName, "windows11.0-kb5072033-x64.msu"))
            : Save("windows11.0-kb5072033-x64.msu", RealFiles.Cabinet(content));
        var guard = new UpdatePackageGuard("/image", [new PackageCall(Info(file) with { Kind = UpdateKind.ServicingStack }, Arguments(file))]);
        var cache = Cache();
        var context = new RealContext(new PackagesOnly(Stack), cache);
        var action = Action(file);

        // Ni copie dans un dossier à part, ni ajout.
        var copy = new RealContext(new PackagesOnly(Stack), cache);
        Assert.Equal(added, await (guard with { IsPreparation = true }).PrepareAsync(action, copy, default) is not null);
        Assert.Empty(copy.Entries);
        Assert.Same(added ? action : null, await guard.PrepareAsync(action, context, default));

        Assert.Equal(added ? [] : ["KB5072033 (pile de maintenance)"], context.Entries.Select(e => e.Name));
        Assert.All(context.Entries, e => Assert.StartsWith("Déjà présent, installé", e.Detail));

        // Rien n'en est gardé ; la réponse d'un cabinet l'est, avec son empreinte.
        var kept = Directory.Exists(cache.Folder) ? Directory.EnumerateFileSystemEntries(cache.Folder, "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToList() : [];
        Assert.Equal(container == "wim" ? 0 : 2, kept.Count);
        Assert.DoesNotContain(kept, f => f!.EndsWith(".mum", StringComparison.Ordinal) || f.EndsWith(".psf", StringComparison.Ordinal));
    }

    /// <summary>Le vrai script, avec un DISM simulé : la pile de maintenance seule ne fait pas une mise à jour cumulative.</summary>
    [UnixPowerShellFact]
    public async Task ACumulativeThatDoesNotApply_IsNotReportedAsAdded()
    {
        if (OperatingSystem.IsWindows() || !RealFiles.CanExtract)
        {
            return;
        }

        var dism = Path.Combine(_directory.FullName, "dism");
        string Script(string text)
        {
            File.WriteAllText(dism, "#!/bin/sh\n" + text + "\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(dism, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            return dism;
        }

        // Un code de sortie d'Unix n'a qu'un octet : 0x1E tient lieu de 0x800F081E.
        var file = Combined();
        var guard = Guard(file);
        var action = Action(file) with { FileName = Script("case \"$*\" in */2) exit 30;; esac") };
        var prepared = Assert.IsType<PowerShellAction>(await guard.PrepareAsync(action, new RealContext(new PackagesOnly(), Cache()), default));
        var script = prepared.Script.Replace(UpdatePlanner.PackageNotApplicable.ToString(System.Globalization.CultureInfo.InvariantCulture), "30", StringComparison.Ordinal);

        var refused = PwshRunner.Run(script);
        Assert.Equal(30, refused.ExitCode);
        Assert.DoesNotContain("\"added\"", refused.Output);
        Script("exit 0");
        var added = PwshRunner.Run(script);
        Assert.True(added.Succeeded, added.Output);
        Assert.Contains("\"added\"", added.Output);

        // La pile de maintenance déjà remplacée n'empêche rien.
        Script("case \"$*\" in */1) exit 30;; esac");
        var main = PwshRunner.Run(script);
        Assert.True(main.Succeeded, main.Output);
        Assert.Contains("\"added\"", main.Output);

        // Le contrôle final le voit aussi, d'après l'identité lue dans le fichier.
        var verify = new VerifyUpdatesAction("install.wim #1", _directory.FullName, [Info(file)]);
        var old = new ImageCbsPackageInfo($"Package_for_RollupFix{Token}19041.1.1.1") { State = 112 };
        var context = new RealContext(new PackagesOnly(old), Cache());
        await verify.RunAsync(context, default);
        Assert.Contains("absent de l'image", Assert.Single(context.Warnings));
        context = new RealContext(new PackagesOnly(old, new ImageCbsPackageInfo($"Package_for_RollupFix{Token}19041.6456.1.11") { State = 112 }), Cache());
        await verify.RunAsync(context, default);
        Assert.Empty(context.Warnings);
    }

    /// <summary>Windows installé : le script dit s'il a ajouté une langue prise dans un support.</summary>
    [CabinetTheory]
    [InlineData("26100.6584.1.20", "5065426", true, true)]
    [InlineData("26100.6584.1.20", "5065426", false, false)]
    [InlineData("26100.5074.1.1", "5064081", true, false)]
    public async Task AfterAnAddedLanguage_OnlyTheSameCumulativeIsAddedAgain(string version, string kb, bool added, bool again)
    {
        var file = Save($"windows11.0-kb{kb}-x64.cab", RealFiles.Package("Package_for_RollupFix", version, "KB" + kb));
        var marker = Path.Combine(_directory.FullName, "ajouts");
        if (added)
        {
            File.WriteAllText(marker, string.Empty);
        }

        var context = new RealContext(new PackagesOnly(Cumulative, Stack), Cache());
        var action = await (Guard(file) with { AddedMarker = marker }).PrepareAsync(Action(file), context, default);

        Assert.Equal(again, action is not null);
        Assert.Equal(added && !again, context.Warnings.Count > 0);
    }

    [CabinetFact]
    public async Task AfterALanguage_TheSamePackageIsAddedAgain()
    {
        var file = Save("windows11.0-kb5065426-x64.cab", RealFiles.Package("Package_for_RollupFix", "26100.6584.1.20", "KB5065426"));
        var again = Guard(file) with { CanSkip = false };
        Assert.NotNull(await again.PrepareAsync(Action(file), new RealContext(new PackagesOnly(Cumulative), Cache()), default));
    }

    [Fact]
    public async Task ADifferentialOrUnreadableFile_IsGivenToDismAsItIs()
    {
        var file = Save("windows11.0-kb5072033-x64.msu", "MSWIM"u8.ToArray());
        var action = Action(file);
        Assert.Same(action, await Guard(file).PrepareAsync(action, new RealContext(new PackagesOnly(Cumulative), Cache()), default));
    }

    [Fact]
    public async Task ARefusal_IsTold_AndAnImageWithoutStoreProvesNothing()
    {
        var file = Save("windows11.0-kb5072033-x64.msu", "MSWIM"u8.ToArray());
        var context = new RealContext();
        var guard = Guard(file) with { MountDirectory = _directory.FullName };
        Assert.NotNull(await guard.PrepareAsync(Action(file), context, default));
        guard.Failed(Action(file), "0x800F081E", context);
        guard.Succeeded(Action(file), context);
        Assert.Equal([ReportStatus.Refused, ReportStatus.Added], context.Entries.Select(e => e.Status));
        Assert.Equal("0x800F081E", context.Entries[0].Detail);
    }

    [Fact]
    public void TheCache_ForgetsWhatIsOldThenWhatIsTooBig()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));
        var cache = new PackageCache(Path.Combine(_directory.FullName, "cache"), limit: 1500, time);
        foreach (var (name, days) in new[] { ("a", 100), ("b", 5), ("c", 1) })
        {
            var folder = Directory.CreateDirectory(Path.Combine(cache.Folder, new string(name[0], 64))).FullName;
            File.WriteAllText(Path.Combine(folder, "ntlike-paquet.json"), $$"""{"file":"{{name}}.cab","bytes":1000,"used":"{{time.GetUtcNow().AddDays(-days):O}}","packages":[{"folder":"0","identity":"x~y~z~~1.0.0.0"}]}""");
        }

        Assert.Equal(3000, cache.Size);
        Assert.Equal(2000, cache.Clean());
        Assert.Equal(1000, cache.Size);
        Assert.True(Directory.Exists(Path.Combine(cache.Folder, new string('c', 64))));
    }

    [CabinetFact]
    public async Task AnExtraction_CleansTheCache_ButNotWhatThisBuildUses()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));
        var cache = new PackageCache(Path.Combine(_directory.FullName, "cache"), limit: 1, time);
        async Task<string> Expand(string kb, string revision) => Path.GetDirectoryName(Assert.Single((await cache.ExpandAsync(
            Save($"windows11.0-kb{kb}-x64.cab", RealFiles.Package("Package_for_RollupFix", revision, "KB" + kb)), new ExpandRunner(), DefaultToolLocator.Instance))!).Path)!;

        var november = await Expand("5065426", "26100.6584.1.20");
        time.Advance(TimeSpan.FromDays(30));
        var december = await Expand("5072033", "26100.7462.1.5");
        Assert.False(Directory.Exists(november));
        var other = await Expand("5080001", "26100.8000.1.1");
        Assert.True(Directory.Exists(december) && Directory.Exists(other));

        // Servir de nouveau suffit à être gardé.
        time.Advance(TimeSpan.FromDays(3));
        await Expand("5072033", "26100.7462.1.5");
        await Expand("5090001", "26100.9000.1.1");
        Assert.True(Directory.Exists(december));
        Assert.False(Directory.Exists(other));
    }

    /// <summary>Windows 10 et Server : le cabinet de la mise à jour n'a que son manifeste, et d'autres cabinets qui en ont les fichiers.</summary>
    [CabinetFact]
    public async Task ACumulativeMadeOfCabinets_IsExpandedToItsFiles()
    {
        byte[] Rollup(byte[] files) => RealFiles.Cabinet(
            ("update.mum", Encoding.UTF8.GetBytes(InstalledUpdateTests.Manifest("<package identifier=\"KB5066791\"/>", string.Empty, "19041.6456.1.11", "Package_for_RollupFix"))),
            ("cabinet.cablist.ini", "[cabinets]"u8.ToArray()),
            ("Cab_1_for_KB5066791.cab", files));
        var file = Save("windows10.0-kb5066791-x64.msu", RealFiles.Cabinet(
            ("SSU-19041.6456-x64.cab", RealFiles.Package("Package_for_ServicingStack_6456", "19041.6456.1.0", "KB5066791")),
            ("Windows10.0-KB5066791-x64.cab", Rollup(RealFiles.Cabinet(("amd64_windows.manifest", "manifeste"u8.ToArray()))))));
        var cache = Cache();

        var packages = (await cache.ExpandAsync(file, new ExpandRunner(), DefaultToolLocator.Instance))!;
        Assert.Equal(2, packages.Count);
        Assert.Equal(["amd64_windows.manifest", "update.mum"], Directory.EnumerateFiles(packages[1].Path).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        // Un cabinet illisible : rien n'est gardé, le fichier d'origine est ajouté.
        var broken = Save("windows10.0-kb5066792-x64.msu", RealFiles.Cabinet(("Windows10.0-KB5066792-x64.cab", Rollup("abîmé"u8.ToArray()))));
        var context = new RealContext(new PackagesOnly(), cache);
        var action = Action(broken);
        Assert.Same(action, await Guard(broken).PrepareAsync(action, context, default));
        Assert.Contains("Le fichier d'origine est ajouté.", Assert.Single(context.Messages));
        Assert.Single(Directory.EnumerateDirectories(cache.Folder));
    }

    [Fact]
    public void TheVersionOfAProgram_IsReadWithoutWindows()
    {
        Assert.Equal(new Version(10, 0, 26100, 5074), PeVersion.Read(new MemoryStream(RealFiles.Program("10.0.26100.5074"))));
        Assert.Null(PeVersion.Read(new MemoryStream("texte"u8.ToArray())));
        var assembly = typeof(PeVersion).Assembly;
        Assert.Equal(System.Diagnostics.FileVersionInfo.GetVersionInfo(assembly.Location).FileVersion, PeVersion.Read(assembly.Location)?.ToString());
    }

    /// <summary>Le moteur de l'antivirus contient les bibliothèques qu'il imite, avec leur version (10.0.10126.0) avant la sienne.</summary>
    [Fact]
    public void TheVersionOfAProgram_IsNotThatOfAnotherOneInside()
    {
        var content = File.ReadAllBytes(typeof(PeVersion).Assembly.Location);
        var own = PeVersion.Read(new MemoryStream(content));
        RealFiles.Program("10.0.10126.0").AsSpan(94).CopyTo(content.AsSpan(4096));

        Assert.NotNull(own);
        Assert.Equal(own, PeVersion.Read(new MemoryStream(content)));

        // Fichier coupé avant ses ressources : ce qui s'y trouve encore est donné.
        Assert.Equal(new Version(10, 0, 10126, 0), PeVersion.Read(new MemoryStream(content[..8192])));
    }

    [Fact]
    public void SetupFiles_OnlyReplaceOlderOnes()
    {
        var update = Path.Combine(_directory.FullName, "maj");
        var sources = Path.Combine(_directory.FullName, "sources");
        RealFiles.Write(update, "setup.exe", RealFiles.Program("10.0.26100.5000"));
        RealFiles.Write(update, "appraiser.dll", RealFiles.Program("10.0.26100.4000"));
        RealFiles.Write(update, @"fr-fr\setup.exe.mui", "nouveau"u8.ToArray());
        RealFiles.Write(update, "same.txt", "pareil"u8.ToArray());
        RealFiles.Write(sources, "Setup.exe", RealFiles.Program("10.0.26100.1"));
        var newer = RealFiles.Write(sources, "appraiser.dll", RealFiles.Program("10.0.26100.7000"));
        RealFiles.Write(sources, "same.txt", "pareil"u8.ToArray());

        var (copied, kept) = SetupFilesGuard.CopyNewer(update, sources);

        Assert.Equal(["fr-fr/setup.exe.mui", "setup.exe"], copied.Select(c => c.Replace('\\', '/')));
        Assert.Equal(["appraiser.dll", "same.txt"], kept);
        Assert.Equal(new Version(10, 0, 26100, 7000), PeVersion.Read(newer));
        Assert.Equal(new Version(10, 0, 26100, 5000), PeVersion.Read(Path.Combine(sources, "Setup.exe")));
    }

    [CabinetFact]
    public async Task ASetupUpdate_SaysWhatItReplaced()
    {
        var file = Save("windows11.0-kb5070000-x64.cab", RealFiles.Cabinet(("setup.exe", RealFiles.Program("10.0.26100.5000"))));
        var sources = Directory.CreateDirectory(Path.Combine(_directory.FullName, "sources")).FullName;
        var guard = new SetupFilesGuard(Info(file) with { Kind = UpdateKind.SetupDynamicUpdate }, sources, Path.Combine(_directory.FullName, "temp"));
        var context = new RealContext();
        var expand = new RunProcessAction("expand.exe", $"\"{file}\" -F:* \"{sources}\"");

        Assert.Null(await guard.PrepareAsync(expand, context, default));
        Assert.Null(await guard.PrepareAsync(expand, context, default));

        Assert.Equal([ReportStatus.Added, ReportStatus.Info], context.Entries.Select(e => e.Status));
        Assert.True(File.Exists(Path.Combine(sources, "setup.exe")));
        Assert.False(Directory.Exists(guard.Temporary));
    }

    [Fact]
    public async Task Verification_NamesWhatIsMissing()
    {
        UpdateFileInfo Expected(string name, UpdateKind kind) => UpdateClassifier.Classify(@"D:\MAJ\" + name, kind);
        var action = new VerifyUpdatesAction("install.wim #1", _directory.FullName, [
            Expected("windows11.0-kb5065426-x64.msu", UpdateKind.Cumulative), Expected("windows11.0-kb5064401-x64-ndp481.msu", UpdateKind.DotNet)]);
        var context = new RealContext(new PackagesOnly(Cumulative, Stack));

        await action.RunAsync(context, default);

        Assert.Equal("KB5064401 (mise à jour .NET Framework) : absent de l'image après l'intégration.", Assert.Single(context.Warnings));
        Assert.Contains("KB5065426 (mise à jour cumulative) 26100.6584.1.20, installé", context.Entries[0].Detail);
        Assert.Equal(ReportStatus.NotFound, context.Entries[1].Status);
        Assert.Equal(6584, (await action.ReadAsync(new PackagesOnly(Cumulative))).Revision);
    }

    /// <summary>Fichier donné à la main, dont NTLike ne lit pas l'identité : DISM l'accepte, et l'image reste à sa version d'avant.</summary>
    [Theory]
    [InlineData(6584, "26100.6584.1.20", 5065426, true)]
    [InlineData(null, "26100.6584.1.20", 5065426, false)] // Révision d'avant inconnue.
    [InlineData(6584, "26100.6584.1.20", null, false)] // Le paquet installé n'a pas de numéro : il peut être celui du fichier.
    [InlineData(6584, "26100.7462.1.5", 5072033, false)] // Ajoutée.
    [InlineData(6584, "26100.7623.1.2", 5074109, false)] // Remplacée par une plus récente du même preset.
    [InlineData(7623, "26100.7623.1.2", 5074109, false)] // L'image était déjà plus récente.
    public async Task ACumulativeGivenByHandThatChangesNothing_IsMissing(int? before, string version, int? kb, bool isMissing)
    {
        var file = Save("windows11.0-kb5072033-x64.msu", "MSWIM"u8.ToArray());
        var action = new VerifyUpdatesAction("install.wim #1", _directory.FullName, [Info(file)]) { RevisionBefore = before };
        var context = new RealContext(new PackagesOnly(new ImageCbsPackageInfo($"Package_for_RollupFix{Token}{version}") { State = 112, Kb = kb }, Stack), Cache());

        await action.RunAsync(context, default);

        Assert.Equal(isMissing ? ["KB5072033 (mise à jour cumulative) : absent de l'image après l'intégration."] : [], context.Warnings);
        Assert.Equal(isMissing, context.Entries.Any(e => e.Status == ReportStatus.NotFound));
    }

    /// <summary>Le nom d'une pile de maintenance ou d'un correctif isolé ne dit pas ce qu'il est : son numéro suffit à le retrouver dans l'image.</summary>
    [Theory]
    [InlineData("Package_for_KB5005112", true)]
    [InlineData("Package_for_KB5005112", false)]
    [InlineData("Package_for_ServicingStack_2170", true)]
    public async Task AnotherUpdateGivenByHand_IsFoundByItsNumber(string package, bool hasCumulative)
    {
        var file = Save("windows10.0-kb5005112-x64.msu", "MSWIM"u8.ToArray());
        var action = new VerifyUpdatesAction("install.wim #1", _directory.FullName, [Info(file)]) { RevisionBefore = 1817 };
        ImageCbsPackageInfo[] packages = [
            new($"{package}{Token}17763.2170.1.0") { State = 112, Kb = 5005112 },
            .. hasCumulative ? [new ImageCbsPackageInfo($"Package_for_RollupFix{Token}17763.1817.1.5") { State = 112, Kb = 5000822 }] : Array.Empty<ImageCbsPackageInfo>()];
        var context = new RealContext(new PackagesOnly(packages), Cache());

        await action.RunAsync(context, default);

        Assert.Empty(context.Warnings);
        Assert.DoesNotContain(context.Entries, e => e.Status == ReportStatus.NotFound);
    }

    [Fact]
    public async Task AnUpdateThatTheFirstStartFinishes_IsNotMissing()
    {
        UpdateFileInfo Expected(string name, UpdateKind kind) => UpdateClassifier.Classify(@"D:\MAJ\" + name, kind);
        var action = new VerifyUpdatesAction("install.wim #1", _directory.FullName, [
            Expected("windows11.0-kb5072033-x64.msu", UpdateKind.Cumulative), Expected("windows11.0-kb5066128-x64-ndp481.msu", UpdateKind.DotNet)]);
        var context = new RealContext(new PackagesOnly(
            Cumulative with { State = 80 },
            new($"Package_for_RollupFix{Token}26100.7462.1.5") { State = 96, Kb = 5072033 },
            new($"Package_for_DotNetRollup_481{Token}10.0.9321.1") { State = 96, Kb = 5066128 }));

        await action.RunAsync(context, default);

        Assert.Empty(context.Warnings);
        Assert.Contains("KB5072033 (mise à jour cumulative) 26100.7462.1.5, installation en attente", Assert.Single(context.Entries).Detail);
    }

    [Fact]
    public async Task ASource_IsReadWithItsRecoveryAndSetupImages_ThenClosed()
    {
        var media = Directory.CreateDirectory(Path.Combine(_directory.FullName, "sources")).FullName;
        var install = RealFiles.Write(media, "install.wim", []);
        RealFiles.Write(media, "boot.wim", []);
        var dism = new MountingDism();
        var inventory = new PackagesOnly(Stack);
        inventory.ByFolder["edition"] = [Cumulative];

        var folder = Path.Combine(_directory.FullName, "montages");
        var source = await new ImageUpdateReader(dism, inventory).ReadAsync(install, 3, folder);

        Assert.Equal(["install.wim #3 ro", "Winre.wim #1 ro", "boot.wim #2 ro"], dism.Mounted);
        Assert.Equal(3, dism.Unmounted);
        Assert.Equal(6584, source.Edition.Revision);
        Assert.Equal(["install.wim #3", "WinRE", "boot.wim #2"], source.All.Select(i => i.Image));
        Assert.False(Directory.Exists(folder));

        var target = new UpdateTarget { Release = WindowsReleases.Find(26200, false)!, Architecture = ImageArchitecture.Amd64 }.With(source);
        Assert.Equal(6584, target.Revision);
        Assert.NotNull(target.Recovery);
    }

    [Fact]
    public async Task AFailedReading_StillClosesTheImage()
    {
        var install = RealFiles.Write(_directory.FullName, "install.wim", []);
        var dism = new MountingDism { FailsOn = "Winre.wim" };
        await Assert.ThrowsAsync<IOException>(() => new ImageUpdateReader(dism, new PackagesOnly()).ReadAsync(install, 1, Path.Combine(_directory.FullName, "montages")));
        Assert.Equal(1, dism.Unmounted);
    }

    [Fact]
    public async Task AResumedStep_DoesNotAddTwice()
    {
        var first = Save("windows11.0-kb5072033-x64.msu", [1]);
        var second = Save("windows11.0-kb5049624-x64.msu", [1]);
        var inventory = new PackagesOnly();
        var runner = new FakeProcessRunner()
            .OnAsync(r => r.Arguments.Contains("kb5072033", StringComparison.Ordinal), (_, _, _) =>
            {
                inventory.ByFolder["image"] = [new($"Package_for_RollupFix{Token}26100.7462.1.5") { State = 112, Kb = 5072033 }];
                return Task.FromResult(FakeProcessRunner.Ok());
            })
            .On("kb5049624", FakeProcessRunner.Exit(5), FakeProcessRunner.Ok());
        var plan = TestPlans.Plan(TestPlans.Step("updates", [.. new[] { first, second }.Select(f => Action(f) with { Guard = Guard(f) })]));
        var executor = new PlanExecutor(runner, new InMemoryFileSystem(), new FakeDismService(), services: new Services(inventory, Cache()));

        Assert.Equal("updates", (await executor.ExecuteAsync(plan)).ResumeStepId);
        runner.Requests.Clear();
        var resumed = await executor.ExecuteAsync(plan, new ExecutionOptions { StartAtStepId = "updates" });

        Assert.True(resumed.Success, resumed.Error);
        Assert.DoesNotContain(runner.CommandLines, c => c.Contains("kb5072033", StringComparison.Ordinal));
        Assert.Contains(runner.CommandLines, c => c.Contains("kb5049624", StringComparison.Ordinal));
    }

    private sealed class Services(params object[] all) : IServiceProvider
    {
        public object? GetService(Type serviceType) => all.FirstOrDefault(serviceType.IsInstanceOfType);
    }

    private PackageCache Cache() => new(Path.Combine(_directory.FullName, "cache"));

    private string Save(string name, byte[] content) => RealFiles.Write(_directory.FullName, name, content);

    /// <summary>Chemin du disque : les plans, eux, n'ont que des chemins Windows.</summary>
    private static UpdateFileInfo Info(string file) => UpdateClassifier.Classify(file, UpdateKind.Cumulative) with { Path = file };

    private static UpdatePackageGuard Guard(string file) => new("/image", [new PackageCall(Info(file), Arguments(file))]);

    private static string Arguments(string file) => $"/Image:\"/image\" /Add-Package /PackagePath:\"{file}\"";

    private static RunProcessAction Action(string file) => new("dism.exe", Arguments(file));
}
