using Ntlike.Core.Conversion;
using Ntlike.Core.Dism;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Execution;
using static Ntlike.Core.Tests.Conversion.ConversionTestKit;

namespace Ntlike.Core.Tests.Conversion;

/// <summary>Scripts des conversions joués pour de vrai sur de petites images, avec un remplaçant de DISM.</summary>
public sealed class ConversionRunTests : IDisposable
{
    private readonly TempDirectory _root = new("ntlike-convertir-");

    public void Dispose() => _root.Dispose();

    private ConversionRequest Request(ConversionSource source, string destination, ConversionResult result = ConversionResult.Image, InstallImageFormat? format = null) => new()
    {
        Sources = [source],
        Result = result,
        Format = format ?? (result == ConversionResult.Image ? ConversionNames.FromExtension(destination)!.Value.Format : null),
        Destination = destination,
        WorkspaceRoot = _root.Combine("espace"),
    };

    private string Run(ConversionRequest request, IReadOnlyDictionary<string, string>? mounted = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        var (output, error) = ConversionTestKit.Run(ConversionPlanner.BuildPlan(request), _root.FullName, mounted, environment);
        Assert.True(error is null, error);
        AssertClean(request);
        return output;
    }

    private void AssertClean(ConversionRequest request)
    {
        Assert.False(Directory.Exists(request.Destination + ".ntlike"));
        Assert.False(Directory.Exists(_root.Combine("espace", "Temp", "conversion")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.GetDirectoryName(request.Destination)!, "*.ntlike-ancien*"));
    }

    private static string[] Names(string path) => [.. ConversionSourceReader.Read(path).Images.Select(i => i.Info.Name)];

    [WimToolsFact]
    public void Chain_KeepsEveryEdition()
    {
        var names = Names(Data("install.wim"));
        var current = Data("install.wim");
        foreach (var name in new[] { "a.esd", "b.wim", "c.swm", "d.wim" })
        {
            var next = _root.Combine(name);
            Run(Request(ConversionSourceReader.Read(current) with { ImageBytes = 5L << 30 }, next), environment: new Dictionary<string, string> { ["NTL_PART_MB"] = "0.0002" });

            Assert.Equal(names, Names(next));
            Assert.Equal("ok", Verify(next));
            current = next;
        }

        Assert.True(ConversionSourceReader.Read(_root.Combine("c.swm")).Parts.Count > 1);
    }

    [WimToolsFact]
    public void Editions_AreRenamedReorderedCopiedAndRemoved_OnTheFileItself()
    {
        var file = _root.Combine("install.wim");
        File.Copy(Data("install.wim"), file);
        File.SetAttributes(file, FileAttributes.ReadOnly);
        var request = Request(ConversionSourceReader.Read(file), file) with
        {
            Overwrite = true,
            Editions =
            [
                new ConversionEdition(0, 3) { Name = "Poste d'atelier", Description = "Atelier", DisplayDescription = "Montré", Flags = "Enterprise" },
                new ConversionEdition(0, 1),
                new ConversionEdition(0, 3),
            ],
        };

        Run(request);

        var images = ConversionSourceReader.Read(file).Images;
        Assert.Equal(["Poste d'atelier", "Windows 11 Famille", "Windows 11 Entreprise"], images.Select(i => i.Info.Name));
        Assert.Equal(("Atelier", "Poste d'atelier", "Montré"), (images[0].Info.Description, images[0].DisplayName, images[0].DisplayDescription));
        Assert.Equal("ok", Verify(file));
        Assert.Equal(["install.wim"], Directory.GetFiles(_root.FullName, "*.wim").Select(Path.GetFileName));
    }

