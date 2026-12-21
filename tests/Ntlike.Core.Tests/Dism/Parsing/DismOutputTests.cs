using Ntlike.Core.Dism.Parsing;

namespace Ntlike.Core.Tests.Dism.Parsing;

public class DismOutputTests
{
    [Theory]
    [InlineData("a\nb\nc", new[] { "a", "b", "c" })]
    [InlineData("a\r\nb\r\nc\r\n", new[] { "a", "b", "c" })]
    [InlineData("a\rb\r\nc", new[] { "a", "b", "c" })]
    [InlineData("a\n\nb", new[] { "a", "", "b" })]
    [InlineData("seule", new[] { "seule" })]
    public void SplitLines_TreatsCrLfAndBareCrAsTerminators(string text, string[] expected) =>
        Assert.Equal(expected, DismOutput.SplitLines(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void SplitLines_EmptyInput_ReturnsNoLine(string? text) => Assert.Empty(DismOutput.SplitLines(text));

    [Fact]
    public void SplitLines_ProgressRedraws_BecomeSeparateLines()
    {
        var lines = DismOutput.SplitLines(DismSamples.ProgressRedraw);

        Assert.Equal(
            [
                string.Empty,
                "[==                         4.0%                           ]",
                "[=====                     10.0%                           ]",
                "[=============             45,5%                           ]",
                "[==========================100.0%==========================] The restore operation completed successfully.",
                "The operation completed successfully.",
            ],
            lines);
    }

    [Theory]
    [InlineData("lf")]
    [InlineData("crlf")]
    public void RestoreHealthSample_IsSuccessWithVersions(string endings)
    {
        var text = DismSamples.WithLineEndings(DismSamples.Read("restorehealth-success.txt"), endings);

        var summary = DismOutput.Analyze(text);

        Assert.True(summary.Succeeded);
        Assert.Equal("10.0.16299.15", summary.DismVersion);
        Assert.Equal("10.0.16299.309", summary.ImageVersion);
        Assert.Null(summary.Error);
        Assert.Equal(100, summary.LastProgress);
    }

    [Fact]
    public void ProgressRedraw_LastProgressAndSuccess()
    {
        var summary = DismOutput.Analyze(DismSamples.ProgressRedraw);

        Assert.True(summary.Succeeded);
        Assert.Equal(100, summary.LastProgress);
    }

    [Theory]
    [InlineData("The operation completed successfully.", true)]
    [InlineData("  the operation  completed successfully.  ", true)]
    [InlineData("[==========================100.0%==========================] The operation completed successfully.", true)]
    [InlineData("The operation completed.", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSuccessLine_ToleratesCaseSpacesAndProgressPrefix(string? line, bool expected) =>
        Assert.Equal(expected, DismOutput.IsSuccessLine(line));

    [Fact]
    public void FindError_SourceMissingSample_ReadsHexCodeAndMessage()
    {
        var error = DismOutput.FindError(DismSamples.Read("error-source-missing-sa.txt"));

        Assert.NotNull(error);
        Assert.Equal("0x800f081f", error.CodeText);
        Assert.Equal(0x800F081Fu, error.Code);
        Assert.StartsWith("The source files could not be found. Use the \"Source\" option", error.Message);
        Assert.EndsWith("see Configure a Windows Repair Source.", error.Message);
        Assert.Null(error.LogPath);
    }

    [Theory]
    [InlineData("lf")]
    [InlineData("crlf")]
    public void FindError_PendingSample_ReadsCodeMessageAndLogPath(string endings)
    {
        var text = DismSamples.WithLineEndings(DismSamples.Read("error-pending.txt"), endings);

        var summary = DismOutput.Analyze(text);

        Assert.False(summary.Succeeded);
        Assert.Equal("10.0.26100.8972", summary.DismVersion);
        Assert.Equal("10.0.26300.9457", summary.ImageVersion);
        Assert.NotNull(summary.Error);
        Assert.Equal("0x800f0806", summary.Error.CodeText);
        Assert.Equal(0x800F0806u, summary.Error.Code);
        Assert.Equal("The operation could not be completed due to pending operations.", summary.Error.Message);
        Assert.Equal(@"C:\tiny11\tiny11-c147b000c50344c1b65e8656fc5c38b9\dism.log", summary.Error.LogPath);
        Assert.Equal(summary.Error.LogPath, summary.LogPath);
    }

    [Fact]
    public void FindError_Win32Sample_IgnoresRefertoLogLine()
    {
        var error = DismOutput.FindError(DismSamples.Read("error-50.txt"));

        Assert.NotNull(error);
        Assert.Equal("50", error.CodeText);
        Assert.Equal(50u, error.Code);
        Assert.Equal("The request is not supported.", error.Message);
        Assert.Equal(@"C:\Windows\Logs\DISM\dism.log", error.LogPath);
    }

    [Fact]
    public void FindError_KeepsLastErrorAndToleratesSpaces()
    {
        const string text = "Error: 87\n\nThe option is unknown.\n\nError : 0xC1420117 \nThe directory could not be completely unmounted.\n";

        var error = DismOutput.FindError(text);

        Assert.NotNull(error);
        Assert.Equal("0xC1420117", error.CodeText);
        Assert.Equal(0xC1420117u, error.Code);
        Assert.Equal("The directory could not be completely unmounted.", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("The operation completed successfully.")]
    [InlineData("Errors: none")]
    [InlineData("An error occurred")]
    public void FindError_NoErrorLine_ReturnsNull(string text) => Assert.Null(DismOutput.FindError(text));

    [Fact]
    public void FindError_ErrorWithoutMessage_HasNullMessage()
    {
        var error = DismOutput.FindError("Error: 0x80070005\r\n");

        Assert.NotNull(error);
        Assert.Null(error.Message);
        Assert.Equal(0x80070005u, error.Code);
    }

    [Theory]
    [InlineData("0x800f081f", 0x800F081Fu)]
    [InlineData("0X800F0806", 0x800F0806u)]
    [InlineData("87", 87u)]
    [InlineData(" 3010 ", 3010u)]
    [InlineData("-2146498529", 0x800F081Fu)]
    [InlineData("-2146498554", 0x800F0806u)]
    public void TryParseErrorCode_AcceptsHexDecimalAndSignedExitCodes(string text, uint expected)
    {
        Assert.True(DismOutput.TryParseErrorCode(text, out var code));
        Assert.Equal(expected, code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0x")]
    [InlineData("0x1FFFFFFFF")]
    [InlineData("abc")]
    [InlineData("99999999999")]
    public void TryParseErrorCode_RejectsInvalidText(string? text) => Assert.False(DismOutput.TryParseErrorCode(text, out _));

    [Fact]
    public void FindLogPath_TrimsFinalPeriod() =>
        Assert.Equal(@"C:\Logs\dism.log", DismOutput.FindLogPath("The DISM log file can be found at C:\\Logs\\dism.log.\n"));

    [Fact]
    public void Versions_AbsentFromUnrelatedText_AreNull()
    {
        Assert.Null(DismOutput.FindDismVersion("Version : 10.0.26100\n"));
        Assert.Null(DismOutput.FindImageVersion("Index : 1\n"));
    }
}
