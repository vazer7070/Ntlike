using Ntlike.Core.Media;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Media;

/// <summary>Lignes de commande oscdimg de référence (commande KB947024, guillemets dans -bootdata comme W10UI).</summary>
public class OscdimgCommandLineTests
{
    private const string Media = @"C:\NTLike\Media";
    private const string Iso = @"C:\NTLike\Output\Test.iso";

    [Theory]
    [InlineData(IsoBootMode.BiosAndUefi, false, IsoBootCertificate.Pca2011,
        """-m -o -u2 -udfver102 -lNTLIKE_WIN -bootdata:2#p0,e,b"C:\NTLike\Media\boot\etfsboot.com"#pEF,e,b"C:\NTLike\Media\efi\microsoft\boot\efisys.bin" "C:\NTLike\Media" "C:\NTLike\Output\Test.iso" """)]
    [InlineData(IsoBootMode.BiosAndUefi, true, IsoBootCertificate.Pca2011,
        """-m -o -u2 -udfver102 -lNTLIKE_WIN -bootdata:2#p0,e,b"C:\NTLike\Media\boot\etfsboot.com"#pEF,e,b"C:\NTLike\Media\efi\microsoft\boot\efisys_noprompt.bin" "C:\NTLike\Media" "C:\NTLike\Output\Test.iso" """)]
    [InlineData(IsoBootMode.UefiOnly, false, IsoBootCertificate.Pca2011,
        """-m -o -u2 -udfver102 -lNTLIKE_WIN -bootdata:1#pEF,e,b"C:\NTLike\Media\efi\microsoft\boot\efisys.bin" "C:\NTLike\Media" "C:\NTLike\Output\Test.iso" """)]
    [InlineData(IsoBootMode.UefiOnly, true, IsoBootCertificate.Pca2011,
        """-m -o -u2 -udfver102 -lNTLIKE_WIN -bootdata:1#pEF,e,b"C:\NTLike\Media\efi\microsoft\boot\efisys_noprompt.bin" "C:\NTLike\Media" "C:\NTLike\Output\Test.iso" """)]
    [InlineData(IsoBootMode.BiosAndUefi, false, IsoBootCertificate.UefiCa2023,
        """-m -o -u2 -udfver102 -lNTLIKE_WIN -bootdata:2#p0,e,b"C:\NTLike\Media\boot\etfsboot.com"#pEF,e,b"C:\NTLike\Media\efi\microsoft\boot\efisys_EX.bin" "C:\NTLike\Media" "C:\NTLike\Output\Test.iso" """)]
    [InlineData(IsoBootMode.BiosAndUefi, true, IsoBootCertificate.UefiCa2023,
        """-m -o -u2 -udfver102 -lNTLIKE_WIN -bootdata:2#p0,e,b"C:\NTLike\Media\boot\etfsboot.com"#pEF,e,b"C:\NTLike\Media\efi\microsoft\boot\efisys_noprompt_EX.bin" "C:\NTLike\Media" "C:\NTLike\Output\Test.iso" """)]
    [InlineData(IsoBootMode.UefiOnly, false, IsoBootCertificate.UefiCa2023,
        """-m -o -u2 -udfver102 -lNTLIKE_WIN -bootdata:1#pEF,e,b"C:\NTLike\Media\efi\microsoft\boot\efisys_EX.bin" "C:\NTLike\Media" "C:\NTLike\Output\Test.iso" """)]
    [InlineData(IsoBootMode.UefiOnly, true, IsoBootCertificate.UefiCa2023,
        """-m -o -u2 -udfver102 -lNTLIKE_WIN -bootdata:1#pEF,e,b"C:\NTLike\Media\efi\microsoft\boot\efisys_noprompt_EX.bin" "C:\NTLike\Media" "C:\NTLike\Output\Test.iso" """)]
    [InlineData(IsoBootMode.BiosAndUefi, false, IsoBootCertificate.Auto,
        """-m -o -u2 -udfver102 -lNTLIKE_WIN -bootdata:2#p0,e,b"C:\NTLike\Media\boot\etfsboot.com"#pEF,e,b"C:\NTLike\Media\efi\microsoft\boot\efisys_EX.bin" "C:\NTLike\Media" "C:\NTLike\Output\Test.iso" """)]
    [InlineData(IsoBootMode.BiosAndUefi, true, IsoBootCertificate.Auto,
        """-m -o -u2 -udfver102 -lNTLIKE_WIN -bootdata:2#p0,e,b"C:\NTLike\Media\boot\etfsboot.com"#pEF,e,b"C:\NTLike\Media\efi\microsoft\boot\efisys_noprompt_EX.bin" "C:\NTLike\Media" "C:\NTLike\Output\Test.iso" """)]
    public void PreferredCandidate_GoldenCommandLine(IsoBootMode mode, bool noPrompt, IsoBootCertificate certificate, string expected)
    {
        var candidate = IsoBootFiles.Candidates(Media, new IsoBootSettings(mode, noPrompt, certificate))[0];

        Assert.Equal(expected.TrimEnd(), OscdimgCommandLine.Build(Media, Iso, "NTLIKE_WIN", candidate));
    }

