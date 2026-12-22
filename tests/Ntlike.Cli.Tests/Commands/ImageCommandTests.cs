using System.Text.Json;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Imaging;

namespace Ntlike.Cli.Tests.Commands;

public sealed class ImageCommandTests : IDisposable
{
    private const string Wim = @"D:\Images\install.wim";

    private readonly CliTestHost _host = CliTestHost.Windows();

    public ImageCommandTests()
    {
        _host.Dism.Images = [TestPresets.Edition(1, "Windows 11 Famille", "Core"), TestPresets.Edition()];
        _host.Files.Add(Wim);
    }

    public void Dispose() => _host.Dispose();

    [Fact]
    public void Info_PrintsTheEditionsOfAMediaFolder()
    {
        _host.Files.Add(@"D:\Support\sources\install.wim");

        var result = _host.Run("info", @"D:\Support");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("support d'installation", result.Output);
        Assert.Contains("Windows 11 Pro", result.Output);
        Assert.Contains("Professional", result.Output);
        Assert.Contains("x64", result.Output);
        Assert.Contains("26100.4946", result.Output);
        Assert.Contains("fr-FR", result.Output);
        Assert.Contains("17,2 Go", result.Output);
        Assert.Contains("Lecture des éditions", result.Errors);
    }

    [Fact]
    public void Info_Json_MountsTheIsoAndListsTheRequestedEdition()
    {
        _host.Files.Add(@"D:\ISO\Win11.iso").Add(@"F:\sources\install.esd");
        _host.Runner.Handler = _ => FakeProcessRunner.Ok("NTLIKE-ATTACHED=False\nNTLIKE-DRIVE=F:\\\nNTLIKE-LABEL=CCCOMA\n");

        var result = _host.Run("info", @"D:\ISO\Win11.iso", "--index", "6", "--json");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        using var document = JsonDocument.Parse(result.Output);
        var root = document.RootElement;
        Assert.Equal("iso", root.GetProperty("kind").GetString());
        Assert.Equal(@"D:\ISO\Win11.iso", root.GetProperty("source").GetString());
        Assert.Equal(@"F:\sources\install.esd", root.GetProperty("imageFile").GetString());
        Assert.Equal("CCCOMA", root.GetProperty("isoLabel").GetString());
        var edition = Assert.Single(root.GetProperty("editions").EnumerateArray());
        Assert.Equal(6, edition.GetProperty("index").GetInt32());
        Assert.Equal("amd64", edition.GetProperty("architecture").GetString());
        Assert.Equal(26100, edition.GetProperty("build").GetInt32());
        Assert.Equal(4946, edition.GetProperty("revision").GetInt32());
        Assert.Equal(["fr-FR"], edition.GetProperty("languages").EnumerateArray().Select(l => l.GetString()!));
        Assert.Contains("Montage de l'ISO", result.Errors);
        Assert.Equal(2, _host.Runner.Requests.Count);
    }

    [Fact]
    public void Info_UnknownIndex_ListsTheAvailableOnes()
    {
        var result = _host.Run("info", Wim, "--index", "9");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("Index absent", result.Errors);
        Assert.Contains("6 — Windows 11 Pro", result.Errors);
        Assert.Equal(string.Empty, result.Output);
    }

    [Fact]
    public void List_IsQuickByDefaultAndDetailedOnDemand()
    {
        var quick = _host.Run("image", "list", Wim);
        Assert.Equal([$"GetImageInfo {Wim}"], _host.Dism.Calls);
        Assert.Contains("Windows 11 Famille", quick.Output);
        Assert.DoesNotContain("Professional", quick.Output);

        _host.Dism.Calls.Clear();
        var detailed = _host.Run("image", "list", Wim, "--details");
        Assert.Equal([$"GetImageInfo {Wim}", $"GetImageInfo {Wim} #1", $"GetImageInfo {Wim} #6"], _host.Dism.Calls);
        Assert.Contains("Professional", detailed.Output);

        _host.Dism.Calls.Clear();
        var json = _host.Run("image", "list", Wim, "--index", "6", "--json");
        Assert.Equal([$"GetImageInfo {Wim}", $"GetImageInfo {Wim} #6"], _host.Dism.Calls);
        using var document = JsonDocument.Parse(json.Output);
        Assert.Equal(Wim, document.RootElement.GetProperty("imageFile").GetString());
        Assert.False(document.RootElement.TryGetProperty("kind", out _));
        Assert.Equal("Professional", document.RootElement.GetProperty("editions")[0].GetProperty("editionId").GetString());
    }

