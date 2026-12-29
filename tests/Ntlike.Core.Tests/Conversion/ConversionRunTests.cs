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
            Run(Request(ConversionSourceReader.Read(current), next), environment: new Dictionary<string, string> { ["NTL_PART_MB"] = "0.0002" });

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

    [WimToolsFact]
    public void Media_KeepsItsPlace_WhenOnlyItsImageChanges()
    {
        var folder = Media("support", "install.esd");

        Run(Request(ConversionSourceReader.Read(folder), folder, ConversionResult.Folder, InstallImageFormat.Wim) with { Overwrite = true });

        Assert.Equal(["boot.wim", "install.wim"], Directory.GetFiles(Path.Combine(folder, "sources")).Select(Path.GetFileName).Order());
        Assert.Equal(3, Names(folder).Length);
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
}