    [Fact]
    public void Build_ReproducesResearchReportExamples()
    {
        Assert.Equal(
            """-m -o -u2 -udfver102 -lNTLIKE_X64 -bootdata:2#p0,e,b"C:\w\media\boot\etfsboot.com"#pEF,e,b"C:\w\media\efi\microsoft\boot\efisys_noprompt.bin" "C:\w\media" "C:\w\out\ntlike.iso" """.TrimEnd(),
            OscdimgCommandLine.Build(@"C:\w\media", @"C:\w\out\ntlike.iso", "NTLIKE_X64",
                @"C:\w\media\boot\etfsboot.com", @"C:\w\media\efi\microsoft\boot\efisys_noprompt.bin"));
        Assert.Equal(
            """-m -o -u2 -udfver102 -lNTLIKE_A64 -bootdata:1#pEF,e,b"C:\w\media\efi\microsoft\boot\efisys.bin" "C:\w\media" "C:\w\out\ntlike-arm64.iso" """.TrimEnd(),
            OscdimgCommandLine.Build(@"C:\w\media", @"C:\w\out\ntlike-arm64.iso", "NTLIKE_A64",
                null, @"C:\w\media\efi\microsoft\boot\efisys.bin"));
    }

    [Fact]
    public void Build_ArgumentsSplitAsOscdimgExpects()
    {
        var arguments = OscdimgCommandLine.Build(@"D:\Mes ISO\Media\", @"D:\Mes ISO\Sortie\Windows 11.iso", "WIN11",
            @"D:\Mes ISO\Media\boot\etfsboot.com", @"D:\Mes ISO\Media\efi\microsoft\boot\efisys.bin");

        string[] expected =
        [
            "-m", "-o", "-u2", "-udfver102", "-lWIN11",
            @"-bootdata:2#p0,e,bD:\Mes ISO\Media\boot\etfsboot.com#pEF,e,bD:\Mes ISO\Media\efi\microsoft\boot\efisys.bin",
            @"D:\Mes ISO\Media",
            @"D:\Mes ISO\Sortie\Windows 11.iso",
        ];
        Assert.Equal(expected, CommandLine.Split(arguments));
    }

    [Fact]
    public void Build_DriveRootSourceKeepsItsBackslash()
    {
        var arguments = OscdimgCommandLine.Build(@"E:\", @"D:\out.iso", "WIN", null, @"E:\efi\microsoft\boot\efisys.bin");

        Assert.EndsWith(""" "E:\\" "D:\out.iso" """.TrimEnd(), arguments, StringComparison.Ordinal);
        Assert.Equal(@"E:\", CommandLine.Split(arguments)[^2]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("MON ISO")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456")]
    [InlineData("É")]
    public void Build_RejectsInvalidLabel(string label) =>
        Assert.Throws<ArgumentException>(() => OscdimgCommandLine.Build(Media, Iso, label, null, @"C:\NTLike\Media\efi\microsoft\boot\efisys.bin"));

    [Fact]
    public void Build_RejectsQuotesInPaths()
    {
        Assert.Throws<ArgumentException>(() => OscdimgCommandLine.Build(Media, "C:\\a\"b.iso", "WIN", null, @"C:\x\efisys.bin"));
        Assert.Throws<ArgumentException>(() => OscdimgCommandLine.Build(Media, Iso, "WIN", "C:\\\"x", @"C:\x\efisys.bin"));
        Assert.Throws<ArgumentException>(() => OscdimgCommandLine.Build(" ", Iso, "WIN", null, @"C:\x\efisys.bin"));
    }
}
