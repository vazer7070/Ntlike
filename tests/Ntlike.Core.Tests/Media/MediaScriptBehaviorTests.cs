using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Media;

/// <summary>
/// Exécution réelle des scripts du module avec <c>pwsh</c>, sur des dossiers temporaires : choix des fichiers
/// d'amorçage, copie des fichiers « Windows UEFI CA 2023 », copie du support et création de l'ISO avec des outils
/// simulés. Le montage d'ISO (Windows, administrateur) n'est pas exécuté.
/// </summary>
public sealed class MediaScriptBehaviorTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ntlike-media-");

    public void Dispose() => _root.Delete(recursive: true);

    private string PathOf(params string[] parts) => Path.Combine([_root.FullName, .. parts]);

    private string CreateFile(string relativePath, string content = "x")
    {
        var path = PathOf(relativePath.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static string WithCommon(string body) =>
        "$ErrorActionPreference = 'Stop'\n" + MediaScripts.Template("Common.ps1") + "\n" + body;

    private static IReadOnlyList<string> Lines(PwshResult result) =>
        result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // -----------------------------------------------------------------------------------------------------------
    // Fonctions communes
    // -----------------------------------------------------------------------------------------------------------

    [PowerShellFact]
    public void ConvertToArgument_QuotesLikeCommandLineToArgvW()
    {
        var result = PwshRunner.Run(WithCommon("""
            ConvertTo-NtlikeArgument 'C:\Mes ISO\'
            ConvertTo-NtlikeArgument 'X:\'
            ConvertTo-NtlikeArgument 'simple'
            ConvertTo-NtlikeArgument ''
            ConvertTo-NtlikeArgument 'System Volume Information'
            """));

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal(new[] { "\"C:\\Mes ISO\\\\\"", "X:\\", "simple", "\"\"", "\"System Volume Information\"" }, Lines(result));
        Assert.Equal(@"C:\Mes ISO\", CommandLine.Split(Lines(result)[0])[0]);
    }

    [PowerShellFact]
    public void SelectBootCandidate_FollowsCertificateBiosAndPromptFallbacks()
    {
        var media = PathOf("media");
        Directory.CreateDirectory(media);
        string Candidates(bool noPrompt) => MediaScripts.Value(IsoBootFiles
            .Candidates(media, new IsoBootSettings(IsoBootMode.BiosAndUefi, noPrompt, IsoBootCertificate.Auto))
            .Select(c => new PsObject(
                ("Certificate", c.Certificate.ToString()),
                ("BootMode", c.BootMode.ToString()),
                ("BiosBootFile", c.BiosBootFile),
                ("UefiBootFile", c.UefiBootFile),
                ("Notes", c.Notes)))
            .ToList());

        var script = WithCommon($$"""
            $media = {{MediaScripts.Literal(media)}}
            $auto = {{Candidates(false)}}
            $autoNoPrompt = {{Candidates(true)}}
            function Show($c) {
                if ($null -eq $c) { return 'NONE' }
                return '{0}|{1}|{2}|{3}' -f $c.Certificate, $c.BootMode, (Split-Path -Leaf $c.UefiBootFile), @($c.Notes).Count
            }
            function Touch([string]$relative) {
                $path = Join-Path $media $relative
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
                Set-Content -LiteralPath $path -Value 'x'
            }
            '1:' + (Show (Select-NtlikeBootCandidate -Candidates $auto))
            Touch 'efi\microsoft\boot\efisys.bin'
            '2:' + (Show (Select-NtlikeBootCandidate -Candidates $auto))
            Touch 'boot\etfsboot.com'
            '3:' + (Show (Select-NtlikeBootCandidate -Candidates $auto))
            Touch 'efi\microsoft\boot\efisys_EX.bin'
            '4:' + (Show (Select-NtlikeBootCandidate -Candidates $auto))
            '5:' + (Show (Select-NtlikeBootCandidate -Candidates $autoNoPrompt))
            Touch 'efi\microsoft\boot\efisys_noprompt_EX.bin'
            '6:' + (Show (Select-NtlikeBootCandidate -Candidates $autoNoPrompt))
            Remove-Item -LiteralPath (Join-Path $media 'boot\etfsboot.com')
            '7:' + (Show (Select-NtlikeBootCandidate -Candidates $autoNoPrompt))
            """);

        var result = PwshRunner.Run(script);

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal(
            new[]
            {
                "1:NONE",
                "2:Pca2011|UefiOnly|efisys.bin|1",
                "3:Pca2011|BiosAndUefi|efisys.bin|0",
                "4:UefiCa2023|BiosAndUefi|efisys_EX.bin|0",
                "5:UefiCa2023|BiosAndUefi|efisys_EX.bin|1",
                "6:UefiCa2023|BiosAndUefi|efisys_noprompt_EX.bin|0",
                "7:UefiCa2023|UefiOnly|efisys_noprompt_EX.bin|1",
            },
            Lines(result));
    }

    [PowerShellFact]
    public void TestMedia_RequiresAnInstallImage()
    {
        var media = PathOf("media");
        CreateFile("media/sources/boot.wim");
        var script = WithCommon($$"""
            $media = {{MediaScripts.Literal(media)}}
            try { Test-NtlikeMedia -Path $media; 'ACCEPTED' } catch { 'REFUSED' }
            Set-Content -LiteralPath (Join-Path $media 'sources\install.esd') -Value 'x'
            Test-NtlikeMedia -Path $media
            """);

        var result = PwshRunner.Run(script);

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal("REFUSED", Lines(result)[0]);
        Assert.Contains("install.esd", result.Output, StringComparison.Ordinal);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Fichiers de démarrage « Windows UEFI CA 2023 »
    // -----------------------------------------------------------------------------------------------------------

    private static byte[] FakePe(ushort machine)
    {
        var bytes = new byte[512];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
        bytes[0x80] = (byte)'P';
        bytes[0x81] = (byte)'E';
        BitConverter.GetBytes(machine).CopyTo(bytes, 0x84);
        return bytes;
    }

    private (string Media, string Mount) CreateBootWimFiles(byte[] loader, bool complete = true)
    {
        var mount = PathOf("mount");
        var media = PathOf("media");
        Directory.CreateDirectory(mount);
        CreateFile("media/efi/boot/bootx64.efi", "OLD-LOADER");
        CreateFile("media/efi/microsoft/boot/efisys.bin", "PCA2011");
        CreateFile("media/efi/microsoft/boot/fonts/segoe_slboot.ttf", "OLD-FONT");
        CreateFile("mount/Windows/Boot/EFI/boot.stl", "STL");
        if (complete)
        {
            var loaderPath = PathOf("mount", "Windows", "Boot", "EFI_EX", "bootmgfw_EX.efi");
            Directory.CreateDirectory(Path.GetDirectoryName(loaderPath)!);
            File.WriteAllBytes(loaderPath, loader);
            CreateFile("mount/Windows/Boot/EFI_EX/bootmgr_EX.efi", "BOOTMGR-2023");
            CreateFile("mount/Windows/Boot/DVD_EX/EFI/en-US/efisys_EX.bin", "EFISYS-2023");
            CreateFile("mount/Windows/Boot/DVD_EX/EFI/en-US/efisys_noprompt_EX.bin", "EFISYS-NOPROMPT-2023");
            CreateFile("mount/Windows/Boot/FONTS_EX/segoe_slboot_EX.ttf", "FONT-2023");
            CreateFile("mount/Windows/Boot/FONTS_EX/wgl4_boot_EX.ttf", "WGL4-2023");
        }

        return (media, mount);
    }

    private static PwshResult RunBootFilesUpdate(string media, string mount, bool required, string loaderName = "bootx64.efi", string? choice = null)
    {
        var action = MediaScripts.Create("test", "test", "UpdateBootFiles2023.ps1",
            ("NtlMedia", media), ("NtlBootMount", mount), ("NtlChoice", choice ?? (required ? "UefiCa2023" : "Auto")), ("NtlLoaderName", loaderName));
        return PwshRunner.Run(action.Script);
    }

    [PowerShellFact]
    public void BootFiles2023_AreCopiedFromBootWim()
    {
        var (media, mount) = CreateBootWimFiles(FakePe(0x8664));

        var result = RunBootFilesUpdate(media, mount, required: false);

        Assert.True(result.Succeeded, result.Output);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine([media, .. parts]));
        Assert.Equal(FakePe(0x8664), File.ReadAllBytes(Path.Combine(media, "efi", "boot", "bootx64.efi")));
        Assert.Equal("BOOTMGR-2023", Read("bootmgr.efi"));
        Assert.Equal("FONT-2023", Read("efi", "microsoft", "boot", "fonts", "segoe_slboot.ttf"));
        Assert.Equal("WGL4-2023", Read("efi", "microsoft", "boot", "fonts", "wgl4_boot.ttf"));
        Assert.Equal("STL", Read("efi", "microsoft", "boot", "boot.stl"));
        Assert.Equal("EFISYS-2023", Read("efi", "microsoft", "boot", "efisys_EX.bin"));
        Assert.Equal("EFISYS-NOPROMPT-2023", Read("efi", "microsoft", "boot", "efisys_noprompt_EX.bin"));
        Assert.Equal("PCA2011", Read("efi", "microsoft", "boot", "efisys.bin"));
        Assert.False(File.Exists(Path.Combine(media, "efi", "microsoft", "boot", "fonts", "segoe_slboot_EX.ttf")));
    }

    [PowerShellFact]
    public void BootFiles_BothLoadersStayOnTheMedia()
    {
        var (media, mount) = CreateBootWimFiles(FakePe(0x8664));
        File.WriteAllBytes(PathOf("mount", "Windows", "Boot", "EFI", "bootmgfw.efi"), [.. FakePe(0x8664), 11]);

        var result = RunBootFilesUpdate(media, mount, required: false, choice: "Both");

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal(FakePe(0x8664), File.ReadAllBytes(Path.Combine(media, "efi", "boot", "bootx64.efi")));
        Assert.Equal([.. FakePe(0x8664), 11], File.ReadAllBytes(Path.Combine(media, "efi", "boot2011", "bootx64.efi")));
        Assert.Contains("##ntlike report {\"section\":\"secureBoot\",\"status\":\"changed\",\"name\":\"efi", result.Output, StringComparison.Ordinal);
    }

    /// <summary>Un support déjà passé à 2023 revient à 2011 avec les fichiers de boot.wim ; ses images El Torito aussi.</summary>
    [PowerShellFact]
    public void BootFiles2011_ReplaceThoseOfA2023Media()
    {
        var (media, mount) = CreateBootWimFiles(FakePe(0x8664));
        File.WriteAllBytes(PathOf("mount", "Windows", "Boot", "EFI", "bootmgfw.efi"), [.. FakePe(0x8664), 11]);
        CreateFile("mount/Windows/Boot/EFI/bootmgr.efi", "BOOTMGR-2011");
        CreateFile("mount/Windows/Boot/DVD/EFI/en-US/efisys.bin", "EFISYS-2011");
        Assert.True(RunBootFilesUpdate(media, mount, required: false, choice: "UefiCa2023").Succeeded);
        Assert.True(File.Exists(Path.Combine(media, "efi", "microsoft", "boot", "efisys_EX.bin")));

        var result = RunBootFilesUpdate(media, mount, required: false, choice: "Pca2011");

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal([.. FakePe(0x8664), 11], File.ReadAllBytes(Path.Combine(media, "efi", "boot", "bootx64.efi")));
        Assert.Equal("BOOTMGR-2011", File.ReadAllText(Path.Combine(media, "bootmgr.efi")));
        Assert.Equal("EFISYS-2011", File.ReadAllText(Path.Combine(media, "efi", "microsoft", "boot", "efisys.bin")));
        Assert.False(File.Exists(Path.Combine(media, "efi", "microsoft", "boot", "efisys_EX.bin")));
    }

    [PowerShellFact]
    public void BootFiles2023_LoaderNameFollowsThePeMachine()
    {
        var (media, mount) = CreateBootWimFiles(FakePe(0xAA64));

        var result = RunBootFilesUpdate(media, mount, required: true);

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal(FakePe(0xAA64), File.ReadAllBytes(Path.Combine(media, "efi", "boot", "bootaa64.efi")));
        Assert.Equal("OLD-LOADER", File.ReadAllText(Path.Combine(media, "efi", "boot", "bootx64.efi")));
    }

    [PowerShellFact]
    public void BootFiles2023_UnreadablePeUsesTheDefaultName()
    {
        var (media, mount) = CreateBootWimFiles(Encoding.ASCII.GetBytes("pas un fichier PE"));

        var result = RunBootFilesUpdate(media, mount, required: false, loaderName: "bootia32.efi");

        Assert.True(result.Succeeded, result.Output);
        Assert.True(File.Exists(Path.Combine(media, "efi", "boot", "bootia32.efi")));
    }

    [PowerShellFact]
    public void BootFiles2023_MissingFilesKeepTheOriginalMedia()
    {
        var (media, mount) = CreateBootWimFiles([], complete: false);

        var optional = RunBootFilesUpdate(media, mount, required: false);

        Assert.True(optional.Succeeded, optional.Output);
        Assert.Contains("PCA 2011", optional.Output, StringComparison.Ordinal);
        Assert.Equal("OLD-LOADER", File.ReadAllText(Path.Combine(media, "efi", "boot", "bootx64.efi")));
        Assert.False(File.Exists(Path.Combine(media, "efi", "microsoft", "boot", "efisys_EX.bin")));

        var required = RunBootFilesUpdate(media, mount, required: true);

        Assert.False(required.Succeeded);
        Assert.Contains("bootmgfw_EX.efi", required.Output, StringComparison.Ordinal);
    }

    [PowerShellFact]
    public void BootFiles2023_FailedMountIsNotReportedAsAnOutdatedBootWim()
    {
        var (media, _) = CreateBootWimFiles([], complete: false);
        var empty = PathOf("empty-mount");
        Directory.CreateDirectory(empty);

        var result = RunBootFilesUpdate(media, empty, required: false);

        // Mots ASCII seulement : sous Windows, la sortie de pwsh suit la page de codes OEM.
        Assert.True(result.Succeeded, result.Output);
        Assert.Contains("DISM", result.Output, StringComparison.Ordinal);
        Assert.Contains(empty, result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("2024-4B", result.Output, StringComparison.Ordinal);
        Assert.Contains("PCA 2011", result.Output, StringComparison.Ordinal);
    }

    [PowerShellFact]
    public void BootMountCheck_StopsWhenAnotherImageIsMounted()
    {
        PwshResult Check(string mount) =>
            PwshRunner.Run(MediaScripts.Create("test", "test", "VerifyBootMount.ps1", ("NtlBootMount", mount)).Script);
        var mounted = PathOf("mounted");
        CreateFile("mounted/Windows/Boot/EFI_EX/bootmgfw_EX.efi", "AUTRE IMAGE");
        var empty = PathOf("empty");
        Directory.CreateDirectory(empty);

        var occupied = Check(mounted);

        Assert.False(occupied.Succeeded);
        Assert.Contains(mounted, occupied.Output, StringComparison.Ordinal);
        Assert.Contains("/Commit", occupied.Output, StringComparison.Ordinal);
        Assert.True(File.Exists(PathOf("mounted", "Windows", "Boot", "EFI_EX", "bootmgfw_EX.efi")));
        foreach (var free in new[] { empty, PathOf("missing") })
        {
            var result = Check(free);
            Assert.True(result.Succeeded, result.Output);
        }
    }

    // -----------------------------------------------------------------------------------------------------------
    // Copie du support et création de l'ISO avec des outils simulés (scripts shell)
    // -----------------------------------------------------------------------------------------------------------

    private string FakeTool(string relativePath, string body)
    {
        var path = CreateFile(relativePath, "#!/bin/sh\n" + body + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    private PwshResult RunCopy(string source, string media, int exitCode)
    {
        FakeTool("sys/System32/robocopy.exe", $$"""
            printf '%s\n' "$@" > "$NTL_FAKE_ARGS"
            mkdir -p "$2"
            cp -R "$1"/. "$2"/
            echo "   Fichiers :         3         3"
            exit {{exitCode}}
            """);
        var context = new PlanContext(
            new Preset { Name = "Test" },
            new BuildRequest { SourcePath = source, SourceKind = SourceKind.MediaFolder, WorkspaceRoot = Path.GetDirectoryName(media)! },
            new WorkspaceLayout(Path.GetDirectoryName(media)!),
            Security.SecretResolver.Basic);
        var step = MediaPlanner.PrepareSource(context).Single(s => s.Id.Contains(":media.copy:", StringComparison.Ordinal));
        var script = Assert.IsType<PowerShellAction>(Assert.Single(step.Actions)).Script;
        return PwshRunner.Run(script, new Dictionary<string, string>
        {
            ["SystemRoot"] = PathOf("sys"),
            ["NTL_FAKE_ARGS"] = PathOf("robocopy-args.txt"),
        });
    }

    [UnixPowerShellFact]
    public void CopyMediaFolder_MirrorsWithRobocopy()
    {
        CreateFile("Mes Sources/Win11/sources/install.wim", "WIM");
        CreateFile("Mes Sources/Win11/sources/boot.wim", "BOOT");
        CreateFile("Mes Sources/Win11/setup.exe", "SETUP");
        var source = PathOf("Mes Sources", "Win11");
        var media = PathOf("ws", "Media");

        var result = RunCopy(source, media, exitCode: 1);

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal(
            new[]
            {
                source, media, "/MIR", "/COPY:DT", "/DCOPY:T", "/R:2", "/W:2", "/NP", "/NFL", "/NDL", "/NJH", "/XJ",
                "/XD", "System Volume Information", "$RECYCLE.BIN",
            },
            File.ReadAllLines(PathOf("robocopy-args.txt")));
        Assert.Equal("WIM", File.ReadAllText(Path.Combine(media, "sources", "install.wim")));
        Assert.Contains("install.wim", result.Output, StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void CopyMediaFolder_RobocopyFailureStopsTheScript()
    {
        CreateFile("src/sources/install.wim", "WIM");

        var result = RunCopy(PathOf("src"), PathOf("ws", "Media"), exitCode: 8);

        Assert.False(result.Succeeded);
        Assert.Contains("robocopy, code 8", result.Output, StringComparison.Ordinal);
    }

    /// <summary>0xC0000005, mémoire refusée : le code d'un programme arrêté net est négatif.</summary>
    [PowerShellTheory]
    [InlineData(-1073741819, false)]
    [InlineData(8, false)]
    [InlineData(3, true)]
    public void CopyMediaFolder_ACrashIsAFailure(int code, bool succeeds)
    {
        var script = EmbeddedTemplates.ReadText("Media/Common.ps1") + $$"""

            if (-not $env:SystemRoot) { $env:SystemRoot = '{{PathOf("sys")}}' }
            function Invoke-NtlikeProcess { param($FilePath, $Arguments) return {{code}} }
            Copy-NtlikeMediaTree -Source '{{PathOf("src")}}' -Destination '{{PathOf("media")}}'
            """;

        var result = PwshRunner.Run("$ErrorActionPreference = 'Stop'\n" + script);

        Assert.True(succeeds == result.Succeeded, result.Output);
        Assert.Equal(!succeeds, result.Output.Contains($"robocopy, code {code}", StringComparison.Ordinal));
    }

    [UnixPowerShellFact]
    public void CopyMediaFolder_RefusesAFolderWithoutInstallImage()
    {
        CreateFile("src/setup.exe", "SETUP");

        var result = RunCopy(PathOf("src"), PathOf("ws", "Media"), exitCode: 1);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(PathOf("robocopy-args.txt")));
    }

    private (PwshResult Result, string Iso) RunCreateIso(
        int exitCode, Action<OutputOptions>? configure = null, bool withBios = true, bool previous = true, string output = "ISO", Func<string, string>? edit = null)
    {
        CreateFile("media/sources/install.wim", "WIM");
        CreateFile("media/efi/microsoft/boot/efisys.bin", "EFISYS");
        if (withBios)
        {
            CreateFile("media/boot/etfsboot.com", "ETFS");
        }

        var iso = PathOf("out", "Poste Bureau.iso");
        if (previous)
        {
            CreateFile("out/Poste Bureau.iso", "ANCIEN");
        }

        var oscdimg = FakeTool("adk/oscdimg.exe", $$"""
            printf '%s\n' "$@" > "$NTL_FAKE_ARGS"
            echo "Scanning source tree"
            echo "5% complete"
            echo "7% complete"
            echo "55% complete"
            echo "100% complete"
            for target in "$@"; do :; done
            target=$(printf '%s' "$target" | tr '\\' '/')
            if [ "$NTL_FAKE_OUTPUT" != "absent" ]; then printf '%s' "$NTL_FAKE_OUTPUT" > "$target"; fi
            exit {{exitCode}}
            """);
        var preset = new Preset { Name = "Poste Bureau" };
        preset.Output.CreateIso = true;
        configure?.Invoke(preset.Output);
        var context = new PlanContext(
            preset,
            new BuildRequest
            {
                SourcePath = PathOf("media"),
                SourceKind = SourceKind.MediaFolder,
                CopySourceToWorkspace = false,
                WorkspaceRoot = PathOf("ws"),
                IsoOutputPath = iso,
            },
            new WorkspaceLayout(PathOf("ws")),
            Security.SecretResolver.Basic,
            new FakeTools { OscdimgPath = oscdimg });
        var step = MediaPlanner.CreateIso(context).Single(s => s.Id.Contains(":iso.create:", StringComparison.Ordinal));
        var script = step.Actions.OfType<PowerShellAction>().Single().Script;
        var result = PwshRunner.Run(edit?.Invoke(script) ?? script, new Dictionary<string, string>
        {
            ["NTL_FAKE_ARGS"] = PathOf("oscdimg-args.txt"),
            ["NTL_FAKE_OUTPUT"] = output,
        });
        return (result, iso);
    }

    [UnixPowerShellFact]
    public void CreateIso_RunsOscdimgWithTheSelectedBootFiles()
    {
        var (result, iso) = RunCreateIso(exitCode: 0);

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal("ISO", File.ReadAllText(iso));
        var media = WinPath.Normalize(PathOf("media"));
        var arguments = File.ReadAllLines(PathOf("oscdimg-args.txt"));
        var temporary = arguments[^1];
        Assert.Equal(Path.GetDirectoryName(iso), Path.GetDirectoryName(temporary));
        Assert.NotEqual(iso, temporary);
        Assert.Equal([iso], Directory.GetFiles(PathOf("out")));
        Assert.Equal(
            new[]
            {
                "-m", "-o", "-u2", "-udfver102", "-lNTLIKE_WIN",
                $@"-bootdata:2#p0,e,b{media}\boot\etfsboot.com#pEF,e,b{media}\efi\microsoft\boot\efisys.bin",
                media,
                temporary,
            },
            arguments);
        var lines = Lines(result);
        Assert.Contains("5% complete", lines);
        Assert.DoesNotContain("7% complete", lines);
        Assert.Contains("55% complete", lines);
        Assert.Contains("100% complete", lines);
        Assert.Contains(lines, l => l.StartsWith("ISO créé", StringComparison.Ordinal));
    }

    [UnixPowerShellFact]
    public void CreateIso_WithoutEtfsbootFallsBackToUefiOnly()
    {
        var (result, _) = RunCreateIso(exitCode: 0, o => o.IsoBootCertificate = IsoBootCertificate.Pca2011, withBios: false);

        Assert.True(result.Succeeded, result.Output);
        Assert.Contains("etfsboot.com est absent", result.Output, StringComparison.Ordinal);
        Assert.StartsWith("-bootdata:1#pEF,e,b", File.ReadAllLines(PathOf("oscdimg-args.txt"))[5], StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void CreateIso_OscdimgFailureRemovesThePartialIso()
    {
        var (result, iso) = RunCreateIso(exitCode: 3);

        Assert.False(result.Succeeded);
        Assert.Contains("oscdimg a échoué (code 3)", result.Output, StringComparison.Ordinal);
        Assert.Equal("ANCIEN", File.ReadAllText(iso));
        Assert.Equal([iso], Directory.GetFiles(PathOf("out")));
    }

    [UnixPowerShellFact]
    public void CreateIso_RejectsEmptyAndMissingOutputWithoutLosingThePreviousIso()
    {
        foreach (var output in new[] { string.Empty, "absent" })
        {
            var (result, iso) = RunCreateIso(exitCode: 0, output: output);

            Assert.False(result.Succeeded);
            Assert.Equal("ANCIEN", File.ReadAllText(iso));
            Assert.Equal([iso], Directory.GetFiles(PathOf("out")));
        }
    }

    [UnixPowerShellFact]
    public void CreateIso_FirstCreationLeavesOnlyTheCompleteIso()
    {
        var (failed, missing) = RunCreateIso(exitCode: 3, previous: false);
        Assert.False(failed.Succeeded);
        Assert.False(File.Exists(missing));
        Assert.Empty(Directory.GetFiles(PathOf("out")));

        var (success, iso) = RunCreateIso(exitCode: 0, previous: false);
        Assert.True(success.Succeeded, success.Output);
        Assert.Equal("ISO", File.ReadAllText(iso));
        Assert.Equal([iso], Directory.GetFiles(PathOf("out")));
    }

    [UnixPowerShellFact]
    public void CreateIso_LockedPreviousIsoStopsBeforeBuilding()
    {
        CreateFile("out/Poste Bureau.iso", "ANCIEN");
        using (new FileStream(PathOf("out", "Poste Bureau.iso"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var (result, iso) = RunCreateIso(exitCode: 0, previous: false);

            Assert.False(result.Succeeded);
            Assert.Contains("ouvert ou monté", result.Output, StringComparison.Ordinal);
            Assert.False(File.Exists(PathOf("oscdimg-args.txt")));
            Assert.Equal([iso], Directory.GetFiles(PathOf("out")));
        }

        Assert.Equal("ANCIEN", File.ReadAllText(PathOf("out", "Poste Bureau.iso")));
    }

    [UnixPowerShellFact]
    public void CreateIso_ReplacesAReadOnlyIsoAndTheRestOfAnInterruptedBuild()
    {
        CreateFile("out/Poste Bureau.iso", "ANCIEN");
        CreateFile("out/Poste Bureau.iso.partial.iso", "INTERROMPU");
        File.SetAttributes(PathOf("out", "Poste Bureau.iso"), FileAttributes.ReadOnly);

        var (result, iso) = RunCreateIso(exitCode: 0, previous: false);

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal("ISO", File.ReadAllText(iso));
        Assert.Equal(iso + ".partial.iso", File.ReadAllLines(PathOf("oscdimg-args.txt"))[^1]);
        Assert.Equal([iso], Directory.GetFiles(PathOf("out")));
    }

    /// <summary>File.Replace refusé (droits d'un partage) : l'ancien ISO est supprimé, le nouveau prend son nom.</summary>
    [UnixPowerShellFact]
    public void CreateIso_FallsBackToDeleteAndMove()
    {
        var (result, iso) = RunCreateIso(exitCode: 0, edit: s => Refuse(s, "Replace"));

        Assert.True(result.Succeeded, result.Output);
        Assert.Equal("ISO", File.ReadAllText(iso));
        Assert.Equal([iso], Directory.GetFiles(PathOf("out")));
    }

    [UnixPowerShellFact]
    public void CreateIso_KeepsTheFinishedIsoWhenThePreviousOneCannotBeReplaced()
    {
        CreateFile("out/Poste Bureau (2).iso", "AUTRE");

        var (result, iso) = RunCreateIso(exitCode: 0, edit: s => Refuse(Refuse(s, "Replace"), "Delete"));

        Assert.False(result.Succeeded);
        var kept = PathOf("out", "Poste Bureau (3).iso");
        Assert.Contains(Joined(kept), Joined(result.Output), StringComparison.Ordinal);
        Assert.Equal("ISO", File.ReadAllText(kept));
        Assert.Equal("ANCIEN", File.ReadAllText(iso));
        Assert.Equal("AUTRE", File.ReadAllText(PathOf("out", "Poste Bureau (2).iso")));
        Assert.Equal(3, Directory.GetFiles(PathOf("out")).Length);

        // PowerShell coupe un long message selon la largeur de la console.
        static string Joined(string text) => Regex.Replace(text, @"\x1B\[[0-9;]*m|[\s|]", string.Empty, RegexOptions.CultureInvariant);
    }

    [UnixPowerShellFact]
    public void CreateIso_ShortFreeSpaceMentionsThePreviousIso()
    {
        static string Full(string script)
        {
            var edited = script.Replace("if ($NtlIsoDirectory -match '^[A-Za-z]:')", "if ($true)", StringComparison.Ordinal)
                .Replace("New-Object System.IO.DriveInfo ($NtlIsoDirectory.Substring(0, 1))", "[pscustomobject]@{ Name = 'D:'; AvailableFreeSpace = 0 }", StringComparison.Ordinal);
            Assert.NotEqual(script, edited);
            return edited;
        }

        Assert.Contains("supprimez-le", RunCreateIso(exitCode: 0, edit: Full).Result.Output, StringComparison.Ordinal);
        File.Delete(PathOf("out", "Poste Bureau.iso"));
        var first = RunCreateIso(exitCode: 0, previous: false, edit: Full).Result.Output;
        Assert.Contains("Espace libre probablement insuffisant", first, StringComparison.Ordinal);
        Assert.DoesNotContain("supprimez-le", first, StringComparison.Ordinal);
    }

    /// <summary>Remplace l'appel de System.IO.File de Complete-NtlikeIso par un refus d'accès.</summary>
    private static string Refuse(string script, string method)
    {
        var start = script.IndexOf("function Complete-NtlikeIso", StringComparison.Ordinal);
        var call = script.IndexOf("[System.IO.File]::" + method + "(", start, StringComparison.Ordinal);
        Assert.True(start > 0 && call > start);
        return script[..call] + "throw 'accès refusé' #" + script[call..];
    }

    [UnixPowerShellFact]
    public void CreateIso_FailsWithoutUefiBootImage()
    {
        CreateFile("media/sources/install.wim", "WIM");
        CreateFile("media/boot/etfsboot.com", "ETFS");
        var oscdimg = FakeTool("adk/oscdimg.exe", "printf '%s\\n' \"$@\" > \"$NTL_FAKE_ARGS\"");
        var context = new PlanContext(
            new Preset { Name = "x", Output = { CreateIso = true, IsoBootCertificate = IsoBootCertificate.Pca2011 } },
            new BuildRequest
            {
                SourcePath = PathOf("media"),
                SourceKind = SourceKind.MediaFolder,
                CopySourceToWorkspace = false,
                WorkspaceRoot = PathOf("ws"),
                IsoOutputPath = PathOf("out", "x.iso"),
            },
            new WorkspaceLayout(PathOf("ws")),
            Security.SecretResolver.Basic,
            new FakeTools { OscdimgPath = oscdimg });
        var script = MediaPlanner.CreateIso(context).Single(s => s.Id.StartsWith("global:iso.create", StringComparison.Ordinal)).Actions.OfType<PowerShellAction>().Single().Script;

        var result = PwshRunner.Run(script, new Dictionary<string, string> { ["NTL_FAKE_ARGS"] = PathOf("oscdimg-args.txt") });

        Assert.False(result.Succeeded);
        Assert.Contains("Aucune image d'amorçage UEFI", result.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(PathOf("oscdimg-args.txt")));
    }
}