    [WimToolsFact]
    public void BootEdition_StaysTheOneThatStarts()
    {
        var file = _root.Combine("boot.wim");
        File.Copy(Data("install.wim"), file);
        Assert.Equal("ok", WimLib("info", file, "2", "--boot"));
        Assert.Equal(2, ConversionSourceReader.Read(file).BootIndex);

        // Sans la première édition, celle qui démarre devient la première ; recompressée par DISM ou copiée telle quelle, elle le reste.
        Run(Request(ConversionSourceReader.Read(file), file) with { Overwrite = true, Editions = [new(0, 2), new(0, 3)] });
        Run(Request(ConversionSourceReader.Read(file), _root.Combine("rapide.wim")) with { Compression = CompressionKind.Fast });
        Run(Request(ConversionSourceReader.Read(_root.Combine("rapide.wim")), _root.Combine("copie.wim")));

        Assert.Equal([1, 1, 1], new[] { file, _root.Combine("rapide.wim"), _root.Combine("copie.wim") }.Select(f => ConversionSourceReader.Read(f).BootIndex));
        Assert.Equal(["Windows 11 Professionnel", "Windows 11 Entreprise"], Names(_root.Combine("copie.wim")));
        Assert.Equal("ok", Verify(_root.Combine("copie.wim")));
        Assert.Equal(1, File.ReadLines(_root.Combine("dism.txt")).Count(l => l.Contains("/Bootable", StringComparison.Ordinal) && l.Contains("/SourceIndex:2", StringComparison.Ordinal)));
        Assert.Equal(2, File.ReadLines(_root.Combine("dism.txt")).Count(l => l.Contains("/Bootable", StringComparison.Ordinal)));
    }

    [WimToolsFact]
    public void SameNameInTwoSources_KeepsTheNameShownBySetup()
    {
        var target = _root.Combine("deux.wim");
        var request = Request(ConversionSourceReader.Read(Data("install.wim")), target) with
        {
            Sources = [ConversionSourceReader.Read(Data("install.wim")), ConversionSourceReader.Read(Data("install.esd"))],
            Editions = [new(0, 2) { Name = "Ancienne version" }, new(1, 2)],
        };

        Run(request);

        var images = ConversionSourceReader.Read(target).Images;
        Assert.Equal([("Ancienne version", "Ancienne version"), ("Windows 11 Professionnel", "Windows 11 Professionnel")], images.Select(i => (i.Info.Name, i.DisplayName)));
        Assert.Contains(File.ReadLines(_root.Combine("dism.txt")), l => l.Contains("/DestinationName:NTLike-2", StringComparison.Ordinal));
        Assert.Equal("ok", Verify(target));
    }

    [WimToolsFact]
    public void Rename_OfAnEsd_CopiesItWithoutDism()
    {
        var target = _root.Combine("b.esd");
        var request = Request(ConversionSourceReader.Read(Data("install.esd")), target) with { Editions = [new(0, 1), new(0, 2) { Name = "Pro" }, new(0, 3)] };

        Run(request);

        Assert.Equal(["Windows 11 Famille", "Pro", "Windows 11 Entreprise"], Names(target));
        Assert.Equal("ok", Verify(target));
        Assert.False(File.Exists(_root.Combine("dism.txt")));
    }

    [WimToolsFact]
    public void Sources_AreGathered_WithTheirNamesMadeUnique()
    {
        var target = _root.Combine("tout.wim");
        var request = Request(ConversionSourceReader.Read(Data("install.wim")), target) with
        {
            Sources = [ConversionSourceReader.Read(Data("install.wim")), ConversionSourceReader.Read(Data("install.esd")), ConversionSourceReader.Read(Data("swm", "install2.swm"))],
        };

        Run(request);

        Assert.Equal(
            ["Windows 11 Famille (install.wim)", "Windows 11 Professionnel (install.wim)", "Windows 11 Entreprise (install.wim)", "Windows 11 Famille (install.esd)", "Windows 11 Professionnel (install.esd)", "Windows 11 Entreprise (install.esd)", "Windows Server 2025"],
            Names(target));
        Assert.Equal("ok", Verify(target));
    }

    [WimToolsFact]
    public void Failure_KeepsTheOldFileAndLeavesNothing()
    {
        var file = _root.Combine("install.wim");
        File.Copy(Data("install.wim"), file);
        var before = File.ReadAllBytes(file);
        var request = Request(ConversionSourceReader.Read(file), file) with { Overwrite = true, Editions = [new(0, 2), new(0, 1)] };

        var (_, error) = ConversionTestKit.Run(ConversionPlanner.BuildPlan(request), _root.FullName, environment: new Dictionary<string, string> { ["NTL_DISM_FAIL_AFTER"] = "2" });

        Assert.Contains("112", error, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(file));
        AssertClean(request);
    }