    [Fact]
    public void Mount_CreatesTheDirectoryAndExplainsTheUnmount()
    {
        var result = _host.Run("image", "mount", Wim, "--index", "6", "--dir", @"C:\Montage");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal([$@"Mount {Wim} #6 -> C:\Montage"], _host.Dism.Calls);
        Assert.Contains(@"C:\Montage", _host.Files.Directories);
        Assert.Contains("Montage de install.wim, index 6", result.Output);
        Assert.Contains(@"Image montée : C:\Montage", result.Output);
        Assert.Contains("--commit", result.Output);

        var readOnly = _host.Run("image", "mount", Wim, "-i", "1", "-d", @"C:\Lecture", "--read-only");
        Assert.Equal($@"Mount {Wim} #1 -> C:\Lecture (lecture seule)", _host.Dism.Calls[^1]);
        Assert.Contains("en lecture seule", readOnly.Output);
        Assert.DoesNotContain("--commit", readOnly.Output);
    }

    [Fact]
    public void Mount_WithoutIndex_RequiresASingleImage()
    {
        var ambiguous = _host.Run("image", "mount", Wim, "--dir", @"C:\Montage");
        Assert.Equal(ExitCodes.InvalidArguments, ambiguous.ExitCode);
        Assert.Contains("contient 2 images", ambiguous.Errors);
        Assert.Contains("6 — Windows 11 Pro", ambiguous.Errors);

        _host.Dism.Images = [TestPresets.Edition(1)];
        Assert.Equal(ExitCodes.Success, _host.Run("image", "mount", Wim, "--dir", @"C:\Montage").ExitCode);
        Assert.Equal($@"Mount {Wim} #1 -> C:\Montage", _host.Dism.Calls[^1]);
    }

    [Theory]
    [InlineData(@"D:\Images\install.esd", "compression LZMS", "/SourceImageFile:\"D:\\Images\\install.esd\" /SourceIndex:6 /DestinationImageFile:\"install.wim\"")]
    [InlineData(@"D:\Images\INSTALL.SWM", "image découpée", "/SourceImageFile:\"D:\\Images\\INSTALL.SWM\" /SWMFile:\"D:\\Images\\INSTALL*.swm\" /SourceIndex:6 /DestinationImageFile:\"install.wim\"")]
    public void Mount_FormatsThatDismCannotMount_AreRefusedWithTheExportCommand(string file, string reason, string export)
    {
        var result = _host.Run("image", "mount", file, "--index", "6", "--dir", @"C:\Montage");

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains(reason, result.Errors);
        Assert.Contains("dism /Export-Image " + export, result.Errors);
        Assert.Empty(_host.Dism.Calls);
    }

    [Fact]
    public void Mount_RefusesANonEmptyDirectory()
    {
        _host.Files.Add(@"C:\Occupe\fichier.txt");

        var occupied = _host.Run("image", "mount", Wim, "--index", "6", "--dir", @"C:\Occupe");

        Assert.Equal(ExitCodes.InvalidArguments, occupied.ExitCode);
        Assert.Contains("n'est pas vide", occupied.Errors);
        Assert.Empty(_host.Dism.Calls);
    }

    [Theory]
    [InlineData("--commit", "commit", "modifications enregistrées")]
    [InlineData("--discard", "discard", "modifications abandonnées")]
    public void Unmount_CommitsOrDiscards(string option, string call, string message)
    {
        var result = _host.Run("image", "unmount", "--dir", @"C:\Montage", option);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal([$@"Unmount C:\Montage {call}"], _host.Dism.Calls);
        Assert.Contains(message, result.Output);
    }

    [Fact]
    public void Unmount_RequiresExactlyOneChoice()
    {
        var none = _host.Run("image", "unmount", "--dir", @"C:\Montage");
        var both = _host.Run("image", "unmount", "--dir", @"C:\Montage", "--commit", "--discard");
        var noDirectory = _host.Run("image", "unmount", "--commit");

        Assert.All([none, both, noDirectory], r => Assert.Equal(ExitCodes.InvalidArguments, r.ExitCode));
        Assert.Contains("--commit", none.Errors);
        Assert.Contains("--dir est obligatoire", noDirectory.Errors);
        Assert.Empty(_host.Dism.Calls);
    }

