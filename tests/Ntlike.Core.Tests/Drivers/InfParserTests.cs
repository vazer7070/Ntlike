using System.Text;
using Ntlike.Core.Drivers;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Tests.Drivers;

public class InfParserTests
{
    /// <summary>INF fictif de pilote universel (DCH) : modèles décorés x64 et ARM64, chaînes localisées.</summary>
    internal const string ContosoNet = """
        ;
        ; Pilote réseau Contoso (fichier de test)
        ;
        [Version]
        Signature   = "$WINDOWS NT$"
        Class       = Net
        ClassGuid   = {4d36e972-e325-11ce-bfc1-08002be10318}
        Provider    = %Contoso%
        CatalogFile = contoso.cat
        DriverVer   = 06/21/2024,10.0.26100.1
        PnpLockdown = 1

        [Manufacturer]
        %Contoso% = Contoso, NTamd64.10.0...19041, NTarm64

        [Contoso.NTamd64.10.0...19041]
        %Device.Desc% = Install, PCI\VEN_1234&DEV_5678

        [Contoso.NTarm64]
        %Device.Desc% = Install, PCI\VEN_1234&DEV_5678

        [Strings]
        Contoso     = "Contoso Ltd."
        Device.Desc = "Contoso Gigabit ; Ethernet"
        """;

    internal static string LegacyInf(string decorations = "", string catalog = "CatalogFile = legacy.cat") => $"""
        [Version]
        Signature = "$Windows NT$"
        Class = Media
        Provider = Fabrikam
        {catalog}

        [Manufacturer]
        Fabrikam = Models{decorations}

        [Models]
        Fabrikam Audio = Install, USB\VID_0000&PID_0001

        [Models.NTx86]
        Fabrikam Audio = Install, USB\VID_0000&PID_0001
        """;

    [Fact]
    public void Parse_ReadsSectionsKeysAndValues()
    {
        var document = InfParser.Parse(ContosoNet);

        Assert.Equal(["Version", "Manufacturer", "Contoso.NTamd64.10.0...19041", "Contoso.NTarm64", "Strings"], document.SectionNames);
        Assert.Equal("$WINDOWS NT$", document.GetValue("version", "SIGNATURE"));
        Assert.Equal(["06/21/2024", "10.0.26100.1"], document.GetValues("Version", "DriverVer"));
        var model = Assert.Single(document.GetSection("Contoso.NTarm64"));
        Assert.Equal("%Device.Desc%", model.Key);
        Assert.Equal(["Install", @"PCI\VEN_1234&DEV_5678"], model.Values);
        Assert.Equal(20, model.LineNumber);
        Assert.Null(document.GetValue("Version", "Missing"));
        Assert.Empty(document.GetValues("Missing", "Key"));
        Assert.Empty(document.GetSection("Missing"));
    }

    [Fact]
    public void Parse_KeepsSemicolonsInsideQuotesAndStripsComments()
    {
        var document = InfParser.Parse("""
            [Strings]
            Desc = "A ; B" ; commentaire
            Other = valeur;commentaire collé
            """);

        Assert.Equal("A ; B", document.GetValue("Strings", "Desc"));
        Assert.Equal("valeur", document.GetValue("Strings", "Other"));
    }

    [Fact]
    public void Parse_JoinsContinuationLines()
    {
        var document = InfParser.Parse("[Install]\r\nCopyFiles = Files.Sys, \\ ; suite\r\n            Files.Inf,\\\r\n            Files.Dll\r\nAddReg = Reg\r\n");

        var lines = document.GetSection("Install");
        Assert.Equal(2, lines.Count);
        Assert.Equal("CopyFiles", lines[0].Key);
        Assert.Equal(["Files.Sys", "Files.Inf", "Files.Dll"], lines[0].Values);
        Assert.Equal(2, lines[0].LineNumber);
        Assert.Equal(5, lines[1].LineNumber);
    }

