using Ntlike.Cli.Planning;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;

namespace Ntlike.Cli.Tests.Planning;

public sealed class SourceInspectorTests
{
    private const string Iso = @"D:\ISO\Win11 l'été.iso";

    private readonly FakeDismService _dism = new() { Images = [TestPresets.Edition(1, "Windows 11 Famille", "Core"), TestPresets.Edition()] };
    private readonly FakeProcessRunner _runner = new();
    private readonly MemoryFileSystem _files = new();
    private readonly List<string> _progress = [];

    [Fact]
    public async Task Iso_IsMountedReadThenDismounted()
    {
        _files.Add(Iso).Add(@"F:\sources\install.esd");
        _runner.Handler = r => FakeProcessRunner.Ok(Script(r).Contains("Mount-DiskImage -ImagePath $iso -Access ReadOnly", StringComparison.Ordinal)
            ? "NTLIKE-ATTACHED=False\r\nNTLIKE-DRIVE=F:\\\r\nNTLIKE-LABEL=CCCOMA_X64FRE_FR-FR_DV9\r\n"
            : string.Empty);

        var inspection = await InspectAsync(Iso);

        Assert.Equal(SourceKind.Iso, inspection.Kind);
        Assert.Equal(@"F:\sources\install.esd", inspection.ImageFile);
        Assert.Equal("CCCOMA_X64FRE_FR-FR_DV9", inspection.IsoLabel);
        Assert.Equal([1, 6], inspection.Images.Select(i => i.Index));
        Assert.All(inspection.Images, i => Assert.True(i.HasDetails));
        Assert.Equal(2, _runner.Requests.Count);
        Assert.Contains(@"$iso = 'D:\ISO\Win11 l''été.iso'", Script(_runner.Requests[0]));
        Assert.Contains("Dismount-DiskImage", Script(_runner.Requests[1]));
        Assert.Contains(_progress, p => p.StartsWith("Montage de l'ISO", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Iso_AlreadyMounted_IsLeftMounted()
    {
        _files.Add(Iso).Add(@"F:\sources\install.wim");
        _runner.Handler = _ => FakeProcessRunner.Ok("NTLIKE-ATTACHED=True\nNTLIKE-DRIVE=F:\\\nNTLIKE-LABEL=\n");

        var inspection = await InspectAsync(Iso);

        Assert.Null(inspection.IsoLabel);
        Assert.Single(_runner.Requests);
    }

    [Fact]
    public async Task Iso_IsDismountedWhenTheReadingFails()
    {
        _files.Add(Iso).Add(@"F:\autre.txt");
        _runner.Handler = r => FakeProcessRunner.Ok(Script(r).Contains("NTLIKE-DRIVE", StringComparison.Ordinal) ? "NTLIKE-ATTACHED=False\nNTLIKE-DRIVE=F:\\\n" : string.Empty);

        var error = await Assert.ThrowsAsync<CliException>(() => InspectAsync(Iso));

        Assert.Equal(ExitCodes.InvalidArguments, error.ExitCode);
        Assert.Contains("n'est pas un support Windows", error.Message);
        Assert.Contains("Dismount-DiskImage", Script(_runner.Requests[^1]));
    }

    [Fact]
    public async Task Iso_WithoutDriveLetter_IsExplainedAndDismounted()
    {
        _files.Add(Iso);
        _runner.Handler = _ => FakeProcessRunner.Ok("NTLIKE-ATTACHED=False\n");

        var error = await Assert.ThrowsAsync<CliException>(() => InspectAsync(Iso));

        Assert.Contains("lettre de lecteur", error.Message);
        Assert.Equal(2, _runner.Requests.Count);
    }

    [Fact]
    public async Task Iso_FailureOfTheDismount_DoesNotHideTheResult()
    {
        _files.Add(Iso).Add(@"F:\sources\install.wim");
        _runner.Handler = r => Script(r).Contains("NTLIKE-DRIVE", StringComparison.Ordinal)
            ? FakeProcessRunner.Ok("NTLIKE-ATTACHED=False\nNTLIKE-DRIVE=F:\\\n")
            : new ProcessResult(1, string.Empty, "Lecteur occupé.", TimeSpan.Zero);

        var inspection = await InspectAsync(Iso);

        Assert.Equal(2, inspection.Images.Count);
        Assert.Contains(_progress, p => p.Contains("Lecteur occupé.", StringComparison.Ordinal) && p.Contains("Éjectez", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Iso_MountFailure_ReportsThePowerShellMessage()
    {
        _files.Add(Iso);
        _runner.Handler = _ => new ProcessResult(1, string.Empty, "Le fichier est endommagé.\r\n", TimeSpan.Zero);

        var error = await Assert.ThrowsAsync<CliException>(() => InspectAsync(Iso));

        Assert.Equal(ExitCodes.ExecutionFailed, error.ExitCode);
        Assert.Equal("Montage de l'ISO impossible : Le fichier est endommagé.", error.Message);
    }

    [Fact]
    public async Task Folder_AndImageFile_AreReadWithoutPowerShell()
    {
        _files.Add(@"D:\Support\sources\install.swm").Add(@"D:\Images\install.wim");

        var folder = await InspectAsync(@"D:\Support");
        var file = await InspectAsync(@"D:\Images\install.wim", 6);

        Assert.Equal(SourceKind.MediaFolder, folder.Kind);
        Assert.Equal(@"D:\Support\sources\install.swm", folder.ImageFile);
        Assert.Equal(@"D:\Images\install.wim", file.ImageFile);
        Assert.False(file.Images[0].HasDetails);
        Assert.True(file.Images[1].HasDetails);
        Assert.Empty(_runner.Requests);
    }

    [Theory]
    [InlineData(@"D:\absent.iso", "ISO introuvable")]
    [InlineData(@"D:\absent.wim", "Fichier image introuvable")]
    [InlineData(@"D:\absent", "Source introuvable")]
    public async Task MissingSource_IsAUsageError(string source, string message)
    {
        var error = await Assert.ThrowsAsync<CliException>(() => InspectAsync(source));

        Assert.Equal(ExitCodes.InvalidArguments, error.ExitCode);
        Assert.Contains(message, error.Message);
        Assert.Empty(_runner.Requests);
    }

    private static string Script(ProcessRequest request) => PowerShellInline.DecodeScript(request) ?? string.Empty;

    private Task<SourceInspection> InspectAsync(string source, params int[] indexes) =>
        new SourceInspector(_dism, _runner, _files, DefaultToolLocator.Instance).InspectAsync(source, indexes, _progress.Add);
}
