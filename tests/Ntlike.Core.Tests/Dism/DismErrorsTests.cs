using Ntlike.Core.Dism;

namespace Ntlike.Core.Tests.Dism;

public class DismErrorsTests
{
    [Theory]
    [InlineData("0x800f081f", "CBS_E_SOURCE_MISSING")]
    [InlineData("0x800F081F", "CBS_E_SOURCE_MISSING")]
    [InlineData("-2146498529", "CBS_E_SOURCE_MISSING")]
    [InlineData("87", "ERROR_INVALID_PARAMETER")]
    [InlineData("0x80070057", "ERROR_INVALID_PARAMETER")]
    [InlineData("0x00000057", "ERROR_INVALID_PARAMETER")]
    [InlineData("5", "ERROR_ACCESS_DENIED")]
    [InlineData("0x80070005", "ERROR_ACCESS_DENIED")]
    [InlineData("0x80073712", "ERROR_SXS_COMPONENT_STORE_CORRUPT")]
    [InlineData("14098", "ERROR_SXS_COMPONENT_STORE_CORRUPT")]
    [InlineData("0x80073CF2", "ERROR_INSTALL_INVALID_PACKAGE")]
    [InlineData("0xc1510114", "DISMAPI_E_NEEDS_REMOUNT")]
    [InlineData("0x800F0823", "CBS_E_NEW_SERVICING_STACK_REQUIRED")]
    [InlineData("0x8007007E", "ERROR_MOD_NOT_FOUND")]
    [InlineData("0x80070BC9", "ERROR_FAIL_REBOOT_REQUIRED")]
    [InlineData("3010", "ERROR_SUCCESS_REBOOT_REQUIRED")]
    public void Find_ByCodeText_AcceptsHexDecimalAndSignedForms(string code, string expectedName) =>
        Assert.Equal(expectedName, DismErrors.Find(code)?.SymbolicName);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("pas un code")]
    [InlineData("0x12345678")]
    [InlineData("424242")]
    public void Find_UnknownOrInvalid_ReturnsNull(string? code) => Assert.Null(DismErrors.Find(code));

    [Fact]
    public void FindByExitCode_NegativeHResult_IsNormalized()
    {
        var entry = DismErrors.FindByExitCode(unchecked((int)0x800F081F));

        Assert.NotNull(entry);
        Assert.Equal(0x800F081Fu, entry.Code);
        Assert.Equal(-2146498529, entry.ExitCode);
        Assert.Equal("0x800F081F", entry.CodeText);
        Assert.False(entry.IsWin32);
        Assert.Equal(0x800F081Fu, entry.HResult);
    }

    [Fact]
    public void Win32Entry_ExposesHResultAndDecimalText()
    {
        var entry = DismErrors.Find(87u);

        Assert.NotNull(entry);
        Assert.True(entry.IsWin32);
        Assert.Equal(0x80070057u, entry.HResult);
        Assert.Equal("87", entry.CodeText);
        Assert.Equal(87, entry.ExitCode);
        Assert.Same(entry, DismErrors.Find(0x80070057u));
    }

    [Theory]
    [InlineData(0u, "0")]
    [InlineData(87u, "87")]
    [InlineData(0xFFFFu, "65535")]
    [InlineData(0x10000u, "0x00010000")]
    [InlineData(0x800F081Fu, "0x800F081F")]
    public void FormatCode_UsesDismConvention(uint code, string expected) => Assert.Equal(expected, DismErrors.FormatCode(code));

    [Theory]
    [InlineData(0x80070057u, 87u)]
    [InlineData(0x80070005u, 5u)]
    [InlineData(0x800F081Fu, 0x800F081Fu)]
    [InlineData(87u, 87u)]
    public void Normalize_FoldsWin32HResults(uint code, uint expected) => Assert.Equal(expected, DismErrors.Normalize(code));

    [Theory]
    [InlineData(0, true)]
    [InlineData(3010, true)]
    [InlineData(1, false)]
    [InlineData(87, false)]
    [InlineData(-2146498529, false)]
    public void IsSuccessExitCode_AcceptsZeroAnd3010(int exitCode, bool expected) =>
        Assert.Equal(expected, DismErrors.IsSuccessExitCode(exitCode));

    [Fact]
    public void Catalog_HasUniqueNormalizedCodesAndFrenchTexts()
    {
        var codes = DismErrors.All.Select(e => DismErrors.Normalize(e.Code)).ToList();

        Assert.Equal(codes.Count, codes.Distinct().Count());
        Assert.All(DismErrors.All, e =>
        {
            Assert.False(string.IsNullOrWhiteSpace(e.Explanation));
            Assert.False(string.IsNullOrWhiteSpace(e.Remediation));
            Assert.Equal(DismErrors.Normalize(e.Code), e.Code);
            Assert.StartsWith(e.Explanation, e.FullText, StringComparison.Ordinal);
            Assert.Contains("Solution : ", e.FullText, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(0x800F081Fu)]
    [InlineData(0x800F0906u)]
    [InlineData(0x800F0907u)]
    [InlineData(0x800F0922u)]
    [InlineData(0x800F0954u)]
    [InlineData(0x800F0950u)]
    [InlineData(0x800F0838u)]
    [InlineData(0x800F0823u)]
    [InlineData(0x800F0985u)]
    [InlineData(0x800F0806u)]
    [InlineData(0x800F082Fu)]
    [InlineData(0x800F0820u)]
    [InlineData(0x800F0805u)]
    [InlineData(0x800F080Cu)]
    [InlineData(0x800F0831u)]
    [InlineData(0x8007007Eu)]
    [InlineData(0xC1420117u)]
    [InlineData(0xC1420115u)]
    [InlineData(0xC1420127u)]
    [InlineData(0xC142011Cu)]
    [InlineData(0xC1420121u)]
    [InlineData(0xC1510111u)]
    [InlineData(0xC1510114u)]
    [InlineData(5u)]
    [InlineData(13u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(183u)]
    [InlineData(0x80073CF2u)]
    [InlineData(87u)]
    [InlineData(50u)]
    [InlineData(11u)]
    [InlineData(112u)]
    [InlineData(740u)]
    [InlineData(1392u)]
    [InlineData(1450u)]
    [InlineData(1726u)]
    [InlineData(3010u)]
    [InlineData(1641u)]
    [InlineData(4350u)]
    [InlineData(0x80070BC9u)]
    [InlineData(0x80073712u)]
    [InlineData(0x800F0830u)]
    [InlineData(0xC004000Du)]
    public void Catalog_CoversResearchedCodes(uint code) => Assert.NotNull(DismErrors.Find(code));

    [Fact]
    public void SuccessEntries_AreFlagged()
    {
        Assert.True(DismErrors.Find(3010u)!.IsSuccess);
        Assert.True(DismErrors.Find(1641u)!.IsSuccess);
        Assert.False(DismErrors.Find(87u)!.IsSuccess);
    }

    [Theory]
    [InlineData(0, "/Image:C:\\M /Get-Packages", true)]
    [InlineData(3010, "/Image:C:\\M /Add-Package /PackagePath:a.cab", true)]
    [InlineData(1641, "/Image:C:\\M /Add-Package /PackagePath:a.cab", false)]
    [InlineData(1641, "/Online /Add-Package /PackagePath:a.cab", true)]
    [InlineData(1641, "/english /online /Enable-Feature /FeatureName:NetFx3", true)]
    [InlineData(1641, "/Image:\"D:\\/Online\" /Get-Packages", false)]
    [InlineData(1641, null, false)]
    [InlineData(42, "/Online /Remove-Package /PackageName:x", false)]
    [InlineData(127, "/Online /Remove-Package /PackageName:x", false)]
    public void IsSuccessExitCode_AcceptsRebootInitiatedOnlineOnly(int exitCode, string? arguments, bool expected) =>
        Assert.Equal(expected, DismErrors.IsSuccessExitCode(exitCode, arguments));

    [Fact]
    public void AccessDenied_GivesTheDocumentedWorkaround()
    {
        var apply = DismErrors.CreateException(5, "Error: 5\r\n\r\nAccess is denied.", "/Apply-Image /ImageFile:C:\\a.wim /Index:1 /ApplyDir:D:\\").Explanation;
        var mount = DismErrors.CreateException(5, "Error: 5\r\n\r\nAccess is denied.", "/Mount-Image /ImageFile:C:\\a.wim").Explanation;

        Assert.DoesNotContain("/EA", apply, StringComparison.Ordinal);
        Assert.Contains("KB3179598", apply, StringComparison.Ordinal);
        Assert.Contains("capturez-la sans ce paquet", apply, StringComparison.Ordinal);
        Assert.DoesNotContain("KB3179598", mount, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidParameter_ExplainsCompactOsImages()
    {
        var apply = DismErrors.CreateException(87, "Error: 87", "/Apply-Image /ImageFile:C:\\a.wim /Index:1 /ApplyDir:D:\\").Explanation;

        Assert.Contains("au moins aussi récent que l'image (ADK)", apply, StringComparison.Ordinal);
        Assert.Contains("Compact OS", apply, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0xC1420115u)]
    [InlineData(0xC1420127u)]
    [InlineData(0xC142011Cu)]
    [InlineData(0xC1510111u)]
    public void UnconfirmedMountCodes_HaveNoNameAndGiveTheDismLog(uint code)
    {
        var entry = DismErrors.Find(code)!;

        Assert.Null(entry.SymbolicName);
        Assert.EndsWith(@"Journal DISM : C:\L\dism.log", DismErrors.CreateException(unchecked((int)code), null, "/Mount-Image", @"C:\L\dism.log").Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x800F0922u)]
    [InlineData(0x800F0920u)]
    public void OfflineServicingAdvice_ReadsTheDismLogBeforeCbsLog(uint code)
    {
        var remediation = DismErrors.Find(code)!.Remediation;

        var dism = remediation.IndexOf("journal DISM", StringComparison.Ordinal);
        var cbs = remediation.IndexOf("CBS.log", StringComparison.Ordinal);
        Assert.InRange(dism, 0, cbs - 1);
    }

    [Fact]
    public void Texts_AreShort() => Assert.All(DismErrors.All, e =>
    {
        Assert.InRange(e.Explanation.Length, 1, 120);
        Assert.InRange(e.Remediation.Length, 1, 120);
        Assert.InRange(e.ApplyImageNote?.Length ?? 0, 0, 120);
    });

    [Fact]
    public void PendingOperations_AreMatchedByCodeWithoutUnverifiedName() => Assert.Null(DismErrors.Find(0x800F0806u)!.SymbolicName);

    [Fact]
    public void CreateException_FromVerbatimSourceMissingOutput_UsesDismCodeMessageAndLog()
    {
        var output = DismSamples.Read("error-source-missing-sa.txt");

        var ex = DismErrors.CreateException(unchecked((int)0x800F081F), output, "/Online /Cleanup-Image /RestoreHealth /English", @"C:\NTLike\Logs\dism.log");

        Assert.Equal(-2146498529, ex.ExitCode);
        Assert.Equal("0x800f081f", ex.ErrorCode);
        Assert.Same(output, ex.Output);
        Assert.StartsWith("L'opération DISM /Cleanup-Image a échoué (erreur 0x800f081f, CBS_E_SOURCE_MISSING) : The source files could not be found. Use the \"Source\" option", ex.Message, StringComparison.Ordinal);
        Assert.EndsWith(@"Journal DISM : C:\NTLike\Logs\dism.log", ex.Message, StringComparison.Ordinal);
        Assert.NotNull(ex.Explanation);
        Assert.Contains("introuvables", ex.Explanation, StringComparison.Ordinal);
        Assert.Contains("Solution : ", ex.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateException_LogPathFromOutput_WinsOverHint()
    {
        var output = DismSamples.Read("error-pending.txt");

        var ex = DismErrors.CreateException(unchecked((int)0x800F0806), output, "/Image:\"C:\\M\" /Enable-Feature /FeatureName:NetFx3 /All", @"C:\NTLike\Logs\dism.log");

        Assert.Equal("0x800f0806", ex.ErrorCode);
        Assert.Equal(
            @"L'opération DISM /Enable-Feature a échoué (erreur 0x800f0806) : The operation could not be completed due to pending operations. Journal DISM : C:\tiny11\tiny11-c147b000c50344c1b65e8656fc5c38b9\dism.log",
            ex.Message);
        Assert.Contains("/RevertPendingActions", ex.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateException_DecimalWin32Error_KeepsDisplayedCode()
    {
        var output = DismSamples.Read("error-50.txt");

        var ex = DismErrors.CreateException(50, output, "/Image:\"C:\\Mount\" /Enable-Feature /FeatureName:Foo");

        Assert.Equal("50", ex.ErrorCode);
        Assert.Contains("/Enable-Feature", ex.Message, StringComparison.Ordinal);
        Assert.Contains("ERROR_NOT_SUPPORTED", ex.Message, StringComparison.Ordinal);
        Assert.Contains("/All", ex.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateException_WithoutErrorLine_FallsBackToExitCodeAndCatalog()
    {
        var ex = DismErrors.CreateException(87, "Deployment Image Servicing and Management tool\nVersion: 10.0.26100.1\n", null, @"C:\NTLike\Logs\dism.log");

        Assert.Equal("87", ex.ErrorCode);
        Assert.Equal(
            @"La commande DISM a échoué (erreur 87, ERROR_INVALID_PARAMETER) : Le paramètre est incorrect. Journal DISM : C:\NTLike\Logs\dism.log",
            ex.Message);
        Assert.Contains("Solution : ", ex.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateException_NegativeExitCodeWithoutOutput_FormatsHex()
    {
        var ex = DismErrors.CreateException(unchecked((int)0xC1510114), string.Empty, "/Image:\"C:\\M\" /Get-Packages");

        Assert.Equal("0xC1510114", ex.ErrorCode);
        Assert.Equal("L'opération DISM /Get-Packages a échoué (erreur 0xC1510114, DISMAPI_E_NEEDS_REMOUNT) : L'image doit être remontée avant toute opération de maintenance.", ex.Message);
        Assert.Contains("/Remount-Image", ex.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void CreateException_UnknownCode_PointsToLog()
    {
        var ex = DismErrors.CreateException(1234567, "Error: 1234567\n\nSomething odd happened.\n", "/Get-MountedImageInfo", @"C:\L\dism.log");

        Assert.Equal("1234567", ex.ErrorCode);
        Assert.Equal(@"L'opération DISM /Get-MountedImageInfo a échoué (erreur 1234567) : Something odd happened. Journal DISM : C:\L\dism.log", ex.Message);
        Assert.Equal(@"Code d'erreur absent du catalogue NTLike : consultez le journal DISM (C:\L\dism.log).", ex.Explanation);
    }

    [Fact]
    public void CreateException_NullOutput_IsTolerated()
    {
        var ex = DismErrors.CreateException(1, null);

        Assert.Equal("1", ex.ErrorCode);
        Assert.Equal("La commande DISM a échoué (erreur 1).", ex.Message);
        Assert.Equal(string.Empty, ex.Output);
    }

    [Theory]
    [InlineData("/Image:\"C:\\Mount\" /English /LogPath:\"C:\\l.log\" /Add-Package /PackagePath:\"x.msu\"", "/Add-Package")]
    [InlineData("/English /Mount-Image /ImageFile:\"a.wim\" /Index:1 /MountDir:\"C:\\M\"", "/Mount-Image")]
    [InlineData("/Online /Cleanup-Image /RestoreHealth", "/Cleanup-Image")]
    [InlineData("/Get-WimInfo /WimFile:a.wim", "/Get-WimInfo")]
    [InlineData("/English /LogLevel:4", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OperationName_SkipsGlobalOptions(string? arguments, string? expected) =>
        Assert.Equal(expected, DismErrors.OperationName(arguments));
}
