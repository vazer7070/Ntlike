using System.Text;
using Ntlike.Core.Conversion;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Tests.Execution;
using Ntlike.Tests.Shared;
using Ntlike.WimFormat;
using static Ntlike.Core.Tests.Conversion.ConversionTestKit;

namespace Ntlike.Core.Tests.Conversion;

/// <summary>Lecture sans DISM d'images faites avec wimtools.</summary>
public sealed class ConversionSourceReaderTests : IDisposable
{
    private readonly TempDirectory _root = new("ntlike-convertir-");

    public void Dispose() => _root.Dispose();

    [Theory]
    [InlineData("install.wim", InstallImageFormat.Wim, "lzx")]
    [InlineData("install.esd", InstallImageFormat.Esd, "lzms")]
    public void Read_GivesTheEditionsOfAFile(string name, InstallImageFormat format, string compression)
    {
        var source = ConversionSourceReader.Read(Data(name));

        Assert.Equal((ConversionSourceKind.Image, format, true), (source.Kind, source.Format!.Value, source.HasIntegrity));
        Assert.Equal(compression, WimContainer.Read(Data(name)).Compression);
        Assert.Equal(["Windows 11 Famille", "Windows 11 Professionnel", "Windows 11 Entreprise"], source.Images.Select(i => i.Info.Name));
        Assert.Equal(["Core", "Professional", "Enterprise"], source.Images.Select(i => i.Flags));
        var pro = source.Images[1];
        Assert.Equal("Windows 11 Professionnel", pro.DisplayName);
        Assert.Null(source.Images[2].DisplayName);
        Assert.Equal((ImageArchitecture.Amd64, 26100, 1742, "10.0.26100", "fr-FR", 3010L), (pro.Info.Architecture, pro.Info.Build, pro.Info.ServicePackBuild, pro.Info.Version, pro.Info.DefaultLanguage, pro.Info.SizeBytes));
        Assert.Equal(2026, pro.Info.Created!.Value.Year);
    }

    [Fact]
    public void Read_GivesTheEditionThatStarts()
    {
        var file = _root.Combine("boot.wim");
        var bytes = File.ReadAllBytes(Data("install.wim"));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(120), 2);
        File.WriteAllBytes(file, bytes);

