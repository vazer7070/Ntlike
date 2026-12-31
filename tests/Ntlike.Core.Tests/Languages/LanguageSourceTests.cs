using Ntlike.Core.Imaging;
using Ntlike.Core.Languages;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Drivers;

namespace Ntlike.Core.Tests.Languages;

public sealed class LanguageSourceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ntlike-langues-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Iso_IsReadWithoutMounting_WithItsRealNames()
    {
        var path = LanguageFiles.WriteIso(_folder);

        using var disc = DiscImage.Open(path);

        var pack = Assert.Single(disc.Files, f => f.Path.EndsWith(LanguageFiles.Pack("fr-FR"), StringComparison.OrdinalIgnoreCase));
        Assert.StartsWith(@"LanguagesAndOptionalFeatures\", pack.Path, StringComparison.Ordinal);
        var accented = Assert.Single(disc.Files, f => f.Path.EndsWith("Été.txt", StringComparison.Ordinal));
        using var content = new StreamReader(disc.OpenRead(accented.Path)!);
        Assert.Equal(new string('x', 9000), content.ReadToEnd());
    }

    [Fact]
    public void Iso_IsRecognizedByItsContent()
    {
        var source = LanguageSource.Read(PhysicalPlanInputs.Instance, LanguageFiles.WriteIso(_folder));

        Assert.NotNull(source);
        Assert.True(source.IsImage);
        Assert.Equal(26100, source.Build);
        Assert.Equal(["ca-ES", "fr-FR"], source.Languages);
        Assert.Equal("fr-FR", Assert.Single(source.WinPE).Tag);
        Assert.NotNull(source.Find(new LanguageCapability(LanguageFeature.Ocr, "fr-FR"), ImageArchitecture.Amd64));
        Assert.NotNull(source.Find(LanguageCapability.Fonts("Jpan"), ImageArchitecture.Amd64));
        Assert.Null(source.Find(new LanguageCapability(LanguageFeature.Basic, "de-DE"), ImageArchitecture.Amd64));
        Assert.Null(source.FindPack(LanguageCatalog.Find("fr-FR")!, isServer: true, ImageArchitecture.Amd64));
        Assert.Null(source.FindPack(LanguageCatalog.Find("fr-FR")!, isServer: false, ImageArchitecture.Arm64));
        Assert.True(source.OtherFeatures.Count >= 2);
        Assert.StartsWith("2 langues, 6 composants de langue", source.Summary, StringComparison.Ordinal);
    }

    /// <summary>Un ISO coupé en cours de téléchargement est illisible : aucune langue n'y est annoncée.</summary>
    [Fact]
    public void TruncatedIso_IsUnreadable()
    {
        var path = LanguageFiles.WriteIso(_folder);
        using (var file = File.OpenWrite(path))
        {
            file.SetLength(300_000);
        }

        Assert.Null(LanguageSource.Read(PhysicalPlanInputs.Instance, path));
    }

    [Theory]
    [InlineData(@"x64\langpacks\Microsoft-Windows-Client-Language-Pack_x64_de-de.cab", "de-DE")]
    [InlineData(@"x64\langpacks\Microsoft-Windows-Server-Language-Pack_x64_de-de.cab", "de-DE")]
    [InlineData(@"LocalExperiencePack\ca-es\LanguageExperiencePack.ca-ES.Neutral.appx", "ca-ES")]
    [InlineData(@"x64\langpacks\Microsoft-Windows-Lip-Language-Pack_x64_ca-es-valencia.cab", "ca-ES-valencia")]
    [InlineData(@"Microsoft-Windows-Client-Language-Pack_x64_sr-latn-rs.cab", "sr-Latn-RS")]
    public void Layouts_OfWindows10AndServer_AreRecognized(string file, string tag) =>
        Assert.Equal([tag], LanguageSource.Parse(@"E:\", false, [new DiscFile(file, 10)]).Languages);

    [Fact]
    public void WindowsMedia_GivesItsSetupLanguages()
    {
        var source = LanguageSource.Parse(@"E:\", false, [new DiscFile(@"sources\fr-fr\setup.exe.mui", 10), new DiscFile(@"sources\setup.exe", 10)]);

        Assert.Equal(["fr-FR"], source.Setup);
        Assert.Empty(source.Languages);
        Assert.True(source.IsUseful);
    }

    /// <summary>Les textes du programme d'installation de boot.wim sont dans les fichiers WinPE-Setup.</summary>
    [Theory]
    [InlineData(@"x64\WinPE_OCs\de-de\WinPE-Setup_de-de.cab", "de-DE")]
    [InlineData("Windows Preinstallation Environment/x64/WinPE_OCs/sr-latn-rs/WinPE-Setup-Server_sr-latn-rs.cab", "sr-Latn-RS")]
    [InlineData(@"x64\WinPE_OCs\WinPE-Setup.cab", null)]
    [InlineData(@"x64\WinPE_OCs\de-de\WinPE-WMI_de-de.cab", null)]
    public void WindowsPE_GivesItsSetupLanguages(string file, string? expected)
    {
        var source = LanguageSource.Parse(@"E:\", false, [new DiscFile(file, 10)]);

        Assert.Equal(expected is null ? [] : [expected], source.Setup);
        Assert.Equal(expected is not null, source.IsUseful);
    }

    /// <summary>Un dossier donne ce que donne l'ISO d'où il vient, quel que soit le séparateur de l'ordinateur.</summary>
    [Fact]
    public void Folder_GivesItsWindowsPEAndSetupLanguages()
    {
        foreach (var name in (string[])["Windows Preinstallation Environment/x64/WinPE_OCs/de-de/lp.cab", "LanguagesAndOptionalFeatures/" + LanguageFiles.Pack("de-DE"), "sources/de-de/setup.exe.mui"])
        {
            var path = Path.Combine(_folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
        }

        var source = LanguageSource.Read(PhysicalPlanInputs.Instance, _folder);

        Assert.NotNull(source);
        Assert.Equal(["de-DE"], source.Languages);
        var found = Assert.Single(source.WinPE);
        Assert.Equal(("de-DE", ImageArchitecture.Amd64), (found.Tag, found.Architecture));
        Assert.Equal(["de-DE"], source.Setup);
    }

    [Fact]
    public void OrdinaryFolder_IsNotASource()
    {
        File.WriteAllText(Path.Combine(_folder, "Windows10.0-KB5044033-x64.cab"), "x");

        Assert.False(LanguageSource.Read(PhysicalPlanInputs.Instance, _folder)!.IsUseful);
        Assert.Null(LanguageSource.Read(PhysicalPlanInputs.Instance, Path.Combine(_folder, "absent.iso")));
    }

    [Fact]
    public void Signature_OfAnIntactCabinet_IsRead()
    {
        using var certificate = TestCatalog.Certificate("Microsoft Corporation");

        var signature = CabinetSignature.Check(new MemoryStream(LanguageFiles.SignedCab(certificate)));

        // Windows contrôle aussi l'autorité, que ce certificat d'essai n'a pas.
        Assert.Equal(OperatingSystem.IsWindows() ? CabinetSignatureState.OtherPublisher : CabinetSignatureState.Valid, signature.State);
        Assert.Equal("Microsoft Corporation", signature.Signer);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(57)]
    [InlineData(1500)]
    public void Signature_OfAChangedCabinet_IsBroken(int position)
    {
        using var certificate = TestCatalog.Certificate("Microsoft Corporation");
        var file = LanguageFiles.SignedCab(certificate);
        file[position] ^= 1;

        Assert.Equal(CabinetSignatureState.Broken, CabinetSignature.Check(new MemoryStream(file)).State);
    }

    [Fact]
    public void Signature_OfAnotherPublisher_IsRefused()
    {
        using var certificate = TestCatalog.Certificate("Contoso");

        var signature = CabinetSignature.Check(new MemoryStream(LanguageFiles.SignedCab(certificate)));

        Assert.Equal((CabinetSignatureState.OtherPublisher, "Contoso"), (signature.State, signature.Signer));
    }

    [Fact]
    public void Signature_Absent_OrFileOfAnotherKind_IsSaid()
    {
        Assert.Equal(CabinetSignatureState.Unsigned, CabinetSignature.Check(new MemoryStream(LanguageFiles.SignedCab(null))).State);
        Assert.Equal(CabinetSignatureState.NotCabinet, CabinetSignature.Check(new MemoryStream(new byte[100])).State);
        Assert.Equal(CabinetSignatureState.NotCabinet, CabinetSignature.Check(new MemoryStream()).State);
    }
}
