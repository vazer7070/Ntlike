using Ntlike.Core.Catalog;
using Ntlike.Core.Dism;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using static Ntlike.Core.Tests.Dism.Planning.DismPlanKit;

namespace Ntlike.Core.Tests.Dism.Planning;

/// <summary>
/// Exécution réelle (pwsh, faux dism.exe) des fonctions communes et des modèles de scripts DISM. Ignoré sous Windows
/// et quand pwsh est absent. PowerShell 7 n'est pas Windows PowerShell 5.1 : ces tests vérifient la logique, la
/// syntaxe 5.1 est contrôlée par <see cref="DismScriptTests"/>.
/// </summary>
public class DismScriptBehaviorTests
{
    private static readonly string Summary = DismSamples.Crlf(DismSamples.Read("get-imageinfo-summary.txt"));

    private static Dictionary<string, object?> Vars(params (string Name, object? Value)[] values) =>
        values.ToDictionary(v => v.Name, v => v.Value);

    [Fact]
    public void FormatFunctions_FollowDismConventions()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        var run = ps.Run("""
            Write-Output ('R:' + (Format-NtlikeDismOption -Name 'MountDir' -Value 'C:\Mount\'))
            Write-Output ('R:' + (Format-NtlikeDismOption -Name 'ImageFile' -Value 'C:\Images\install.wim'))
            Write-Output ('R:' + (Format-NtlikeExitCode -Code -1052638937))
            Write-Output ('R:' + (Format-NtlikeExitCode -Code 87))
            Write-Output ('R:' + (Format-NtlikeExitCode -Code 70000))
            """);

