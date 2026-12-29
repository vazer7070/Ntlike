using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Updates;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Utilities;

public sealed class CabinetToolTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    private string Save(string name, byte[] content) => RealFiles.Write(_directory.FullName, name, content);

    private Task<ProcessResult> Expand(string cabinet, string output) =>
        CabinetTool.ExpandAsync(cabinet, output, ((IToolLocator)DefaultToolLocator.Instance).ExpandPath, new ExpandRunner());

    [CabinetFact]
    public async Task TheOnlyFile_KeepsItsOwnName()
    {
        var output = Path.Combine(_directory.FullName, "sortie");
        var cabinet = Save("windows11.0-kb5070000-x64.cab", RealFiles.Cabinet((@"fr-fr\setup.exe.mui", "un"u8.ToArray())));

        Assert.Equal(0, (await Expand(cabinet, output)).ExitCode);

        Assert.Equal(Path.Combine(output, "fr-fr", "setup.exe.mui"), Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories)));
        Assert.True(File.Exists(cabinet));
    }

    /// <summary>Cabinet développé dans son propre dossier : le fichier ne prend ni son nom ni sa place.</summary>
    [CabinetFact]
    public async Task ACabinet_IsExpandedBesideItself()
    {
        var cabinet = Save("Cab_1.cab", RealFiles.Cabinet(("amd64.manifest", "manifeste"u8.ToArray())));

        Assert.Equal(0, (await Expand(cabinet, _directory.FullName)).ExitCode);

        Assert.Equal(["amd64.manifest", "Cab_1.cab"], Directory.GetFileSystemEntries(_directory.FullName).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal("manifeste", File.ReadAllText(Path.Combine(_directory.FullName, "amd64.manifest")));
    }

    [CabinetFact]
    public async Task SeveralFiles_AndABrokenCabinet()
    {
        var output = Path.Combine(_directory.FullName, "sortie");
        Assert.Equal(0, (await Expand(Save("deux.cab", RealFiles.Cabinet(("a.txt", "a"u8.ToArray()), ("b.txt", "b"u8.ToArray()))), output)).ExitCode);
        Assert.Equal(["a.txt", "b.txt"], Directory.GetFileSystemEntries(output).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        Assert.NotEqual(0, (await Expand(Save("abime.cab", "abîmé"u8.ToArray()), output)).ExitCode);
        Assert.NotEqual(0, (await Expand(Save("vide.cab", []), output)).ExitCode);
        Assert.NotEqual(0, (await Expand(Save("coupe.cab", RealFiles.Cabinet(("c.txt", new byte[5000]), ("d.txt", new byte[5000]))[..90]), output)).ExitCode);
        Assert.Equal(2, Directory.GetFileSystemEntries(output).Length);
    }

    [Fact]
    public void OnlyFile_ReadsTheCabinetItself()
    {
        Assert.Equal("products.xml", CabinetTool.OnlyFile(Save("1.cab", RealFiles.Cabinet(("products.xml", "x"u8.ToArray())))));
        Assert.Null(CabinetTool.OnlyFile(Save("2.cab", RealFiles.Cabinet(("a", "a"u8.ToArray()), ("b", "b"u8.ToArray())))));
        Assert.Null(CabinetTool.OnlyFile(Save("3.msu", "MSWIM\0\0\0"u8.ToArray())));
        Assert.Null(CabinetTool.OnlyFile(Save("4.cab", RealFiles.Cabinet(("a.txt", "a"u8.ToArray()))[..50])));
        Assert.Null(CabinetTool.OnlyFile(Path.Combine(_directory.FullName, "absent.cab")));

        // Nom en UTF-8 : annoncé par l'attribut 0x80 de l'entrée, dont le nom suit à 16 octets.
        var utf8 = RealFiles.Cabinet(("pilote-r__seau.inf", "x"u8.ToArray()));
        var name = utf8.AsSpan().IndexOf("pilote"u8);
        "é"u8.CopyTo(utf8.AsSpan(name + 8));
        utf8[name - 2] |= 0x80;
        Assert.Equal("pilote-réseau.inf", CabinetTool.OnlyFile(Save("5.cab", utf8)));
    }

    /// <summary>Un nom qui sort du dossier n'est pas repris : l'outil décide seul.</summary>
    [CabinetFact]
    public async Task ANameOutsideTheFolder_IsNotFollowed()
    {
        var output = Path.Combine(_directory.FullName, "a", "sortie");
        await Expand(Save("dehors.cab", RealFiles.Cabinet((@"..\..\dehors.txt", "x"u8.ToArray()))), output);

        Assert.False(File.Exists(Path.Combine(_directory.FullName, "dehors.txt")));
        Assert.All(Directory.GetFiles(_directory.FullName, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith("dehors.cab", StringComparison.Ordinal)), f => Assert.StartsWith(output, f, StringComparison.Ordinal));
    }
}