    [Fact]
    public void Mounted_PrintsTheStateAndTheAdvice()
    {
        _host.Dism.Mounted =
        [
            new MountedImageInfo { MountDir = @"C:\Montage", ImageFile = Wim, Index = 6, ReadWrite = true, Status = "Ok" },
            new MountedImageInfo { MountDir = @"C:\Ancien", ImageFile = Wim, Index = 1, ReadWrite = false, Status = "Needs Remount" },
        ];

        var text = _host.Run("image", "mounted");
        var json = _host.Run("image", "mounted", "--json");

        Assert.Contains("sain", text.Output);
        Assert.Contains("à remonter", text.Output);
        Assert.Contains("lecture seule", text.Output);
        Assert.Contains("Avertissement", text.Output);
        using var document = JsonDocument.Parse(json.Output);
        var images = document.RootElement.EnumerateArray().ToList();
        Assert.Equal(@"C:\Montage", images[0].GetProperty("directory").GetString());
        Assert.Equal("ok", images[0].GetProperty("status").GetString());
        Assert.True(images[0].GetProperty("readWrite").GetBoolean());
        Assert.False(images[0].TryGetProperty("advice", out _));
        Assert.Equal("needsRemount", images[1].GetProperty("status").GetString());
        Assert.Contains("/Remount-Image", images[1].GetProperty("advice").GetString());
    }

    [Fact]
    public void Mounted_WithoutAnyImage()
    {
        Assert.Contains("Aucune image montée.", _host.Run("image", "mounted").Output);
        Assert.Equal("[]", _host.Run("image", "mounted", "--json").Output.Trim());
    }

    [Fact]
    public void RemountAndCleanup_CallDism()
    {
        var remount = _host.Run("image", "remount", "--dir", @"C:\Montage");
        var cleanup = _host.Run("image", "cleanup");

        Assert.Equal(ExitCodes.Success, remount.ExitCode);
        Assert.Equal(ExitCodes.Success, cleanup.ExitCode);
        Assert.Equal([@"Remount C:\Montage", "Cleanup", "GetMountedImages"], _host.Dism.Calls);
        Assert.Contains("nettoyés", cleanup.Output);
    }

    [Fact]
    public void DismFailure_IsExplainedWithItsCode()
    {
        _host.Dism.Failure = new DismException("L'image est déjà montée.", 50, "0xC1420127", "Error: 0xC1420127", "Démontez l'image avant de la monter ailleurs.");

        var result = _host.Run("image", "mount", Wim, "--index", "6", "--dir", @"C:\Montage");

        Assert.Equal(ExitCodes.ExecutionFailed, result.ExitCode);
        Assert.Contains("0xC1420127", result.Errors);
        Assert.Contains("L'image est déjà montée.", result.Errors);
        Assert.Contains("Démontez l'image avant", result.Errors);
    }

    public static TheoryData<string[]> DismCommands => new()
    {
        new[] { "info", @"D:\Support" },
        new[] { "image", "list", Wim },
        new[] { "image", "mount", Wim, "--index", "1", "--dir", @"C:\Montage" },
        new[] { "image", "unmount", "--dir", @"C:\Montage", "--discard" },
        new[] { "image", "mounted" },
        new[] { "image", "remount", "--dir", @"C:\Montage" },
        new[] { "image", "cleanup" },
    };

    [Theory]
    [MemberData(nameof(DismCommands))]
    public void EveryDismCommand_RequiresWindowsAndElevation(string[] arguments)
    {
        using var linux = new CliTestHost();
        using var user = CliTestHost.Windows(elevated: false);

        var onLinux = linux.Run(arguments);
        var asUser = user.Run(arguments);

        Assert.Equal(ExitCodes.WindowsRequired, onLinux.ExitCode);
        Assert.Contains("n'est possible que sous Windows", onLinux.Errors);
        Assert.Equal(ExitCodes.NotElevated, asUser.ExitCode);
        Assert.Contains("droits d'administrateur", asUser.Errors);
        Assert.Contains("en tant qu'administrateur", asUser.Errors);
        Assert.Empty(linux.Dism.Calls);
        Assert.Empty(user.Dism.Calls);
    }
}