    [WimToolsFact]
    public void ExistingFile_StopsBeforeAnyWork()
    {
        var target = _root.Combine("b.esd");
        File.WriteAllText(target, "à garder");

        var (_, error) = ConversionTestKit.Run(ConversionPlanner.BuildPlan(Request(ConversionSourceReader.Read(Data("install.wim")), target)), _root.FullName);

        Assert.Contains("existe déjà", error, StringComparison.Ordinal);
        Assert.Equal("à garder", File.ReadAllText(target));
        Assert.False(File.Exists(_root.Combine("dism.txt")));
    }

    [WimToolsFact]
    public void ChangedSource_StopsBeforeAnyWork()
    {
        var file = _root.Combine("source.wim");
        File.Copy(Data("install.wim"), file);
        var request = Request(ConversionSourceReader.Read(file), _root.Combine("b.esd"));
        File.Copy(Data("install.esd"), file, overwrite: true);

        Assert.Contains("a changé depuis sa lecture", ConversionTestKit.Run(ConversionPlanner.BuildPlan(request), _root.FullName).Error, StringComparison.Ordinal);
    }

    [WimToolsFact]
    public void ImageThatFitsInOnePart_IsThatPart()
    {
        // Le vrai DISM refuse de découper une image qui tient dans une partie.
        var image = ConversionSourceReader.Read(Data("install.wim"));
        Run(Request(image, _root.Combine("copie.swm")));
        var output = Run(Request(image, _root.Combine("refaite.swm")) with { Editions = [new(0, 2) { Name = "Atelier" }] });

        Assert.Equal(["copie.swm", "refaite.swm"], Directory.GetFiles(_root.FullName, "*.swm").Select(Path.GetFileName).Order());
        Assert.Equal(Names(Data("install.wim")), Names(_root.Combine("copie.swm")));
        Assert.Equal(["Atelier"], Names(_root.Combine("refaite.swm")));
        Assert.All(["copie.swm", "refaite.swm"], name => Assert.Equal("ok", Verify(_root.Combine(name))));
        Assert.Contains("Une seule partie", output, StringComparison.Ordinal);
        Assert.DoesNotContain("/Split-Image", File.ReadAllText(_root.Combine("dism.txt")), StringComparison.Ordinal);
    }

    [WimToolsFact]
    public void SplitSet_ReplacesAnOlderLongerOne()
    {
        var target = _root.Combine("install.swm");
        foreach (var part in Directory.GetFiles(Data("swm")))
        {
            File.Copy(part, _root.Combine(Path.GetFileName(part)));
        }

        File.Copy(Data("install.wim"), _root.Combine("install9.swm"));
        Run(Request(ConversionSourceReader.Read(Data("install.wim")), target) with { Overwrite = true });

        // Les parties de l'ancien jeu disparaissent, pas l'image d'un autre.
        Assert.Equal(["install.swm", "install9.swm"], Directory.GetFiles(_root.FullName, "*.swm").Select(Path.GetFileName).Order());
        Assert.Equal(3, Names(target).Length);
    }

    private string Media(string name, string image, string? config = null)
    {
        var folder = _root.Combine(name);
        Directory.CreateDirectory(Path.Combine(folder, "sources"));
        File.WriteAllText(Path.Combine(folder, "setup.exe"), name);
        File.Copy(Data(image), Path.Combine(folder, "sources", image));
        File.Copy(Data("install.wim"), Path.Combine(folder, "sources", "boot.wim"));
        if (config is not null)
        {
            File.WriteAllText(Path.Combine(folder, "sources", "ei.cfg"), config);
        }

        return folder;
    }

    [WimToolsFact]
    public void Media_GetsAnotherInstallFile_FromAMountedIso()
    {
        var iso = _root.Combine("win.iso");
        File.WriteAllText(iso, "iso");
        var content = Media("contenu", "install.esd", "[EditionID]\nCore\n\n[Channel]\nRetail\n");
        var source = ConversionSourceReader.Read(content) with { Path = iso, Kind = ConversionSourceKind.Iso };
        var target = _root.Combine("cle");

        var output = Run(Request(source, target, ConversionResult.Folder, InstallImageFormat.Swm) with { Editions = [new(0, 2), new(0, 3)] }, new Dictionary<string, string> { [iso] = content });

        Assert.Equal(["boot.wim", "ei.cfg", "install.swm"], Directory.GetFiles(Path.Combine(target, "sources")).Select(Path.GetFileName).Order());
        Assert.Equal(["Windows 11 Professionnel", "Windows 11 Entreprise"], Names(target));
        Assert.Equal("[EditionID]\r\n\r\n\r\n[Channel]\r\nRetail\r\n", File.ReadAllText(Path.Combine(target, "sources", "ei.cfg")));
        Assert.Equal("contenu", File.ReadAllText(Path.Combine(target, "setup.exe")));
        Assert.True(File.Exists(Path.Combine(content, "sources", "install.esd")), output);
        Assert.Empty(File.ReadAllText(_root.Combine("outils", "mounts.txt")).Trim());
    }