        run.AssertSucceeded();
        Assert.Equal([@"/MountDir:""C:\Mount\\""", @"/ImageFile:""C:\Images\install.wim""", "0xC1420127", "87", "0x00011170"], run.Results);
    }

    // Les codes de sortie Unix tiennent sur 8 bits : 3010 (redémarrage requis) n'est pas simulable ici ; son
    // acceptation est vérifiée sur le texte de Common.ps1 (DismScriptTests).
    [Fact]
    public void InvokeDism_AddsEnglishAndLogPath()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        var run = ps.Run("""
            Invoke-NtlikeDism -Arguments '/Get-ImageInfo /ImageFile:"C:\Images\install.wim"' | Out-Null
            Write-Output 'R:ok'
            """);

        run.AssertSucceeded();
        Assert.Equal(["ok"], run.Results);
        Assert.Equal(["/Get-ImageInfo", @"/ImageFile:C:\Images\install.wim", "/English", "/LogPath:" + ps.DismLog], Assert.Single(run.Calls));
    }

    [Fact]
    public void InvokeDism_FailureReportsCodeLogAndOutput()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        ps.SetDismOutput("Error: 87\r\n\r\nThe parameter is incorrect.\r\n");
        var run = ps.Run("""
            $null = Invoke-NtlikeDism -Arguments '/Get-ImageInfo /ImageFile:"C:\x.wim"' -Capture
            Write-Output 'R:not reached'
            """, dismExitCode: 87);

        Assert.Empty(run.Results);
        Assert.Equal(@"DISM a échoué (code 87) : dism.exe /Get-ImageInfo /ImageFile:""C:\x.wim"". Journal DISM : " + ps.DismLog, run.Failure);
        Assert.Contains("The parameter is incorrect.", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void ImageIndexes_AreParsedAndVerified()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        ps.SetDismOutput(Summary);
        var run = ps.Run("""
            Write-Output ('R:' + ((Get-NtlikeImageIndexes -ImageFile 'C:\x.wim') -join ','))
            Assert-NtlikeImageIndexes -ImageFile 'C:\x.wim' -Expected @(6, 1)
            Write-Output 'R:match'
            Assert-NtlikeImageIndexes -ImageFile 'C:\x.wim' -Expected @(1, 2)
            Write-Output 'R:not reached'
            """);

        Assert.Equal(["1,6", "match"], run.Results);
        Assert.Equal(
            @"Éditions inattendues dans C:\x.wim : 1, 6 (attendu : 1, 2). Relancez la planification avec les informations à jour de l'image.",
            run.Failure);
        Assert.All(run.Calls, c => Assert.Equal(["/Get-ImageInfo", @"/ImageFile:C:\x.wim"], c.Take(2)));
    }

    [Fact]
    public void ImageIndexes_WithoutEditionIsAnError()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        ps.SetDismOutput("The operation completed successfully.\r\n");
        var run = ps.Run("$null = Get-NtlikeImageIndexes -ImageFile 'C:\\x.wim'");

        Assert.Equal(@"Aucune édition trouvée dans C:\x.wim.", run.Failure);
    }

    [Fact]
    public void ExportImages_ExportsInAscendingOrderWithNamesAndSwmPattern()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        var destination = ps.PathOf("out", "export.wim");
        var run = ps.Run(
            """
            Export-NtlikeImages -Source 'C:\Images\install.swm' -SwmPattern 'C:\Images\install*.swm' -Destination $NtlDestination -Compression 'max' -Indexes @(6, 1) -Names $NtlNames
            Write-Output 'R:ok'
            """,
            variables: Vars(("NtlDestination", destination), ("NtlNames", new Dictionary<int, string> { [6] = "Pro d'entreprise" })));

        run.AssertSucceeded();
        Assert.Equal(2, run.Calls.Count);
        string[] tail = ["/Compress:max", "/CheckIntegrity", "/English", "/LogPath:" + ps.DismLog];
        Assert.Equal(
            ["/Export-Image", @"/SourceImageFile:C:\Images\install.swm", @"/SWMFile:C:\Images\install*.swm", "/SourceIndex:1", "/DestinationImageFile:" + destination, .. tail],
            run.Calls[0]);
        Assert.Equal(
            ["/Export-Image", @"/SourceImageFile:C:\Images\install.swm", @"/SWMFile:C:\Images\install*.swm", "/SourceIndex:6", "/DestinationImageFile:" + destination, "/DestinationName:Pro d'entreprise", .. tail],
            run.Calls[1]);
        Assert.True(File.Exists(destination));
    }

    [Fact]
    public void ConvertInstallImage_ExportsEveryEditionThenReplacesDestination()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        ps.SetDismOutput(Summary);
        var destination = ps.PathOf("Output", "install.wim");
        var work = ps.PathOf("Temp", "install-convert.wim");
        var run = ps.Run(
            """
            Convert-NtlikeInstallImage -Source 'C:\Images\install.esd' -Destination $NtlDestination -WorkFile $NtlWorkFile
            Write-Output 'R:ok'
            """,
            variables: Vars(("NtlDestination", destination), ("NtlWorkFile", work)));

        run.AssertSucceeded();
        Assert.Equal(4, run.Calls.Count);
        Assert.Equal(["/Get-ImageInfo", @"/ImageFile:C:\Images\install.esd"], run.Calls[0].Take(2));
        Assert.Contains("/SourceIndex:1", run.Calls[1]);
        Assert.Contains("/SourceIndex:6", run.Calls[2]);
        Assert.All(run.Calls.Skip(1).Take(2), c => Assert.Contains("/Compress:max", c));
        Assert.Equal(["/Get-ImageInfo", "/ImageFile:" + work], run.Calls[3].Take(2));
        Assert.True(File.Exists(destination));
        Assert.False(File.Exists(work));
    }

    [Fact]
    public void MoveFile_ReplacesDestinationAndRemovesBackup()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        var source = ps.CreateFile("nouveau", "Temp", "export.wim");
        var destination = ps.CreateFile("ancien", "sources", "install.wim");
        var run = ps.Run(
            """
            Move-NtlikeFile -Source $NtlSource -Destination $NtlDestination
            Write-Output 'R:ok'
            Move-NtlikeFile -Source $NtlSource -Destination $NtlDestination
            """,
            variables: Vars(("NtlSource", source), ("NtlDestination", destination)));

        Assert.Equal(["ok"], run.Results);
        Assert.Equal("Fichier introuvable : " + source, run.Failure);
        Assert.Equal("nouveau", File.ReadAllText(destination));
        Assert.False(File.Exists(source));
        Assert.False(File.Exists(destination + ".ntlike-old"));
    }

    [Fact]
    public void MountDirectory_MustBeLocalEmptyAndNtfs()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        ps.CreateFile("x", "busy", "file.txt");
        var run = ps.Run(
            """
            foreach ($path in @('\\serveur\partage\Mount', $NtlBusy, $NtlEmpty)) {
                try {
                    Assert-NtlikeMountDirectory -Path $path
                    Write-Output 'R:ok'
                }
                catch {
                    Write-Output ('R:' + $_.Exception.Message)
                }
            }
            """,
            variables: Vars(("NtlBusy", ps.PathOf("busy")), ("NtlEmpty", ps.PathOf("mount"))));

        run.AssertSucceeded();
        Assert.Equal(3, run.Results.Count);
        Assert.StartsWith("Le dossier de montage doit être sur un volume local NTFS, pas sur un partage réseau", run.Results[0], StringComparison.Ordinal);
        Assert.StartsWith("Le dossier de montage n'est pas vide : " + ps.PathOf("busy"), run.Results[1], StringComparison.Ordinal);

        // Les systèmes de fichiers de test ne sont pas NTFS : le dossier vide est créé puis refusé.
        Assert.StartsWith("Le dossier de montage doit être sur un volume NTFS (", run.Results[2], StringComparison.Ordinal);
        Assert.True(Directory.Exists(ps.PathOf("mount")));
    }

    [Fact]
    public void RebuildBootImage_KeepsSetupBootable()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        var boot = ps.CreateFile("original", "sources", "boot.wim");
        var work = ps.PathOf("Temp", "boot-export.wim");
        ps.SetDismOutput(DismSamples.Crlf(DismSamples.Read("get-imageinfo-boot-setup.txt")));
        var run = ps.Run(
            EmbeddedTemplates.ReadText("Dism/RebuildBootImage.ps1") + "\nWrite-Output 'R:ok'",
            variables: Vars(("NtlBootWim", boot), ("NtlWorkFile", work)));

        run.AssertSucceeded();
        var export = Assert.Single(run.Calls, c => c[0] == "/Export-Image");
        Assert.Equal(["/Export-Image", "/SourceImageFile:" + boot, "/SourceIndex:2", "/DestinationImageFile:" + work, "/Compress:max", "/Bootable", "/CheckIntegrity"], export.Take(7));
        Assert.Contains(run.Calls, c => c.SequenceEqual(["/Get-ImageInfo", "/ImageFile:" + boot, "/Index:2", "/English", "/LogPath:" + ps.DismLog]));
        Assert.Equal(string.Empty, File.ReadAllText(boot));
        Assert.False(File.Exists(work));
    }

    private const string BootSummary = """
        Details for image : boot.wim

        Index : 1
        Name : Microsoft Windows PE (amd64)

        Index : 2
        Name : Microsoft Windows Setup (amd64)

        The operation completed successfully.
        """;

    /// <summary>En-tête d'un fichier WIM dont l'index amorçable (décalage 120) est donné.</summary>
    private static byte[] WimHeader(int bootIndex)
    {
        var header = new byte[208];
        "MSWIM\0\0\0"u8.CopyTo(header);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), header.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(120), bootIndex);
        return header;
    }

    private static PowerShellRun RebuildBoot(PowerShellHarness ps, byte[] source, byte[] rebuilt, out string boot)
    {
        boot = ps.CreateFile(source, "sources", "boot.wim");
        ps.CreateFile(rebuilt, "destination.bin");
        ps.SetDismOutput(DismSamples.Crlf(BootSummary));
        return ps.Run(
            EmbeddedTemplates.ReadText("Dism/RebuildBootImage.ps1") + "\nWrite-Output 'R:ok'",
            variables: Vars(("NtlBootWim", boot), ("NtlWorkFile", ps.PathOf("Temp", "boot-export.wim"))));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void RebuildBootImage_FlagsOnlyTheBootIndexOfTheOriginal(int bootIndex)
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        var run = RebuildBoot(ps, WimHeader(bootIndex), WimHeader(bootIndex), out var boot);

        run.AssertSucceeded();
        var exports = run.Calls.Where(c => c[0] == "/Export-Image").ToList();
        Assert.Equal(["/SourceIndex:1", "/SourceIndex:2"], exports.Select(c => c[2]));
        Assert.Equal("/SourceIndex:" + bootIndex, Assert.Single(exports, c => c.Contains("/Bootable"))[2]);

        // L'en-tête suffit : aucune lecture détaillée des éditions.
        Assert.DoesNotContain(run.Calls, c => c.Any(a => a.StartsWith("/Index:", StringComparison.Ordinal)));
        Assert.Equal(WimHeader(bootIndex), File.ReadAllBytes(boot));
    }

    [Fact]
    public void RebuildBootImage_WithoutBootableImage_AddsNoFlag()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        var run = RebuildBoot(ps, WimHeader(0), WimHeader(0), out _);

        run.AssertSucceeded();
        Assert.DoesNotContain(run.Calls, c => c.Contains("/Bootable"));
    }

    [Fact]
    public void RebuildBootImage_KeepsTheOriginalWhenTheBootIndexIsLost()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        var run = RebuildBoot(ps, WimHeader(2), WimHeader(0), out var boot);

        Assert.Equal("Édition amorçable de boot.wim perdue pendant la reconstruction (index 0 au lieu de 2) : l'original est conservé.", run.Failure);
        Assert.Equal(WimHeader(2), File.ReadAllBytes(boot));
    }

    [Fact]
    public void GetBootIndex_ReadsTheWimHeader()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        var truncated = WimHeader(2)[..100];
        var foreign = WimHeader(2);
        foreign[0] = (byte)'X';
        var run = ps.Run(
            """
            foreach ($path in $NtlPaths) {
                Write-Output ('R:' + (Get-NtlikeBootIndex -Path $path))
            }
            """,
            variables: Vars(("NtlPaths", new[]
            {
                ps.CreateFile(WimHeader(2), "setup.wim"),
                ps.CreateFile(WimHeader(0), "none.wim"),
                ps.CreateFile(truncated, "truncated.wim"),
                ps.CreateFile(foreign, "foreign.wim"),
            })));

        run.AssertSucceeded();
        Assert.Equal(["2", "0", "-1", "-1"], run.Results);
    }

    private static Dictionary<string, object?> MediaVariables(PowerShellHarness ps) => Vars(
        ("NtlSources", ps.PathOf("sources")),
        ("NtlWim", ps.PathOf("sources", "install.wim")),
        ("NtlEsd", ps.PathOf("sources", "install.esd")),
        ("NtlSwm", ps.PathOf("sources", "install.swm")),
        ("NtlSwmPattern", ps.PathOf("sources", "install*.swm")),
        ("NtlSwmFilter", "install*.swm"),
        ("NtlWorkFile", ps.PathOf("Temp", "install-convert.wim")));

    private static PowerShellRun PrepareMedia(PowerShellHarness ps) =>
        ps.Run(EmbeddedTemplates.ReadText("Dism/PrepareMedia.ps1") + "\nWrite-Output 'R:ok'", variables: MediaVariables(ps));

    [Fact]
    public void PrepareMedia_KeepsInstallWim()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        ps.CreateFile("wim", "sources", "install.wim");

        var run = PrepareMedia(ps);

        run.AssertSucceeded();
        Assert.Empty(run.Calls);
        Assert.Equal("wim", File.ReadAllText(ps.PathOf("sources", "install.wim")));
    }

    [Fact]
    public void PrepareMedia_ConvertsInstallEsdThenRemovesIt()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        ps.CreateFile("esd", "sources", "install.esd");
        ps.SetDismOutput(Summary);

        var run = PrepareMedia(ps);

        run.AssertSucceeded();
        Assert.Equal(["/Get-ImageInfo", "/ImageFile:" + ps.PathOf("sources", "install.esd")], run.Calls[0].Take(2));
        Assert.True(File.Exists(ps.PathOf("sources", "install.wim")));
        Assert.False(File.Exists(ps.PathOf("sources", "install.esd")));
        Assert.False(File.Exists(ps.PathOf("Temp", "install-convert.wim")));
    }

    [Fact]
    public void PrepareMedia_ConvertsSplitImageThenRemovesItsParts()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        ps.CreateFile("1", "sources", "install.swm");
        ps.CreateFile("2", "sources", "install2.swm");
        ps.CreateFile("autre", "sources", "other.swm");
        ps.SetDismOutput(Summary);

        var run = PrepareMedia(ps);

        run.AssertSucceeded();
        Assert.All(run.Calls.Where(c => c[0] == "/Export-Image"), c => Assert.Contains("/SWMFile:" + ps.PathOf("sources", "install*.swm"), c));
        Assert.True(File.Exists(ps.PathOf("sources", "install.wim")));
        Assert.False(File.Exists(ps.PathOf("sources", "install.swm")));
        Assert.False(File.Exists(ps.PathOf("sources", "install2.swm")));
        Assert.True(File.Exists(ps.PathOf("sources", "other.swm")));
    }

    [Fact]
    public void PrepareMedia_RejectsMissingOrAmbiguousImages()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        Directory.CreateDirectory(ps.PathOf("sources"));
        var missing = PrepareMedia(ps);
        ps.CreateFile("wim", "sources", "install.wim");
        ps.CreateFile("esd", "sources", "install.esd");
        var ambiguous = PrepareMedia(ps);

        Assert.Equal($"Aucune image d'installation (install.wim, install.esd ou install.swm) dans {ps.PathOf("sources")}.", missing.Failure);
        Assert.Equal($"Plusieurs images d'installation dans {ps.PathOf("sources")} (install.wim, install.esd) : n'en conservez qu'une.", ambiguous.Failure);
        Assert.Empty(ambiguous.Calls);
    }

    [Fact]
    public void WinReCopyOut_RequiresWinReAndCopiesItIntoAnEmptyWorkDirectory()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        var winre = ps.PathOf("Mount", "Install", "Windows", "System32", "Recovery", "Winre.wim");
        var variables = Vars(
            ("NtlWinRe", winre),
            ("NtlWorkDir", ps.PathOf("Temp", "winre")),
            ("NtlWorkCopy", ps.PathOf("Temp", "winre", "winre.wim")),
            ("NtlShared", null));
        var body = EmbeddedTemplates.ReadText("Dism/WinReCopyOut.ps1") + "\nWrite-Output 'R:ok'";

        var missing = ps.Run(body, variables: variables);
        ps.CreateFile("winre", "Mount", "Install", "Windows", "System32", "Recovery", "Winre.wim");
        ps.CreateFile("reste d'une construction interrompue", "Temp", "winre", "winre-export.wim");
        var copied = ps.Run(body, variables: variables);

        Assert.StartsWith("Winre.wim introuvable dans l'image montée (" + winre + ")", missing.Failure, StringComparison.Ordinal);
        copied.AssertSucceeded();
        Assert.Equal([ps.PathOf("Temp", "winre", "winre.wim")], Directory.GetFiles(ps.PathOf("Temp", "winre")));
        Assert.Equal("winre", File.ReadAllText(ps.PathOf("Temp", "winre", "winre.wim")));
    }

    [Fact]
    public void WinReCopyBack_ReplacesWinReAndRemovesWorkDirectory()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        var export = ps.CreateFile("réduit", "Temp", "winre", "winre-export.wim");
        ps.CreateFile("copie", "Temp", "winre", "winre.wim");
        var winre = ps.CreateFile("original", "Mount", "Install", "Windows", "System32", "Recovery", "Winre.wim");
        var variables = Vars(("NtlExport", export), ("NtlWinRe", winre), ("NtlWorkDir", ps.PathOf("Temp", "winre")), ("NtlShared", null));
        var body = EmbeddedTemplates.ReadText("Dism/WinReCopyBack.ps1") + "\nWrite-Output 'R:ok'";

        var run = ps.Run(body, variables: variables);
        var again = ps.Run(body, variables: variables);

        run.AssertSucceeded();
        Assert.Equal("réduit", File.ReadAllText(winre));
        Assert.False(Directory.Exists(ps.PathOf("Temp", "winre")));
        Assert.Equal("Export de Winre.wim introuvable : " + export, again.Failure);
    }

    private static string WinRE(PowerShellHarness ps, string edition) =>
        ps.PathOf("Mount", edition, "Windows", "System32", "Recovery", "Winre.wim");

    private static PowerShellRun ReuseWinRE(PowerShellHarness ps, string edition, bool lastUse) => ps.Run(
        EmbeddedTemplates.ReadText("Dism/WinReReuse.ps1") + "\nWrite-Output 'R:ok'",
        variables: Vars(
            ("NtlShared", ps.PathOf("Temp", "winre-6", "winre.wim")),
            ("NtlWinRe", WinRE(ps, edition)),
            ("NtlServicedEdition", 6),
            ("NtlLastUse", lastUse)));

    [Fact]
    public void WinRe_ServicedOnce_IsReusedOnlyByIdenticalEditions()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        string[] recovery = ["Windows", "System32", "Recovery", "Winre.wim"];
        ps.CreateFile("original", ["Mount", "6", .. recovery]);
        ps.CreateFile("original", ["Mount", "4", .. recovery]);
        ps.CreateFile("autre version", ["Mount", "3", .. recovery]);
        ps.CreateFile("original", ["Mount", "1", .. recovery]);
        var shared = ps.PathOf("Temp", "winre-6", "winre.wim");
        ps.CreateFile("reste d'une construction interrompue", "Temp", "winre-6", "ancien.wim");

        // Première édition : l'empreinte de l'original est conservée…
        var copyOut = ps.Run(
            EmbeddedTemplates.ReadText("Dism/WinReCopyOut.ps1"),
            variables: Vars(
                ("NtlWinRe", WinRE(ps, "6")),
                ("NtlWorkDir", ps.PathOf("Temp", "winre")),
                ("NtlWorkCopy", ps.PathOf("Temp", "winre", "winre.wim")),
                ("NtlShared", shared)));
        copyOut.AssertSucceeded();
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("original"u8)), File.ReadAllText(shared + ".sha256"));
        Assert.Equal([shared + ".sha256"], Directory.GetFiles(ps.PathOf("Temp", "winre-6")));

        // … puis le fichier traité est remis en place et conservé.
        var export = ps.CreateFile("traité", "Temp", "winre", "winre-export.wim");
        var back = ps.Run(
            EmbeddedTemplates.ReadText("Dism/WinReCopyBack.ps1") + "\nWrite-Output 'R:ok'",
            variables: Vars(("NtlExport", export), ("NtlWinRe", WinRE(ps, "6")), ("NtlWorkDir", ps.PathOf("Temp", "winre")), ("NtlShared", shared)));
        back.AssertSucceeded();
        Assert.Equal("traité", File.ReadAllText(WinRE(ps, "6")));
        Assert.Equal("traité", File.ReadAllText(shared));
        Assert.False(Directory.Exists(ps.PathOf("Temp", "winre")));

        // Original identique : remplacé. Original différent ou absent : conservé, avec un avertissement.
        var same = ReuseWinRE(ps, "4", lastUse: false);
        same.AssertSucceeded();
        Assert.Equal("traité", File.ReadAllText(WinRE(ps, "4")));
        Assert.DoesNotContain("WARNING", same.Output, StringComparison.OrdinalIgnoreCase);

        var different = ReuseWinRE(ps, "3", lastUse: false);
        different.AssertSucceeded();
        Assert.Equal("autre version", File.ReadAllText(WinRE(ps, "3")));
        Assert.Contains("Winre.wim de cette édition est différent de celui de l'édition 6", different.Output, StringComparison.Ordinal);

        var missing = ReuseWinRE(ps, "2", lastUse: false);
        missing.AssertSucceeded();
        Assert.False(File.Exists(WinRE(ps, "2")));
        Assert.Contains("Winre.wim absent de cette édition", missing.Output, StringComparison.Ordinal);

        // Dernière utilisation : le dossier partagé disparaît.
        ReuseWinRE(ps, "1", lastUse: true).AssertSucceeded();
        Assert.Equal("traité", File.ReadAllText(WinRE(ps, "1")));
        Assert.False(Directory.Exists(ps.PathOf("Temp", "winre-6")));

        // Winre.wim retiré de la première édition : rien n'a été traité, les autres gardent le leur.
        var notServiced = ReuseWinRE(ps, "3", lastUse: true);
        notServiced.AssertSucceeded();
        Assert.Equal("autre version", File.ReadAllText(WinRE(ps, "3")));
        Assert.Contains("Winre.wim de l'édition 6 non traité ou introuvable", notServiced.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void CopyKeepingAttributes_PreservesTheAttributesOfTheDestination()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        // Hors Windows, seul l'attribut lecture seule est représentable ; système et caché suivent le même chemin.
        using var ps = new PowerShellHarness();
        var source = ps.CreateFile("nouveau", "source.wim");
        var destination = ps.CreateFile("ancien", "destination.wim");
        File.SetAttributes(destination, FileAttributes.ReadOnly);

        var run = ps.Run(
            """
            Copy-NtlikeKeepingAttributes -Source $NtlSource -Destination $NtlDestination
            Write-Output ('R:' + (Get-Item -LiteralPath $NtlDestination).IsReadOnly)
            """,
            variables: Vars(("NtlSource", source), ("NtlDestination", destination)));

        run.AssertSucceeded();
        Assert.Equal(["True"], run.Results);
        Assert.Equal("nouveau", File.ReadAllText(destination));
        Assert.False(File.GetAttributes(source).HasFlag(FileAttributes.ReadOnly));
        File.SetAttributes(destination, FileAttributes.Normal);
    }

    private static string MountedInfo(string mountDir, string readWrite, string status) =>
        "Deployment Image Servicing and Management tool\r\nVersion: 10.0.26100.1150\r\n\r\nMounted images:\r\n\r\n"
        + "Mount Dir : C:\\Autre\r\nImage File : C:\\Autre\\install.wim\r\nImage Index : 1\r\nMounted Read/Write : No\r\nStatus : Invalid\r\n\r\n"
        + $"Mount Dir : {mountDir}\r\nImage File : C:\\Images\\install.wim\r\nImage Index : 6\r\nMounted Read/Write : {readWrite}\r\nStatus : {status}\r\n\r\n"
        + "The operation completed successfully.\r\n";

    private static PowerShellRun CheckMounted(PowerShellHarness ps) => ps.Run(
        EmbeddedTemplates.ReadText("Dism/CheckMounted.ps1") + "\nWrite-Output 'R:ok'",
        variables: Vars(("NtlMountDir", ps.PathOf("Mount")), ("NtlHive", ps.PathOf("Mount", "Windows", "System32", "config", "SOFTWARE"))));

    [Theory]
    [InlineData("Yes", "Ok", false)]
    [InlineData("Yes", "Needs Remount", true)]
    public void CheckMounted_RemountsOnlyWhenDismAsks(string readWrite, string status, bool remount)
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        ps.CreateFile("hive", "Mount", "Windows", "System32", "config", "SOFTWARE");
        ps.SetDismOutput(MountedInfo(ps.PathOf("Mount"), readWrite, status));

        var run = CheckMounted(ps);

        run.AssertSucceeded();
        Assert.Equal(["/Get-MountedImageInfo", "/English", "/LogPath:" + ps.DismLog], run.Calls[0]);
        if (remount)
        {
            Assert.Equal(["/Remount-Image", "/MountDir:" + ps.PathOf("Mount"), "/English", "/LogPath:" + ps.DismLog], run.Calls[1]);
        }
        else
        {
            Assert.Single(run.Calls);
        }
    }

    [Theory]
    [InlineData("No", "Ok", "L'image est montée en lecture seule dans ")]
    [InlineData("Yes", "Invalid", "L'image montée dans ")]
    public void CheckMounted_RejectsReadOnlyOrInvalidMounts(string readWrite, string status, string message)
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        ps.CreateFile("hive", "Mount", "Windows", "System32", "config", "SOFTWARE");
        ps.SetDismOutput(MountedInfo(ps.PathOf("Mount") + "\\", readWrite, status));

        var run = CheckMounted(ps);

        Assert.StartsWith(message + ps.PathOf("Mount"), run.Failure, StringComparison.Ordinal);
        Assert.Single(run.Calls);
    }

    [Fact]
    public void CheckMounted_UnknownMountOnlyWarnsButRequiresTheHive()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        using var ps = new PowerShellHarness();
        ps.SetDismOutput(DismSamples.Crlf(DismSamples.Read("get-mountedimageinfo-none.txt")));

        var missing = CheckMounted(ps);
        ps.CreateFile("hive", "Mount", "Windows", "System32", "config", "SOFTWARE");
        var present = CheckMounted(ps);

        Assert.Equal(
            $"Aucune image Windows montée dans {ps.PathOf("Mount")} (fichier {ps.PathOf("Mount", "Windows", "System32", "config", "SOFTWARE")} absent).",
            missing.Failure);
        present.AssertSucceeded();
        Assert.Contains("Aucune image montée par DISM", present.Output + present.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void RenameScript_CompilesWimgapiHelperBeforeTouchingTheImage()
    {
        if (!PowerShellHarness.Available)
        {
            return;
        }

        var preset = new Preset { Name = "Test" };
        preset.Output.Renames.Add(new EditionRename { Index = 1, Name = "Une" });
        var request = Request(SourceKind.Iso, @"D:\ISO\Win11.iso", 1);
        var (steps, _) = Build(preset, request);
        var script = Assert.IsType<PowerShellAction>(Assert.Single(steps.Step("install.rename").Actions)).Script;

        using var ps = new PowerShellHarness();
        var run = ps.RunScript(script);

        // Add-Type a compilé Ntlike.WimInformation ; le script s'arrête ensuite sur le fichier image absent.
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(@"Fichier image introuvable : C:\NTLike\Media\sources\install.wim", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("error CS", run.Error + run.Output, StringComparison.OrdinalIgnoreCase);
    }
}