        Assert.Equal(0, ConversionSourceReader.Read(Data("install.wim")).BootIndex);
        Assert.Equal(2, ConversionSourceReader.Read(file).BootIndex);
    }

    [Theory]
    [InlineData("install.swm")]
    [InlineData("install3.swm")]
    public void Read_FindsEveryPartFromAnyOfThem(string name)
    {
        var source = ConversionSourceReader.Read(Data("swm", name));

        Assert.Equal(InstallImageFormat.Swm, source.Format);
        Assert.Equal(["install.swm", "install2.swm", "install3.swm", "install4.swm"], source.Parts.Select(Path.GetFileName));
        Assert.Equal(source.Parts[0], source.Path);
        Assert.Equal(source.Parts.Sum(p => new FileInfo(p).Length), source.ImageBytes);
        Assert.Equal(source.Parts.Max(p => new FileInfo(p).Length), source.LargestPartBytes);
    }

    [Fact]
    public void Read_KeepsTheNameOfTheChosenPart_BesideACopyOfTheSet()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root.FullName, "support", "sources")).FullName;
        foreach (var part in Directory.GetFiles(Data("swm")))
        {
            File.Copy(part, Path.Combine(folder, Path.GetFileName(part)));
            File.Copy(part, Path.Combine(folder, Path.GetFileName(part).Replace("install", "avant", StringComparison.Ordinal)));
        }

        Assert.Equal(["install.swm", "install2.swm", "install3.swm", "install4.swm"], ConversionSourceReader.Read(Path.Combine(folder, "install3.swm")).Parts.Select(Path.GetFileName));
        Assert.Equal(["avant.swm", "avant2.swm", "avant3.swm", "avant4.swm"], ConversionSourceReader.Read(Path.Combine(folder, "avant.swm")).Parts.Select(Path.GetFileName));
        Assert.Equal(["install.swm", "install2.swm", "install3.swm", "install4.swm"], ConversionSourceReader.Read(Path.Combine(_root.FullName, "support")).Parts);

        // Une partie renommée comble un numéro manquant.
        File.Delete(Path.Combine(folder, "install2.swm"));
        Assert.Equal(["install.swm", "avant2.swm", "install3.swm", "install4.swm"], ConversionSourceReader.Read(Path.Combine(_root.FullName, "support")).Parts);
    }

    [Fact]
    public void Read_NamesAMissingPart()
    {
        foreach (var part in new[] { "install.swm", "install2.swm", "install4.swm" })
        {
            File.Copy(Data("swm", part), _root.Combine(part));
        }

        File.Copy(Data("install.wim"), _root.Combine("autre.swm"));
        var error = Assert.Throws<ConversionSourceException>(() => ConversionSourceReader.Read(_root.Combine("install4.swm")));

        Assert.Equal("Image découpée incomplète : partie 3 sur 4 absente.", error.Message);
    }

    [Fact]
    public void Read_DescribesAMedia_FromAFolderItsSourcesOrAnIso()
    {
        var iso = new TestIso("CCCOMA") { IsJoliet = true }
            .File("setup.exe", "x").File("autounattend.xml", "<unattend/>")
            .File("sources/install.esd", File.ReadAllBytes(Data("install.esd"))).File("sources/boot.wim", File.ReadAllBytes(Data("install.wim")))
            .File("sources/ei.cfg", "[EditionID]\r\nCore\r\n[Channel]\r\nRetail\r\n").File("sources/PID.txt", "[PID]\r\nValue=x");
        var folder = _root.Combine("support");
        iso.Extract(folder);
        iso.Save(_root.Combine("support.iso"));
        Assert.Equal(folder, ConversionSourceReader.Read(Path.Combine(folder, "sources")).Path);

        foreach (var (path, kind) in new[] { (folder, ConversionSourceKind.MediaFolder), (_root.Combine("support.iso"), ConversionSourceKind.Iso) })
        {
            var source = ConversionSourceReader.Read(path);

            Assert.Equal((kind, InstallImageFormat.Esd, "install.esd", 3), (source.Kind, source.Format!.Value, source.MediaImage, source.Images.Count));
            Assert.Equal(new SetupVersion(ImageArchitecture.Amd64, 26100, 1742), source.Setup);
            Assert.StartsWith("[EditionID]", source.EditionConfig, StringComparison.Ordinal);
            Assert.True(source.HasProductKeyFile);
            Assert.Equal(kind == ConversionSourceKind.Iso ? "CCCOMA" : null, source.Label);
            Assert.Equal(source.ImageBytes, source.LargestPartBytes);
            Assert.Equal(new FileInfo(Data("install.esd")).Length, source.ImageBytes);
            Assert.True(source.OtherBytes > new FileInfo(Data("install.wim")).Length);
            Assert.DoesNotContain("unattend", source.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Read_RecognizesAVirtualDisk()
    {
        var disk = new byte[1024];
        Encoding.ASCII.GetBytes("conectix").CopyTo(disk, 512);
        File.WriteAllBytes(_root.Combine("poste.vhd"), disk);

        var source = ConversionSourceReader.Read(_root.Combine("poste.vhd"));

        Assert.Equal((ConversionSourceKind.VirtualDisk, 1), (source.Kind, source.Images.Count));
        Assert.Null(source.Format);
    }

    [Fact]
    public void Read_ExplainsWhatIsNotASource()
    {
        File.WriteAllText(_root.Combine("notes.txt"), "bonjour");
        Directory.CreateDirectory(_root.Combine("vide"));
        File.WriteAllBytes(_root.Combine("coupe.wim"), File.ReadAllBytes(Data("install.wim"))[..4000]);

        Assert.StartsWith("Source introuvable", Assert.Throws<ConversionSourceException>(() => ConversionSourceReader.Read(_root.Combine("absent.wim"))).Message, StringComparison.Ordinal);
        Assert.StartsWith("Ni ISO, ni image", Assert.Throws<ConversionSourceException>(() => ConversionSourceReader.Read(_root.Combine("notes.txt"))).Message, StringComparison.Ordinal);
        Assert.Contains("n'est pas un support", Assert.Throws<ConversionSourceException>(() => ConversionSourceReader.Read(_root.Combine("vide"))).Message, StringComparison.Ordinal);
        Assert.Contains("incomplète", Assert.Throws<ConversionSourceException>(() => ConversionSourceReader.Read(_root.Combine("coupe.wim"))).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("install.wim")]
    [InlineData("install.esd")]
    public void SetInformation_ChangesTheDescriptionAndKeepsTheIntegrity(string name)
    {
        var copy = _root.Combine(name);
        File.Copy(Data(name), copy);
        WimContainer.SetInformation(copy, [2, 3], [["Pro « été » & <co>", null!, string.Empty, "Long " + new string('é', 400), "Pro"], [null!, "D", "Affiché", null!, null!]]);

        var images = ConversionSourceReader.Read(copy).Images;
        Assert.Equal(["Windows 11 Famille", "Pro « été » & <co>", "Windows 11 Entreprise"], images.Select(i => i.Info.Name));
        Assert.Equal(("Windows 11 Professionnel", null, "Pro"), (images[1].Info.Description, images[1].DisplayName, images[1].Flags));
        Assert.Equal(("D", "Affiché"), (images[2].Info.Description, images[2].DisplayName));
        using var stream = File.OpenRead(copy);
        Assert.True(WimContainer.CheckIntegrity(stream, null!));

        // Un XML plus court raccourcit le fichier : la table d'intégrité reste à la fin.
        var length = stream.Length;
        stream.Dispose();
        WimContainer.SetInformation(copy, [2], [["P", string.Empty, null!, string.Empty, null!]]);
        Assert.True(new FileInfo(copy).Length < length);
        Assert.Equal("P", ConversionSourceReader.Read(copy).Images[1].Info.Name);
        Assert.True(ConversionSourceReader.Read(copy).HasIntegrity);
    }

    [Fact]
    public void CheckIntegrity_SeesOneChangedByte()
    {
        var copy = _root.Combine("install.wim");
        var bytes = File.ReadAllBytes(Data("install.wim"));
        bytes[300] ^= 1;
        File.WriteAllBytes(copy, bytes);
        using var stream = File.OpenRead(copy);

        Assert.False(WimContainer.CheckIntegrity(stream, null!));
    }

    [WimToolsTheory]
    [InlineData("install.wim")]
    [InlineData("install.esd")]
    public void AddIntegrity_WritesTheTableThatWimToolsWrite(string name)
    {
        var copy = _root.Combine(name);
        File.Copy(Data(name), copy);
        Assert.False(WimContainer.AddIntegrity(copy, null!));
        Assert.Equal("ok", WimLib("optimize", copy, "--no-check"));
        var bare = new FileInfo(copy).Length;

        Assert.True(WimContainer.AddIntegrity(copy, null!));

        using (var stream = File.OpenRead(copy))
        {
            Assert.True(WimContainer.CheckIntegrity(stream, null!));
            Assert.Equal(bare + 12 + 20, stream.Length);
        }

        Assert.Equal("ok", Verify(copy));

        // wimtools s'arrête sur une table fausse avant toute lecture.
        Assert.Equal("ok", WimLib("info", copy, "1", "Atelier", "--check"));
        var bytes = File.ReadAllBytes(copy);
        bytes[300] ^= 1;
        File.WriteAllBytes(copy, bytes);
        Assert.Contains("integrity", WimLib("info", copy, "1", "Autre", "--check"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SetInformation_RefusesOnePartOfASet()
    {
        var copy = _root.Combine("install.swm");
        File.Copy(Data("swm", "install.swm"), copy);

        Assert.Throws<InvalidOperationException>(() => WimContainer.SetInformation(copy, [1], [["A", null!, null!, null!, null!]]));
        Assert.Throws<InvalidDataException>(() => WimContainer.Edit(WimContainer.Read(Data("install.wim")).Xml, [9], [["A", null!, null!, null!, null!]]));
    }
}