    /// <summary>Fichiers de l'essai, sans l'espace de travail ni les outils : chemin, puis contenu.</summary>
    private Dictionary<string, string> Files() => Directory.EnumerateFiles(_root.FullName, "*", SearchOption.AllDirectories)
        .Select(f => (Name: Path.GetRelativePath(_root.FullName, f), Path: f)).Where(f => !f.Name.StartsWith("espace", StringComparison.Ordinal) && !f.Name.StartsWith("outils", StringComparison.Ordinal) && f.Name != "dism.txt")
        .ToDictionary(f => f.Name, f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f.Path))));

    /// <summary>Annule la mise en place à chacun de ses moments, ou la coupe : l'ancien ou le nouveau est là, entier, et rien d'autre.</summary>
    private void AssertNothingIsLost(ConversionRequest request, params bool[] crashes)
    {
        var before = Files();
        var plan = ConversionPlanner.BuildPlan(request);
        ConversionTestKit.Run(plan, _root.FullName, cut: 1, crash: true);
        Directory.Delete(request.Destination + ".ntlike-ancien", recursive: true);
        var ready = Directory.EnumerateFiles(_root.FullName, "*", SearchOption.AllDirectories).ToDictionary(f => f, f => (Bytes: File.ReadAllBytes(f), Mode: File.GetAttributes(f)));
        Assert.Null(ConversionTestKit.Run(plan, _root.FullName, only: "finish").Error);
        var after = Files();
        Assert.NotEqual(before, after);
        AssertClean(request);

        foreach (var crash in crashes)
        {
            var cut = 0;
            string? error;
            do
            {
                Directory.Delete(_root.FullName, recursive: true);
                foreach (var (path, file) in ready)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path, file.Bytes);
                    if (Path.GetFileName(path).EndsWith(".exe", StringComparison.Ordinal))
                    {
                        ConversionTestKit.MakeExecutable(path);
                    }
                }

                error = ConversionTestKit.Run(plan, _root.FullName, cut: ++cut, crash: crash, only: "finish").Error;
                if (error is not null && crash)
                {
                    // La conversion suivante, avant même de lire ses sources.
                    ConversionTestKit.Run(plan, _root.FullName, cut: 1, only: "sources");
                }

                var files = Files();
                Assert.True(Same(files, before) || Same(files, after), $"{(crash ? "Coupure" : "Annulation")} {cut} :\n{string.Join('\n', files.Keys.Order())}\n{error}");
                Assert.False(Directory.Exists(request.Destination + ".ntlike"));
            }
            while (error is not null);

            Assert.InRange(cut, 3, 40);
        }

        static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) => a.Count == b.Count && a.All(f => b.GetValueOrDefault(f.Key) == f.Value);
    }

    [WimToolsFact]
    public void Interruption_LosesNoFile()
    {
        var file = _root.Combine("install.wim");
        File.Copy(Data("install.wim"), file);
        AssertNothingIsLost(Request(ConversionSourceReader.Read(file), file) with { Overwrite = true, Editions = [new(0, 2)] }, false, true);
    }

    [WimToolsFact]
    public void Interruption_LosesNoPart()
    {
        CopySet("install");
        var file = _root.Combine("install.swm");
        AssertNothingIsLost(Request(ConversionSourceReader.Read(file), file) with { Overwrite = true, Editions = [new(0, 1) { Name = "Atelier" }] }, true);
    }

    [WimToolsFact]
    public void Interruption_LosesNothingOfAMediaChangedInPlace()
    {
        var folder = Media("support", "install.esd", "[EditionID]\nCore\n");
        File.WriteAllText(Path.Combine(folder, "sources", "PID.txt"), "[PID]\nValue=x\n");
        AssertNothingIsLost(Request(ConversionSourceReader.Read(folder), folder, ConversionResult.Folder, InstallImageFormat.Wim) with { Overwrite = true, Editions = [new(0, 2), new(0, 3)] }, false);
    }

    [WimToolsFact]
    public void Interruption_LosesNoFolder()
    {
        var source = ConversionSourceReader.Read(Media("support", "install.wim"));
        AssertNothingIsLost(Request(source, Media("ancien", "install.esd"), ConversionResult.Folder) with { Overwrite = true }, false, true);
    }

    /// <summary>Copie le jeu de quatre parties sous un autre nom.</summary>
    private void CopySet(string name)
    {
        foreach (var part in Directory.GetFiles(Data("swm")))
        {
            File.Copy(part, _root.Combine(Path.GetFileName(part).Replace("install", name, StringComparison.Ordinal)));
        }
    }

    [WimToolsFact]
    public void CopyOfASplitSet_StaysBesideTheOneThatChanges()
    {
        CopySet("install");
        CopySet("sauvegarde");
        var file = _root.Combine("install.swm");

        // La copie se convertit aussi, l'original à côté d'elle.
        Run(Request(ConversionSourceReader.Read(_root.Combine("sauvegarde3.swm")), _root.Combine("b.wim")));
        Assert.Equal(["Windows Server 2025"], Names(_root.Combine("b.wim")));

        Run(Request(ConversionSourceReader.Read(file), file) with { Overwrite = true, Editions = [new(0, 1) { Name = "Atelier" }] });

        Assert.Equal(["Atelier"], Names(file));
        Assert.Equal("ok", Verify(file));
        Assert.Equal(["sauvegarde.swm", "sauvegarde2.swm", "sauvegarde3.swm", "sauvegarde4.swm"], Directory.GetFiles(_root.FullName, "sauvegarde*").Select(Path.GetFileName).Order());
    }

    [WimToolsFact]
    public void PartOfAnotherImage_StopsBeforeAnyWork()
    {
        var other = _root.Combine("b2.swm");
        File.Copy(Data("swm", "install2.swm"), other);
        var request = Request(ConversionSourceReader.Read(Data("install.wim")), _root.Combine("b.swm"), format: InstallImageFormat.Swm);

        var run = ConversionTestKit.Run(ConversionPlanner.BuildPlan(request), _root.FullName);

        Assert.Contains("autre image", run.Error, StringComparison.Ordinal);
        Assert.Equal(File.ReadAllBytes(Data("swm", "install2.swm")), File.ReadAllBytes(other));
        Assert.False(File.Exists(_root.Combine("dism.txt")));
    }

    [WimToolsFact]
    public void InterruptedConversion_IsClosedByTheNextOne()
    {
        // Un ISO monté par une conversion tuée : son état fausserait les chemins de la suivante.
        var iso = _root.Combine("win.iso");
        File.WriteAllText(iso, "iso");
        var content = Media("contenu", "install.wim");
        Directory.CreateDirectory(_root.Combine("outils"));
        File.WriteAllText(_root.Combine("outils", "mounts.txt"), iso + "\n");
        Directory.CreateDirectory(_root.Combine("espace", "Temp", "conversion", "etat"));
        foreach (var number in new[] { 0, 4 })
        {
            File.WriteAllText(_root.Combine("espace", "Temp", "conversion", "etat", $"source-{number}.json"), $$"""{"image":"{{iso}}","staging":"","letter":"","root":"/tmp/absent/"}""");
        }

        Run(Request(ConversionSourceReader.Read(Data("install.wim")), _root.Combine("b.wim")), new Dictionary<string, string> { [iso] = content });

        Assert.Equal(3, Names(_root.Combine("b.wim")).Length);
        Assert.Empty(File.ReadAllText(_root.Combine("outils", "mounts.txt")).Trim());
    }

    [WimToolsTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void EditionFiles_OfAMediaChangedInPlace_NoLongerChoose(bool gather)
    {
        var folder = Media("support", "install.wim", "[EditionID]\nCore\n\n[Channel]\nRetail\n");
        var key = Path.Combine(folder, "sources", "PID.txt");
        File.WriteAllText(key, "[PID]\nValue=x\n");
        var request = Request(ConversionSourceReader.Read(folder), folder, ConversionResult.Folder) with { Overwrite = true, Editions = [new(0, 2), new(0, 3)] };
        if (gather)
        {
            request = request with { Sources = [.. request.Sources, ConversionSourceReader.Read(Data("swm", "install.swm"))], Editions = [new(0, 1), new(1, 1)] };
        }

        Run(request);

        Assert.Equal(2, Names(folder).Length);
        Assert.Equal("[EditionID]\r\n\r\n\r\n[Channel]\r\nRetail\r\n", File.ReadAllText(Path.Combine(folder, "sources", "ei.cfg")));
        Assert.False(File.Exists(key));
        Assert.Equal(["boot.wim", "ei.cfg", "install.wim"], Directory.GetFiles(Path.Combine(folder, "sources")).Select(Path.GetFileName).Order());
    }

    [WimToolsFact]
    public void Media_KeepsItsPlace_WhenOnlyItsImageChanges()
    {
        var folder = Media("support", "install.esd");

        Run(Request(ConversionSourceReader.Read(folder), folder, ConversionResult.Folder, InstallImageFormat.Wim) with { Overwrite = true });

        Assert.Equal(["boot.wim", "install.wim"], Directory.GetFiles(Path.Combine(folder, "sources")).Select(Path.GetFileName).Order());
        Assert.Equal(3, Names(folder).Length);
    }

    [WimToolsTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Integrity_IsWrittenAndRead_EvenWhenTheImageIsOnlyCopied(bool check)
    {
        // Comme les images de Microsoft : aucune table.
        var folder = Media("support", "install.wim");
        var image = Path.Combine(folder, "sources", "install.wim");
        Assert.Equal("ok", WimLib("optimize", image, "--no-check"));
        Assert.False(ConversionSourceReader.Read(image).HasIntegrity);

        var file = _root.Combine("copie.wim");
        Run(Request(ConversionSourceReader.Read(image), file) with { CheckIntegrity = check, Editions = [new(0, 1) { Name = "Atelier" }, new(0, 2), new(0, 3)] });
        var media = _root.Combine("copie");
        Run(Request(ConversionSourceReader.Read(folder), media, ConversionResult.Folder) with { CheckIntegrity = check });

        foreach (var result in new[] { file, Path.Combine(media, "sources", "install.wim") })
        {
            Assert.Equal(check, ConversionSourceReader.Read(result).HasIntegrity);
            Assert.Equal("ok", Verify(result));
        }

        Assert.False(ConversionSourceReader.Read(image).HasIntegrity);

        // Une copie abîmée ne prend pas sa place.
        if (check)
        {
            var bytes = File.ReadAllBytes(Data("install.wim"));
            bytes[300] ^= 1;
            File.WriteAllBytes(image, bytes);
            var run = ConversionTestKit.Run(ConversionPlanner.BuildPlan(Request(ConversionSourceReader.Read(folder), _root.Combine("abimee"), ConversionResult.Folder)), _root.FullName);
            Assert.Contains("Données abîmées", run.Error, StringComparison.Ordinal);
            Assert.False(Directory.Exists(_root.Combine("abimee")));
        }
    }

    [WimToolsFact]
    public void Folder_IsReplacedOnlyWhenItIsAMedia()
    {
        var source = ConversionSourceReader.Read(Media("support", "install.wim"));
        var other = _root.Combine("photos");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "a.jpg"), "a");
        var request = Request(source, other, ConversionResult.Folder) with { Overwrite = true };

        Assert.Contains("autre chose", ConversionTestKit.Run(ConversionPlanner.BuildPlan(request), _root.FullName).Error, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(other, "a.jpg")));

        var old = Media("ancien", "install.esd");
        Run(request with { Destination = old });
        Assert.Equal(["boot.wim", "install.wim"], Directory.GetFiles(Path.Combine(old, "sources")).Select(Path.GetFileName).Order());
        Assert.False(Directory.Exists(old + ".ntlike-ancien"));
    }

    /// <summary>Windows donne sa lettre à la partition un instant après le montage, et refuse la demande faite au même moment : elle est refaite.</summary>
    [WimToolsTheory]
    [InlineData(2, null)]
    [InlineData(99, "Therequestedaccesspathisalreadyinuse")]
    public void DiskLetter_IsAskedAgain_UntilItComes(int requests, string? expected)
    {
        var disk = _root.Combine("poste.vhdx");
        File.WriteAllText(disk, "vhdxfile");
        var content = _root.Combine("windows");
        Directory.CreateDirectory(Path.Combine(content, "Windows", "System32", "config"));
        File.WriteAllText(Path.Combine(content, "Windows", "System32", "config", "SOFTWARE"), "ruche");
        var request = Request(ConversionSourceReader.Read(disk), _root.Combine("a.wim")) with { Editions = [new(0, 1) { Name = "Atelier" }], Compression = CompressionKind.Fast };

        var (output, error) = ConversionTestKit.Run(ConversionPlanner.BuildPlan(request), _root.FullName, new Dictionary<string, string> { [disk] = content }, windows: $$"""
            $NtlRequests = 0
            function Start-Sleep { param($Milliseconds) }
            function Add-PartitionAccessPath { [CmdletBinding()] param($DiskNumber, $PartitionNumber, [switch]$AssignDriveLetter) $script:NtlRequests++; throw 'The requested access path is already in use.' }
            function Get-Partition { [CmdletBinding()] param($DiskNumber, $PartitionNumber) [pscustomobject]@{ Type = 'Basic'; DriveLetter = $(if ($script:NtlRequests -ge {{requests}}) { [char]'W' } else { [char]0 }); PartitionNumber = 3 } }

            """);

        if (expected is null)
        {
            Assert.True(error is null, error + output);
            Assert.Equal(["Atelier"], Names(_root.Combine("a.wim")));
            return;
        }

        // PowerShell coupe un long message à la largeur de la console.
        Assert.Contains(expected, string.Concat(error!.Split(' ', '\r', '\n', '|')), StringComparison.Ordinal);
        Assert.False(File.Exists(_root.Combine("a.wim")));
    }

    [WimToolsFact]
    public void Disk_IsCaptured_AndItsStateIsSaid()
    {
        var disk = _root.Combine("poste.vhdx");
        File.WriteAllText(disk, "vhdxfile");
        var content = _root.Combine("windows");
        Directory.CreateDirectory(Path.Combine(content, "Windows", "System32", "config"));
        File.WriteAllText(Path.Combine(content, "Windows", "System32", "config", "SOFTWARE"), "ruche");
        var source = ConversionSourceReader.Read(disk);
        foreach (var (name, format) in new[] { ("a.wim", InstallImageFormat.Wim), ("b.esd", InstallImageFormat.Esd) })
        {
            var output = Run(
                Request(source, _root.Combine(name), format: format) with { Editions = [new(0, 1) { Name = "Atelier" }], Compression = CompressionKind.Fast },
                new Dictionary<string, string> { [disk] = content });

            Assert.Contains("AVERTISSEMENT : L'état de sysprep est illisible", output, StringComparison.Ordinal);
            Assert.Equal(["Atelier"], Names(_root.Combine(name)));
            Assert.Equal("ok", Verify(_root.Combine(name)));
        }
    }

    /// <summary>Windows laisse hors connexion un disque dont une copie est déjà ouverte, ou selon sa stratégie : il est mis en ligne, sauf si l'utilisateur l'a attaché lui-même ; sinon c'est dit.</summary>
    [WimToolsTheory]
    [InlineData("oui", null)]
    [InlineData("refus", "hors connexion")]
    [InlineData("attaché", "hors connexion")]
    public void OfflineDisk_IsPutOnline_OrSaid(string offline, string? expected)
    {
        var disk = _root.Combine("poste.vhdx");
        File.WriteAllText(disk, "vhdxfile");
        var content = _root.Combine("windows");
        Directory.CreateDirectory(Path.Combine(content, "Windows", "System32", "config"));
        File.WriteAllText(Path.Combine(content, "Windows", "System32", "config", "SOFTWARE"), "ruche");
        var request = Request(ConversionSourceReader.Read(disk), _root.Combine("a.wim")) with { Editions = [new(0, 1) { Name = "Atelier" }], Compression = CompressionKind.Fast };

        var (output, error) = ConversionTestKit.Run(
            ConversionPlanner.BuildPlan(request),
            _root.FullName,
            new Dictionary<string, string> { [disk] = content },
            new Dictionary<string, string> { ["NTL_FAKE_OFFLINE"] = offline });

        if (expected is null)
        {
            Assert.True(error is null, error + output);
            Assert.Equal(["Atelier"], Names(_root.Combine("a.wim")));
            return;
        }

        Assert.NotNull(error);
        Assert.Contains(expected, error, StringComparison.Ordinal);
        Assert.Equal(offline == "refus", error.Contains("protégé en écriture", StringComparison.Ordinal));
        Assert.DoesNotContain("BitLocker", error, StringComparison.Ordinal);
    }
}