    [Fact]
    public void Parse_HandlesDoubledAndPartialQuotes()
    {
        var document = InfParser.Parse(""""
            [Strings]
            Quote = "Il dit ""bonjour"""
            Path = "C:\Program Files"\Contoso
            "Quoted Key" = 1
            Empty = , ,x
            """");

        Assert.Equal("Il dit \"bonjour\"", document.GetValue("Strings", "Quote"));
        Assert.Equal(@"C:\Program Files\Contoso", document.GetValue("Strings", "Path"));
        Assert.Equal("1", document.GetValue("Strings", "Quoted Key"));
        Assert.Equal(["", "", "x"], document.GetValues("Strings", "Empty"));
    }

    [Fact]
    public void Parse_IgnoresLinesBeforeTheFirstSectionAndMergesDuplicateSections()
    {
        var document = InfParser.Parse("""
            Orphan = 1
            [Strings]
            A = 1
            [Other]
            X = 1
            [strings]
            B = 2
            """);

        Assert.Equal(["Strings", "Other"], document.SectionNames);
        Assert.Equal(["A", "B"], document.GetSection("STRINGS").Select(l => l.Key));
        Assert.True(document.HasSection("other"));
    }

    [Fact]
    public void Parse_LinesWithoutEqualsHaveNoKey()
    {
        var line = Assert.Single(InfParser.Parse("[Files.Sys]\ncontoso.sys,,,2\n").GetSection("Files.Sys"));

        Assert.Null(line.Key);
        Assert.Equal(["contoso.sys", "", "", "2"], line.Values);
    }

    [Fact]
    public void Parse_ToleratesAnUnterminatedSectionHeaderAndATrailingContinuation()
    {
        var document = InfParser.Parse("[Version\nSignature = x\nLast = a, \\");

        Assert.Equal("x", document.GetValue("Version", "Signature"));
        Assert.Equal(["a", ""], document.GetValues("Version", "Last"));
    }

    [Fact]
    public void Substitute_UsesStringsThenUsEnglishThenOtherLanguages()
    {
        var document = InfParser.Parse("""
            [Version]
            Provider = %A%-%B%-%C%-%D%-100%%
            [Strings.040c]
            B = trois
            C = trois
            [Strings]
            A = un
            [Strings.0409]
            A = deux
            B = deux
            """);

        Assert.Equal("un-deux-trois-%D%-100%", document.GetValue("Version", "Provider"));
        Assert.Equal("50 %A", document.Substitute("50 %A"));
        Assert.Equal("sans jeton", document.Substitute("sans jeton"));
    }

    [Fact]
    public void Decode_RecognisesByteOrderMarks()
    {
        const string text = "[Version]\r\nProvider = Société\r\n";

        Assert.Equal(text, InfParser.Decode([.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)]));
        Assert.Equal(text, InfParser.Decode([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)]));
        Assert.Equal(text, InfParser.Decode([.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(text)]));
        Assert.Equal(text, InfParser.Decode([.. Encoding.UTF32.GetPreamble(), .. Encoding.UTF32.GetBytes(text)]));
    }

    [Fact]
    public void Decode_DetectsUtf16WithoutByteOrderMark()
    {
        const string text = "[Version]\r\nClass = Net\r\n";

        Assert.Equal(text, InfParser.Decode(Encoding.Unicode.GetBytes(text)));
        Assert.Equal(text, InfParser.Decode(Encoding.BigEndianUnicode.GetBytes(text)));
    }

    [Fact]
    public void Decode_FallsBackFromStrictUtf8ToLatin1()
    {
        Assert.Equal("Pilote réseau", InfParser.Decode(Encoding.UTF8.GetBytes("Pilote réseau")));
        Assert.Equal("Pilote réseau", InfParser.Decode(Encoding.Latin1.GetBytes("Pilote réseau")));
        Assert.Equal(string.Empty, InfParser.Decode([]));
    }

    [Fact]
    public void FromDocument_ReadsVersionMetadataAndDecoratedArchitectures()
    {
        var info = InfDriverInfo.FromDocument(@"D:\Drivers\Net\contoso.inf", InfParser.Parse(ContosoNet));

        Assert.True(info.IsReadable);
        Assert.Equal("contoso.inf", info.FileName);
        Assert.Equal("$WINDOWS NT$", info.Signature);
        Assert.Equal("Net", info.Class);
        Assert.Equal("{4d36e972-e325-11ce-bfc1-08002be10318}", info.ClassGuid);
        Assert.Equal("Contoso Ltd.", info.Provider);
        Assert.Equal("06/21/2024", info.DriverDate);
        Assert.Equal("10.0.26100.1", info.DriverVersion);
        Assert.Equal(["contoso.cat"], info.CatalogFiles);
        Assert.Equal([ImageArchitecture.Amd64, ImageArchitecture.Arm64], info.Architectures);
        Assert.True(info.HasManufacturerSection);
        Assert.Empty(info.Problems);
        Assert.True(info.SupportsArchitecture(ImageArchitecture.Amd64));
        Assert.False(info.SupportsArchitecture(ImageArchitecture.X86));
        Assert.Null(info.SupportsArchitecture(ImageArchitecture.Unknown));
    }

    [Fact]
    public void FromDocument_UndecoratedModelsOnlyApplyToX86()
    {
        Assert.Equal([ImageArchitecture.X86], InfDriverInfo.FromDocument(@"D:\a.inf", InfParser.Parse(LegacyInf())).Architectures);
        Assert.Equal([ImageArchitecture.X86], InfDriverInfo.FromDocument(@"D:\a.inf", InfParser.Parse(LegacyInf(", NTx86"))).Architectures);
    }

    [Fact]
    public void FromDocument_ReportsMissingModelSectionsAndCatalogs()
    {
        var info = InfDriverInfo.FromDocument(@"D:\a.inf", InfParser.Parse(LegacyInf(", NTamd64", catalog: string.Empty)));

        Assert.Equal([ImageArchitecture.Amd64], info.Architectures);
        Assert.Contains("section de modèles [Models.NTamd64] absente", info.Problems);
        Assert.Contains("aucun catalogue de signature (CatalogFile)", info.Problems);
    }

    [Fact]
    public void FromDocument_CollectsDecoratedCatalogFiles()
    {
        var info = InfDriverInfo.FromDocument(@"D:\a.inf", InfParser.Parse("""
            [Version]
            Signature = "$Chicago$"
            CatalogFile.NTamd64 = a64.cat
            CatalogFile.NTx86 = a32.cat
            CatalogFile.NTarm64 = A64.CAT
            [Manufacturer]
            M = Models, NTamd64, NTx86
            [Models.NTamd64]
            [Models.NTx86]
            """));

        Assert.Equal(["a64.cat", "a32.cat"], info.CatalogFiles);
        Assert.Equal([ImageArchitecture.X86, ImageArchitecture.Amd64], info.Architectures);
        Assert.Empty(info.Problems);
    }

    [Fact]
    public void FromDocument_NonPlugAndPlayDriverUsesDefaultInstallSections()
    {
        var info = InfDriverInfo.FromDocument(@"D:\Filter\filter.inf", InfParser.Parse("""
            [Version]
            Signature = "$Windows NT$"
            Class = ActivityMonitor
            CatalogFile = filter.cat
            [DefaultInstall.NTamd64]
            CopyFiles = Files
            [DefaultInstall.NTarm64]
            CopyFiles = Files
            """));

        Assert.False(info.HasManufacturerSection);
        Assert.Equal([ImageArchitecture.Amd64, ImageArchitecture.Arm64], info.Architectures);
        Assert.Equal(["aucune section [Manufacturer] : pilote non Plug-and-Play"], info.Problems);
    }

    [Fact]
    public void FromDocument_ReportsUnexpectedSignatureAndMissingVersion()
    {
        var unexpected = InfDriverInfo.FromDocument(@"D:\a.inf", InfParser.Parse("[Version]\nSignature = \"$Windows 95$\"\nCatalogFile = a.cat\n[Manufacturer]\nM = Models\n[Models]\n"));
        var noVersion = InfDriverInfo.FromDocument(@"D:\b.inf", InfParser.Parse("[Manufacturer]\nM = Models, NTamd64\n[Models.NTamd64]\n"));

        Assert.Equal(["signature inattendue $Windows 95$"], unexpected.Problems);
        Assert.Contains("section [Version] absente", noVersion.Problems);
        Assert.Equal([ImageArchitecture.Amd64], noVersion.Architectures);
    }

    [Fact]
    public void FromDocument_WithoutSectionsIsUnreadable()
    {
        var info = InfDriverInfo.FromDocument(@"d:/drivers/x.inf", InfParser.Parse("texte quelconque\n"));

        Assert.False(info.IsReadable);
        Assert.Equal(@"d:\drivers\x.inf", info.Path);
        Assert.Equal(["aucune section INF reconnue"], info.Problems);
        Assert.Null(info.SupportsArchitecture(ImageArchitecture.Amd64));
    }

    [Theory]
    [InlineData("NTamd64", ImageArchitecture.Amd64)]
    [InlineData("NTamd64.10.0...19041", ImageArchitecture.Amd64)]
    [InlineData(" ntAMD64 ", ImageArchitecture.Amd64)]
    [InlineData("NTx86", ImageArchitecture.X86)]
    [InlineData("NTx86.6.1", ImageArchitecture.X86)]
    [InlineData("NT", ImageArchitecture.X86)]
    [InlineData("NT.6.1", ImageArchitecture.X86)]
    [InlineData("NTarm64", ImageArchitecture.Arm64)]
    [InlineData("NTarm64.10.0...22000", ImageArchitecture.Arm64)]
    public void ParseDecoration_RecognisesPlatforms(string decoration, ImageArchitecture expected) =>
        Assert.Equal(expected, InfDriverInfo.ParseDecoration(decoration));

    [Theory]
    [InlineData("NTia64")]
    [InlineData("NTarm")]
    [InlineData("Windows")]
    [InlineData("")]
    public void ParseDecoration_RejectsOtherPlatforms(string decoration) =>
        Assert.Null(InfDriverInfo.ParseDecoration(decoration));

    [Fact]
    public void Scan_ListsInfFilesOfAFolder()
    {
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\Drivers\b\y.INF", LegacyInf())
            .AddText(@"D:\Drivers\a\x.inf", ContosoNet, Encoding.Unicode)
            .AddText(@"D:\Drivers\c.inf", ContosoNet)
            .AddText(@"D:\Drivers\readme.txt", "texte");

        var recursive = DriverScanner.Scan(inputs, @"D:\Drivers\", recurse: true);
        var flat = DriverScanner.Scan(inputs, @"D:\Drivers", recurse: false);

        Assert.True(recursive.Exists);
        Assert.True(recursive.IsDirectory);
        Assert.Equal(@"D:\Drivers", recursive.Path);
        Assert.Equal([@"D:\Drivers\a\x.inf", @"D:\Drivers\b\y.INF", @"D:\Drivers\c.inf"], recursive.Drivers.Select(d => d.Path));
        Assert.Equal([ImageArchitecture.Amd64, ImageArchitecture.Arm64], recursive.Drivers[0].Architectures);
        Assert.Equal([@"D:\Drivers\c.inf"], flat.Drivers.Select(d => d.Path));
    }

    [Fact]
    public void Scan_ReadsASingleFileAndReportsMissingPaths()
    {
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\Drivers\net.inf", ContosoNet, Encoding.BigEndianUnicode)
            .AddBytes(@"D:\Drivers\empty.inf", []);

        var file = DriverScanner.Scan(inputs, @"D:\Drivers\net.inf", recurse: true);
        var missing = DriverScanner.Scan(inputs, @"D:\Missing", recurse: true);
        var empty = DriverScanner.ReadInf(inputs, @"D:\Drivers\empty.inf");

        Assert.False(file.IsDirectory);
        Assert.Equal("Contoso Ltd.", Assert.Single(file.Drivers).Provider);
        Assert.False(missing.Exists);
        Assert.Empty(missing.Drivers);
        Assert.False(empty.IsReadable);
        Assert.Equal(["fichier illisible ou vide"], empty.Problems);
    }
}
