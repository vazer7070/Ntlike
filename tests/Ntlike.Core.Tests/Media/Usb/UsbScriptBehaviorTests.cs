using System.Security.Cryptography;
using System.Text.Json;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Media.Usb;
using Ntlike.Core.Planning;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Media.Usb;

/// <summary>
/// Scripts de la clé exécutés avec <c>pwsh</c> : volumes remplacés par des dossiers, cmdlets de stockage et outils simulés.
/// </summary>
public sealed class UsbScriptBehaviorTests : IDisposable
{
    private const string DevicePath = @"\\?\usbstor#essai";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ntlike-usb-");

    public UsbScriptBehaviorTests()
    {
        Directory.CreateDirectory(PathOf("temp"));
        Tool("diskpart.exe", """
            cat "$2" >> "$NTL_ROOT/diskpart.txt"
            echo ---- >> "$NTL_ROOT/diskpart.txt"
            if [ -f "$NTL_ROOT/echec" ]; then rm "$NTL_ROOT/echec"; exit 5; fi
            for l in $(sed -n 's/^assign letter=//p' "$2"); do mkdir -p "$NTL_ROOT/$l"; done
            """);
        Tool("mountvol.exe", """printf 'mountvol %s\n' "$*" >> "$NTL_ROOT/appels.txt" """);
        Tool("fsutil.exe", "exit 0");
        File.WriteAllText(PathOf("appels.txt"), string.Empty);
    }

    public void Dispose() => _root.Delete(recursive: true);

    private string PathOf(params string[] parts) => Path.Combine([_root.FullName, .. parts]);

    private string Calls => File.ReadAllText(PathOf("appels.txt"));

    private string State => PathOf("temp", "etat.json");

    private void Tool(string name, string body)
    {
        var path = PathOf("sys", "System32", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "#!/bin/sh\n" + body.ReplaceLineEndings("\n") + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private void Source(string relative, string? content = null, long? size = null)
    {
        var path = PathOf(["source", .. relative.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        file.Write(System.Text.Encoding.UTF8.GetBytes(content ?? relative));
        if (size is { } length)
        {
            file.SetLength(length);
        }
    }

    private void Media()
    {
        foreach (var name in new[] { "bootmgr", "setup.exe", "autounattend.xml", "boot/boot.sdi", "efi/boot/bootx64.efi", "sources/boot.wim", "sources/install.wim", "System Volume Information/x" })
        {
            Source(name);
        }
    }

    /// <summary>Exécute l'étape du plan, chemins du plan remplacés par ceux de l'essai.</summary>
    private PwshResult Run(string step, UsbKeyLayout layout = UsbKeyLayout.MbrFat32, string extra = "", bool iso = false, bool rollback = false, UsbDisk? disk = null, LinuxImageInfo? linux = null, bool persistent = false)
    {
        disk ??= UsbTestData.Key(size: 16 * UsbTestData.Gigabyte) with { DevicePath = DevicePath };
        var plan = UsbKeyPlanner.BuildPlan(UsbTestData.Request(iso ? @"D:\Win11.iso" : @"D:\Media", layout, disk, "Été") with { Linux = linux, Persistent = persistent }, TestTools.System32());
        var found = plan.Steps.Single(s => s.Id == "usb:" + step);
        var script = Assert.IsType<PowerShellAction>(rollback ? found.OpensScope!.Rollback[0] : found.Actions[0]).Script.ReplaceLineEndings("\n");
        var marker = script.LastIndexOf("# --- Clé USB : ", StringComparison.Ordinal);
        return PwshRunner.Run(
            script[..marker] + $$"""
                $NtlState = '{{State}}'
                $NtlStaging = '{{PathOf("temp", "source.iso")}}'
                $NtlSource = '{{(iso ? PathOf("Win11.iso") : PathOf("source"))}}'
                $NtlDism = '{{PathOf("sys", "System32", "dism.exe")}}'
                $NtlLog = 'dism.log'
                function Get-NtlikeUsbRoot([string]$Letter) { return Join-Path '{{_root.FullName}}' $Letter }
                function Start-Sleep { }
                function Get-Disk { param($Number, $ErrorAction)
                    [pscustomobject]@{ Number = 2; Path = '{{DevicePath}}'; Size = {{disk.SizeBytes}}; SerialNumber = ' 4C530001 '; PartitionStyle = 'MBR'; Signature = 305419896; IsSystem = $false; IsBoot = $false }
                }
                function Get-Partition { param([Parameter(ValueFromPipeline)]$Volume, $DriveLetter) process { [pscustomobject]@{ DiskNumber = 2 } } }
                function Get-Volume { param($FilePath, $ErrorAction) throw 'inconnu' }
                function Set-Volume { param($DriveLetter, $NewFileSystemLabel, $ErrorAction) Add-Content '{{PathOf("appels.txt")}}' "label $DriveLetter $NewFileSystemLabel" }
                function Write-VolumeCache { param($DriveLetter, $ErrorAction) }

                """ + extra + "\n" + script[marker..],
            new Dictionary<string, string> { ["SystemRoot"] = PathOf("sys"), ["NTL_ROOT"] = _root.FullName });
    }

    private void Succeeds(PwshResult result) => Assert.True(result.Succeeded, result.Output);

    private IEnumerable<string> Files(string letter) => Directory.Exists(PathOf(letter))
        ? Directory.EnumerateFiles(PathOf(letter), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(PathOf(letter), f).Replace('\\', '/')).Order(StringComparer.Ordinal)
        : [];

    private string[] Letters()
    {
        var state = JsonDocument.Parse(File.ReadAllText(State)).RootElement;
        return new[] { state.GetProperty("boot").GetString()!, state.GetProperty("data").GetString()! }.Where(l => l.Length > 0).ToArray();
    }

    [UnixPowerShellFact]
    public void Mbr_key_from_a_folder()
    {
        Media();
        Succeeds(Run("source"));
        Succeeds(Run("disk"));
        var letter = Assert.Single(Letters());
        Assert.Equal(
            ["select disk 2", "attributes disk clear readonly noerr", "clean", "convert mbr noerr", "create partition primary",
             "format quick fs=fat32 label=\"INACHEVEE\"", "active", $"assign letter={letter}", "----"],
            File.ReadAllLines(PathOf("diskpart.txt")));

        var copy = Run("copy");
        Succeeds(copy);
        Assert.Contains("[100.0%]", copy.Output);
        Assert.Equal(["autounattend.xml", "boot/boot.sdi", "bootmgr", "efi/boot/bootx64.efi", "setup.exe", "sources/boot.wim", "sources/install.wim"], Files(letter));
        Assert.Equal(File.GetLastWriteTimeUtc(PathOf("source", "setup.exe")), File.GetLastWriteTimeUtc(PathOf(letter, "setup.exe")));

        Tool("bootsect.exe", """echo "bootsect $*" >> "$NTL_ROOT/appels.txt" """);
        var boot = Run("boot");
        Succeeds(boot);
        Assert.DoesNotContain("AVERTISSEMENT", boot.Output);
        Assert.DoesNotContain("label", Calls);

        Succeeds(Run("finish"));
        Assert.Equal([$"bootsect /nt60 {letter}: /force /mbr", $"label {letter} Été"], File.ReadAllLines(PathOf("appels.txt")));
        Assert.False(File.Exists(State));
    }

    [UnixPowerShellFact]
    public void Gpt_key_is_limited_to_32_GB()
    {
        Media();
        var disk = UsbTestData.Key(size: 64 * UsbTestData.Gigabyte) with { DevicePath = DevicePath };
        Succeeds(Run("source", UsbKeyLayout.GptFat32, disk: disk));
        Succeeds(Run("disk", UsbKeyLayout.GptFat32, disk: disk));

        var lines = File.ReadAllLines(PathOf("diskpart.txt"));
        Assert.Contains("convert gpt", lines);
        Assert.Contains("create partition primary size=32000", lines);
        Assert.DoesNotContain("active", lines);
    }

    [UnixPowerShellFact]
    public void Two_partitions_keep_big_files_whole()
    {
        Media();
        Source("sources/install.esd", size: 5 * UsbTestData.Gigabyte);
        Succeeds(Run("source", UsbKeyLayout.Fat32Ntfs));
        Assert.Contains("\"bootMb\":2048", File.ReadAllText(State));

        // Le fichier de 5 Go n'est là que pour le contrôle des tailles.
        File.Delete(PathOf("source", "sources", "install.esd"));
        Succeeds(Run("disk", UsbKeyLayout.Fat32Ntfs));
        Succeeds(Run("copy", UsbKeyLayout.Fat32Ntfs));

        var letters = Letters();
        Assert.Contains("create partition primary size=2048", File.ReadAllLines(PathOf("diskpart.txt")));
        Assert.Contains("format quick fs=ntfs label=\"INACHEVEE\"", File.ReadAllLines(PathOf("diskpart.txt")));
        Assert.Equal(["autounattend.xml", "boot/boot.sdi", "bootmgr", "efi/boot/bootx64.efi", "setup.exe", "sources/boot.wim"], Files(letters[0]));
        Assert.Contains("sources/install.wim", Files(letters[1]));

        Succeeds(Run("finish", UsbKeyLayout.Fat32Ntfs));
        Assert.Equal([$"label {letters[1]} Été", $"label {letters[0]} Été"], File.ReadAllLines(PathOf("appels.txt")));
    }

    /// <summary>FAT32 refuse une date d'avant 1980 (ISO aux dates effacées) : le fichier est copié, à la date du jour.</summary>
    [UnixPowerShellFact]
    public void Date_refused_by_the_key_does_not_stop_the_copy()
    {
        Media();
        Succeeds(Run("source"));
        Succeeds(Run("disk"));

        var result = Run("copy", extra: """
            $script:list = ${function:Get-NtlikeUsbFiles}
            function Get-NtlikeUsbFiles { param([string]$Root) foreach ($file in @(& $script:list -Root $Root)) { if ($file.Relative -eq 'setup.exe') { $file.Date = 'refusée' }; $file } }
            """);

        Succeeds(result);
        Assert.Contains("7 fichiers copiés.", result.Output);
        Assert.Contains("sources/install.wim", Files(Letters()[0]));
    }

    /// <summary>32 000 Mo ne tiennent pas sur un disque à peine plus grand : la table des partitions et la partition réservée de GPT prennent leur place.</summary>
    [UnixPowerShellTheory]
    [InlineData(32_010, "create partition primary")]
    [InlineData(32_768, "create partition primary size=32000")]
    public void Partition_of_a_32_GB_key_fits(int megabytes, string expected)
    {
        Media();
        var disk = UsbTestData.Key(size: megabytes * 1024L * 1024) with { DevicePath = DevicePath };
        Succeeds(Run("source", UsbKeyLayout.GptFat32, disk: disk));
        Succeeds(Run("disk", UsbKeyLayout.GptFat32, disk: disk));

        Assert.Contains(expected, File.ReadAllLines(PathOf("diskpart.txt")));
    }

    /// <summary>Un gros fichier étranger au démarrage n'est que sur la partition NTFS.</summary>
    [UnixPowerShellFact]
    public void Big_file_outside_sources_goes_to_the_ntfs_partition_only()
    {
        Media();
        Source("Logiciels/suite.iso", size: 5 * UsbTestData.Gigabyte);
        Succeeds(Run("source", UsbKeyLayout.Fat32Ntfs));
        Assert.Contains("\"bootMb\":2048", File.ReadAllText(State));

        Source("boot/boot.sdi", size: 5 * UsbTestData.Gigabyte);
        var refused = Run("source", UsbKeyLayout.Fat32Ntfs);
        Assert.False(refused.Succeeded);
        Assert.Contains("boot.sdi dépasse 4 Go", refused.Output);
    }

    /// <summary>L'installation de Windows ne cherche autounattend.xml que sur un support amovible ; un SSD USB est un disque fixe.</summary>
    [UnixPowerShellTheory]
    [InlineData("Fixed", true, true)]
    [InlineData("Removable", true, false)]
    [InlineData("Fixed", false, false)]
    public void Answer_file_on_a_fixed_disk_is_a_warning(string type, bool answer, bool warned)
    {
        Media();
        if (!answer)
        {
            File.Delete(PathOf("source", "autounattend.xml"));
        }

        Succeeds(Run("source"));
        Succeeds(Run("disk"));
        Succeeds(Run("copy"));
        var result = Run("finish", extra: $"function Get-Volume {{ param($DriveLetter, $FilePath, $ErrorAction) [pscustomobject]@{{ DriveType = '{type}' }} }}");

        Succeeds(result);
        Assert.Equal(warned, result.Output.Contains("AVERTISSEMENT", StringComparison.Ordinal));
    }

    [UnixPowerShellFact]
    public void Install_wim_above_4_GB_is_split_on_the_key()
    {
        Media();
        Source("sources/install.wim", size: 5 * UsbTestData.Gigabyte);
        Succeeds(Run("source"));
        Succeeds(Run("disk"));
        Succeeds(Run("copy"));
        var letter = Letters()[0];
        Assert.DoesNotContain("sources/install.wim", Files(letter));

        Tool("dism.exe", """echo "$*" >> "$NTL_ROOT/appels.txt"; echo "[====== 42.0% ]" """);
        var split = Run("split");

        Succeeds(split);
        Assert.Contains("[====== 42.0% ]", split.Output);
        Assert.Equal(
            $"/English /Split-Image /ImageFile:{PathOf("source", "sources", "install.wim")} /SWMFile:{PathOf(letter, "sources", "install.swm")} /FileSize:3800 /LogPath:dism.log\n", Calls);
        Assert.Equal(5 * UsbTestData.Gigabyte, new FileInfo(PathOf("source", "sources", "install.wim")).Length);
    }

    [UnixPowerShellFact]
    public void Nothing_is_split_below_4_GB()
    {
        Media();
        Succeeds(Run("source"));
        Assert.Contains("Aucun découpage nécessaire.", Run("split").Output);
    }

    [UnixPowerShellTheory]
    [InlineData("sources/install.esd", 5, 16, "install.esd dépasse 4 Go")]
    [InlineData("sources/install.wim", 9, 8, "Pas assez de place")]
    public void Problems_are_found_before_erasing(string file, int size, int disk, string expected)
    {
        Media();
        Source(file, size: size * UsbTestData.Gigabyte);

        var result = Run("source", disk: UsbTestData.Key(size: disk * UsbTestData.Gigabyte) with { DevicePath = DevicePath });

        Assert.False(result.Succeeded);
        Assert.Contains(expected, result.Output);
    }

    [UnixPowerShellTheory]
    [InlineData("function Get-Disk { }")]
    [InlineData(@"function Get-Disk { [pscustomobject]@{ Number = 2; Path = '\\?\autre'; Size = 17179869184; SerialNumber = '4C530001'; PartitionStyle = 'MBR'; Signature = 305419896 } }")]
    [InlineData(@"function Get-Disk { [pscustomobject]@{ Number = 2; Path = '\\?\usbstor#essai'; Size = 17179869185; SerialNumber = '4C530001'; PartitionStyle = 'MBR'; Signature = 305419896 } }")]
    [InlineData(@"function Get-Disk { [pscustomobject]@{ Number = 2; Path = '\\?\usbstor#essai'; Size = 17179869184; SerialNumber = '4C530002'; PartitionStyle = 'MBR'; Signature = 305419896 } }")]
    [InlineData(@"function Get-Disk { [pscustomobject]@{ Number = 2; Path = '\\?\usbstor#essai'; Size = 17179869184; SerialNumber = '4C530001'; PartitionStyle = 'MBR'; Signature = 1 } }")]
    [InlineData(@"function Get-Disk { [pscustomobject]@{ Number = 2; Path = '\\?\usbstor#essai'; Size = 17179869184; SerialNumber = '4C530001'; PartitionStyle = 'MBR'; Signature = 305419896; IsBoot = $true } }")]
    [InlineData("function Get-Volume { param($FilePath, $ErrorAction) [pscustomobject]@{ DriveType = 'Removable' } }")]
    public void Another_disk_is_never_erased(string change)
    {
        Media();
        Succeeds(Run("source"));

        var result = Run("disk", extra: change);

        Assert.False(result.Succeeded);
        Assert.Contains("disque", result.Output);
        Assert.False(File.Exists(PathOf("diskpart.txt")));
    }

    [UnixPowerShellFact]
    public void Formatting_is_tried_twice()
    {
        Media();
        Succeeds(Run("source"));
        File.WriteAllText(PathOf("echec"), string.Empty);

        Succeeds(Run("disk"));
        Assert.Equal(2, File.ReadAllLines(PathOf("diskpart.txt")).Count(l => l == "clean"));
    }

    /// <summary>Échec après « clean » : la signature a changé, par diskpart lui-même. <paramref name="failures"/> : essais ratés de suite.</summary>
    [UnixPowerShellTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void Failure_after_clean_can_be_retried_and_resumed(int failures)
    {
        Tool("diskpart.exe", """
            cat "$2" >> "$NTL_ROOT/diskpart.txt"
            n=$(($(cat "$NTL_ROOT/essais" 2>/dev/null || echo 0) + 1)); echo $n > "$NTL_ROOT/essais"
            FAIL
            for l in $(sed -n 's/^assign letter=//p' "$2"); do mkdir -p "$NTL_ROOT/$l"; done
            """.Replace("FAIL", $"if [ $n -le {failures} ]; then exit 5; fi", StringComparison.Ordinal));
        var changing = $$"""
            function Get-Disk {
                $tries = 0
                if (Test-Path '{{PathOf("essais")}}') { $tries = [int](Get-Content '{{PathOf("essais")}}') }
                [pscustomobject]@{ Number = 2; Path = '{{DevicePath}}'; Size = 17179869184; SerialNumber = '4C530001'; PartitionStyle = 'MBR'; Signature = 305419896 + $tries; IsSystem = $false; IsBoot = $false }
            }
            """;
        Media();
        Succeeds(Run("source"));

        var result = Run("disk", extra: changing);
        if (failures == 2)
        {
            Assert.Contains("n'a pas pu être préparée (diskpart, code 5)", result.Output);
            result = Run("disk", extra: changing);
        }

        Succeeds(result);
        Assert.Equal(DevicePath + "|" + (305419896 + failures + 1), File.ReadAllText(PathOf("temp", "cle.txt")));
    }

    [UnixPowerShellFact]
    public void Formatting_does_not_retry_on_a_disk_with_a_new_signature()
    {
        Media();
        Succeeds(Run("source"));
        File.WriteAllText(PathOf("echec"), string.Empty);

        var result = Run("disk", extra: """
            $script:disk = Get-Disk
            function Get-Disk { return $script:disk }
            function Start-Sleep { $script:disk.Signature = 7 }
            """);

        Assert.False(result.Succeeded);
        Assert.Contains("contenu du disque", result.Output);
        Assert.Single(File.ReadAllLines(PathOf("diskpart.txt")), line => line == "clean");
    }

    [UnixPowerShellTheory]
    [InlineData("copy")]
    [InlineData("finish")]
    public void Same_disk_number_and_letters_are_not_enough_after_formatting(string step)
    {
        Media();
        Succeeds(Run("source"));
        Succeeds(Run("disk"));

        var result = Run(step, extra: """
            $script:disk = Get-Disk
            $script:disk.Signature = 7
            function Get-Disk { return $script:disk }
            """);

        Assert.False(result.Succeeded);
        Assert.Contains("disque", result.Output);
        Assert.Empty(Files(Letters()[0]));
        Assert.DoesNotContain("label ", Calls);
    }

    /// <summary>« Reprendre » après une copie interrompue : la clé que NTLike vient de formater n'a plus sa signature d'origine.</summary>
    [UnixPowerShellFact]
    public void Key_formatted_by_ntlike_is_accepted_again()
    {
        const string formatted = @"function Get-Disk { [pscustomobject]@{ Number = 2; Path = '\\?\usbstor#essai'; Size = 17179869184; SerialNumber = '4C530001'; PartitionStyle = 'MBR'; Signature = $script:signature } }";
        Media();
        Succeeds(Run("source"));
        Assert.False(Run("disk", extra: formatted + "; $script:signature = 7").Succeeded);
        Succeeds(Run("disk", extra: formatted + "; $script:signature = 305419896"));
        Assert.Equal(DevicePath + "|305419896", File.ReadAllText(PathOf("temp", "cle.txt")));
        File.WriteAllText(PathOf("temp", "cle.txt"), DevicePath + "|7");
        Succeeds(Run("disk", extra: formatted + "; $script:signature = 7"));
        Assert.False(Run("disk", extra: formatted + "; $script:signature = 8").Succeeded);
    }

    [UnixPowerShellFact]
    public void Unplugged_key_stops_the_copy()
    {
        Media();
        Succeeds(Run("source"));
        Succeeds(Run("disk"));

        var result = Run("copy", extra: "function Get-Partition { param($DriveLetter, $ErrorAction) [pscustomobject]@{ DiskNumber = 7 } }");

        Assert.False(result.Succeeded);
        Assert.Contains("a disparu", result.Output);
        Assert.Empty(Files(Letters()[0]));
    }

    [UnixPowerShellFact]
    public void Missing_boot_files_are_warnings()
    {
        Media();
        Succeeds(Run("source"));
        Succeeds(Run("disk"));

        var result = Run("boot");
        Succeeds(result);
        Assert.Contains("AVERTISSEMENT : Pas de démarrage UEFI", result.Output);
        Assert.Contains("AVERTISSEMENT : Pas de démarrage BIOS : bootmgr", result.Output);
        Assert.DoesNotContain("BIOS", Run("boot", UsbKeyLayout.GptFat32).Output);

        Succeeds(Run("copy"));
        Tool("bootsect.exe", "exit 3");
        Assert.Contains("AVERTISSEMENT : Pas de démarrage BIOS : bootsect, code 3.", Run("boot").Output);
    }

    [UnixPowerShellFact]
    public void Label_without_accents_when_fat32_refuses_them()
    {
        Media();
        Succeeds(Run("source"));
        Succeeds(Run("disk"));

        var result = Run("finish", extra: $"function Set-Volume {{ param($DriveLetter, $NewFileSystemLabel, $ErrorAction) if ($NewFileSystemLabel -ne 'Ete') {{ throw 'refus' }} Add-Content '{PathOf("appels.txt")}' $NewFileSystemLabel }}");

        Succeeds(result);
        Assert.Contains("AVERTISSEMENT : Étiquette adaptée : Ete", result.Output);
        Assert.Equal("Ete", Calls.Trim());
    }

    private string Iso(bool letter = true, bool attached = false, bool mounts = true) => $$"""
        $script:attached = ${{(attached ? "true" : "false")}}
        function Get-DiskImage { param($ImagePath, $ErrorAction) [pscustomobject]@{ ImagePath = $ImagePath; Attached = ($script:attached -or (Test-Path '{{PathOf("monte")}}')) } }
        function Mount-DiskImage { param($ImagePath, $Access, $ErrorAction)
            if ('{{mounts}}' -eq 'False' -and $ImagePath -notlike '*source.iso') { throw 'fichier fragmenté' }
            Set-Content '{{PathOf("monte")}}' x; Add-Content '{{PathOf("appels.txt")}}' "monte $(Split-Path -Leaf $ImagePath)" }
        function Dismount-DiskImage { param($ImagePath, $ErrorAction) Remove-Item '{{PathOf("monte")}}'; Add-Content '{{PathOf("appels.txt")}}' "démonte $(Split-Path -Leaf $ImagePath)" }
        function Get-Volume { param([Parameter(ValueFromPipeline)]$Image, $FilePath) process { [pscustomobject]@{ DriveLetter = '{{(letter ? "S" : "")}}'; Path = '\\?\Volume{1}\' } } }
        function Get-NtlikeFreeDriveLetter { 'S' }
        """;

    private void IsoFiles()
    {
        Media();
        Directory.Move(PathOf("source"), PathOf("S"));
        File.WriteAllText(PathOf("Win11.iso"), "iso");
    }

    /// <summary>Annulation ou échec : l'ISO est démonté, l'étiquette reste celle d'une clé inachevée.</summary>
    [UnixPowerShellFact]
    public void Cancelled_key_leaves_no_mounted_iso()
    {
        IsoFiles();
        Succeeds(Run("source", extra: Iso(), iso: true));
        Succeeds(Run("source", extra: Iso(), iso: true, rollback: true));

        Assert.Equal(["monte Win11.iso", "démonte Win11.iso"], File.ReadAllLines(PathOf("appels.txt")));
        Assert.False(File.Exists(State));
        Succeeds(Run("source", extra: Iso(), iso: true, rollback: true));
    }

    [UnixPowerShellFact]
    public void Iso_already_open_stays_mounted()
    {
        IsoFiles();
        Succeeds(Run("source", extra: Iso(attached: true), iso: true));
        Succeeds(Run("source", extra: Iso(attached: true), iso: true, rollback: true));

        Assert.Empty(Calls);
    }

    [UnixPowerShellFact]
    public void Iso_that_cannot_be_mounted_is_copied_first()
    {
        IsoFiles();
        Succeeds(Run("source", extra: Iso(letter: false, mounts: false), iso: true));
        Assert.True(File.Exists(PathOf("temp", "source.iso")));
        Succeeds(Run("source", extra: Iso(letter: false, mounts: false), iso: true, rollback: true));

        Assert.Equal(["monte source.iso", @"mountvol S: \\?\Volume{1}\", "mountvol S: /D", "démonte source.iso"], File.ReadAllLines(PathOf("appels.txt")));
        Assert.False(File.Exists(PathOf("temp", "source.iso")));
        Assert.True(File.Exists(PathOf("Win11.iso")));
    }

    private static readonly LinuxImageInfo Casper = new() { Kind = LinuxImageKind.Casper, Distribution = "ubuntu" };

    /// <summary>La clé est un fichier : <c>CreateFile</c> n'existe que sous Windows.</summary>
    private string Device => $"function Open-NtlikeUsbDevice([bool]$Write) {{ return [System.IO.File]::Open('{PathOf("disque")}', 'OpenOrCreate', 'ReadWrite', 'ReadWrite') }}\nfunction Update-Disk {{ param($Number, $ErrorAction) }}";

    [UnixPowerShellTheory]
    [InlineData(5_000_000)]
    [InlineData(8 * 1024 * 1024)]
    [InlineData(70_001)]
    public void Linux_iso_is_copied_as_it_is(int length)
    {
        var image = RandomNumberGenerator.GetBytes(length);
        File.WriteAllBytes(PathOf("Win11.iso"), image);
        Succeeds(Run("disk", UsbKeyLayout.Raw, Device, iso: true, linux: Casper));
        Assert.Equal(["select disk 2", "attributes disk clear readonly noerr", "clean", "----"], File.ReadAllLines(PathOf("diskpart.txt")));

        var write = Run("write", UsbKeyLayout.Raw, Device, iso: true, linux: Casper);
        Succeeds(write);
        Assert.Contains("[100.0%]", write.Output);
        Assert.Contains(Convert.ToHexStringLower(SHA256.HashData(image)), write.Output);
        var written = File.ReadAllBytes(PathOf("disque"));
        Assert.Equal(0, written.Length % 4096);

        // Le premier Mo n'est pas encore là : la clé ne semble pas bonne avant d'avoir été relue.
        var head = Math.Min(1024 * 1024, written.Length);
        Assert.Equal(-1, written.AsSpan(0, head).IndexOfAnyExcept((byte)0));
        Assert.Equal(image.Length > head ? image[head..] : [], written.AsSpan(head, Math.Max(0, length - head)).ToArray());

        // Une clé abîmée se voit à la relecture ; la bonne finit la création.
        if (length > head)
        {
            written[length - 1] ^= 1;
            File.WriteAllBytes(PathOf("disque"), written);
            var broken = Run("verify", UsbKeyLayout.Raw, Device, iso: true, linux: Casper);
            Assert.False(broken.Succeeded);
            Assert.Contains("abîmée", broken.Output);
            written[length - 1] ^= 1;
            File.WriteAllBytes(PathOf("disque"), written);
        }

        var verify = Run("verify", UsbKeyLayout.Raw, Device, iso: true, linux: Casper);
        Succeeds(verify);
        Assert.Contains("Clé prête", verify.Output);
        var key = File.ReadAllBytes(PathOf("disque"));
        Assert.Equal(written.Length, key.Length);
        Assert.Equal(image, key[..length]);
        Assert.Equal(-1, key.AsSpan(length).IndexOfAnyExcept((byte)0));
        Assert.Equal(["cle.txt"], Directory.GetFiles(PathOf("temp")).Select(f => Path.GetFileName(f)!));
    }

    /// <summary>
    /// Windows porte à la fin de la clé la copie de secours d'une table GPT faite pour une image plus petite, dès qu'il la voit : la clé reste bonne.
    /// </summary>
    [UnixPowerShellFact]
    public void Windows_may_repair_the_partition_table_of_the_image()
    {
        var image = UsbTestData.GptImage(6 * 1024 * 1024, Guid.NewGuid());
        File.WriteAllBytes(PathOf("Win11.iso"), image);
        var windows = $$"""
            function Repair {
                $key = [System.IO.File]::Open('{{PathOf("disque")}}', 'Open', 'ReadWrite', 'ReadWrite')
                try {
                    $header = New-Object byte[] 8
                    [void]$key.Seek(512, 'Begin'); [void]$key.Read($header, 0, 8)
                    if ([System.Text.Encoding]::ASCII.GetString($header) -cne 'EFI PART') { return }
                    foreach ($place in 451, 528, 544, 560) { [void]$key.Seek($place, 'Begin'); $key.Write([byte[]](1, 2, 3, 4), 0, 4) }
                }
                finally { $key.Dispose() }
            }
            function Update-Disk { param($Number, $ErrorAction) Repair }
            function Open-NtlikeUsbDevice([bool]$Write) {
                $device = [System.IO.File]::Open('{{PathOf("disque")}}', 'OpenOrCreate', 'ReadWrite', 'ReadWrite')
                Add-Member -InputObject $device ScriptMethod Flush { param($toDisk) $this.PSBase.Flush($true); Repair } -Force
                return $device
            }
            """;

        foreach (var step in new[] { "disk", "write", "verify" })
        {
            Succeeds(Run(step, UsbKeyLayout.Raw, windows, iso: true, linux: Casper));
        }

        var key = File.ReadAllBytes(PathOf("disque"));
        Assert.NotEqual(image[512..1024], key[512..1024]);
        Assert.Equal(image[..440], key[..440]);
        Assert.Equal(image[1024..], key[1024..]);
    }

    /// <summary>Une clé qui perd le premier Mo sans le dire ne démarrerait pas.</summary>
    [UnixPowerShellFact]
    public void A_key_that_loses_its_beginning_is_not_ready()
    {
        File.WriteAllBytes(PathOf("Win11.iso"), UsbTestData.GptImage(6 * 1024 * 1024, Guid.NewGuid()));
        Succeeds(Run("disk", UsbKeyLayout.Raw, Device, iso: true, linux: Casper));
        Succeeds(Run("write", UsbKeyLayout.Raw, Device, iso: true, linux: Casper));
        var deaf = $$"""
            function Update-Disk { param($Number, $ErrorAction) }
            function Open-NtlikeUsbDevice([bool]$Write) {
                $device = [System.IO.File]::Open('{{PathOf("disque")}}', 'OpenOrCreate', 'ReadWrite', 'ReadWrite')
                if ($Write) { Add-Member -InputObject $device ScriptMethod Write { param($buffer, $start, $count) $this.PSBase.Seek($count, 'Current') } -Force }
                return $device
            }
            """;

        var result = Run("verify", UsbKeyLayout.Raw, deaf, iso: true, linux: Casper);

        Assert.False(result.Succeeded);
        Assert.Contains("abîmée", result.Output);
        Assert.True(File.Exists(State));
    }

    [UnixPowerShellFact]
    public void Raw_copy_without_its_beginning_starts_again()
    {
        File.WriteAllBytes(PathOf("Win11.iso"), new byte[4096]);
        Succeeds(Run("disk", UsbKeyLayout.Raw, Device, iso: true, linux: Casper));
        Succeeds(Run("write", UsbKeyLayout.Raw, Device, iso: true, linux: Casper));
        File.Delete(PathOf("temp", "debut.bin"));

        var result = Run("verify", UsbKeyLayout.Raw, Device, iso: true, linux: Casper);

        Assert.False(result.Succeeded);
        Assert.Contains("doit reprendre depuis le début", result.Output);
    }

    /// <summary>Une image de plus de 2 Go ne tient pas dans un entier de 32 bits. La clé s'arrête au deuxième bloc : le reste est pareil.</summary>
    [UnixPowerShellFact]
    public void Large_image_is_copied_and_read_back()
    {
        using (var image = File.Create(PathOf("Win11.iso")))
        {
            image.SetLength(6_000_000_000);
        }

        const string key = """
            function Update-Disk { param($Number, $ErrorAction) }
            function Open-NtlikeUsbDevice([bool]$Write) {
                $key = [pscustomobject]@{ Blocks = 0 }
                $key | Add-Member ScriptMethod Write { param($buffer, $start, $count) $this.Blocks++; if ($this.Blocks -eq 2) { throw "clé pleine après $count" } }
                $key | Add-Member ScriptMethod Read { param($buffer, $start, $count) $this.Blocks++; if ($this.Blocks -eq 2) { throw "clé muette après $count" }; return $count }
                $key | Add-Member ScriptMethod Dispose { }
                return $key
            }
            """;
        Succeeds(Run("disk", UsbKeyLayout.Raw, key, iso: true, linux: Casper));
        Assert.Contains("clé pleine après 4194304", Run("write", UsbKeyLayout.Raw, key, iso: true, linux: Casper).Output);

        File.WriteAllBytes(PathOf("temp", "debut.bin"), new byte[4096]);
        File.WriteAllText(State, $$"""{"length":6000000000,"sha256":"0","head":"{{PathOf("temp", "debut.bin")}}"}""");
        Assert.Contains("clé muette après 4194304", Run("verify", UsbKeyLayout.Raw, key, iso: true, linux: Casper).Output);
    }

    [UnixPowerShellFact]
    public void Offline_disk_is_brought_online()
    {
        File.WriteAllBytes(PathOf("Win11.iso"), new byte[4096]);
        Succeeds(Run("disk", UsbKeyLayout.Raw, Device + "\n$script:disk = Get-Disk; $script:disk | Add-Member IsOffline $true; function Get-Disk { return $script:disk }", iso: true, linux: Casper));
        Assert.Equal(["select disk 2", "attributes disk clear readonly noerr", "online disk noerr", "clean", "----"], File.ReadAllLines(PathOf("diskpart.txt")));
    }

    [UnixPowerShellFact]
    public void Raw_copy_never_starts_on_another_disk()
    {
        File.WriteAllBytes(PathOf("Win11.iso"), new byte[4096]);
        var other = Device + "\nfunction Get-Disk { [pscustomobject]@{ Number = 2; Path = '" + DevicePath + "'; Size = 17179869184; SerialNumber = '4C530001'; PartitionStyle = 'MBR'; Signature = 1 } }";

        Assert.False(Run("disk", UsbKeyLayout.Raw, other, iso: true, linux: Casper).Succeeded);
        Assert.False(Run("write", UsbKeyLayout.Raw, other, iso: true, linux: Casper).Succeeded);
        Assert.False(File.Exists(PathOf("diskpart.txt")));
        Assert.False(File.Exists(PathOf("disque")));
    }

    [UnixPowerShellTheory]
    [InlineData(0, "Image vide")]
    [InlineData(8193, "Pas assez de place")]
    public void Raw_write_rechecks_the_open_image_before_accessing_the_device(int length, string message)
    {
        var disk = UsbTestData.Key(size: 8192) with { DevicePath = DevicePath };
        File.WriteAllBytes(PathOf("Win11.iso"), new byte[4096]);
        Succeeds(Run("disk", UsbKeyLayout.Raw, Device, iso: true, disk: disk, linux: Casper));
        File.WriteAllBytes(PathOf("Win11.iso"), new byte[length]);

        var result = Run("write", UsbKeyLayout.Raw, Device, iso: true, disk: disk, linux: Casper);

        Assert.False(result.Succeeded);
        Assert.Contains(message, result.Output);
        Assert.False(File.Exists(PathOf("disque")));
    }

    [UnixPowerShellTheory]
    [InlineData(@"D:\Win11.iso")]
    [InlineData(@"C:\NTLike")]
    public void Raw_write_still_protects_the_source_and_workspace(string path)
    {
        File.WriteAllBytes(PathOf("Win11.iso"), new byte[4096]);
        Succeeds(Run("disk", UsbKeyLayout.Raw, Device, iso: true, linux: Casper));
        var volume = $$"""

            function Get-Volume {
                param($FilePath, $ErrorAction)
                if ($FilePath -ne '{{path}}') { throw 'inconnu' }
                [pscustomobject]@{ DriveType = 'Removable' }
            }
            """;

        var result = Run("write", UsbKeyLayout.Raw, Device + volume, iso: true, linux: Casper);

        Assert.False(result.Succeeded);
        Assert.Contains("Ce disque contient", result.Output);
        Assert.False(File.Exists(PathOf("disque")));
    }

    [UnixPowerShellFact]
    public void Raw_write_requires_a_prepared_disk_even_if_it_is_blank()
    {
        File.WriteAllBytes(PathOf("Win11.iso"), new byte[4096]);
        var blank = Device + "\n$script:disk = Get-Disk; $script:disk.PartitionStyle = 'RAW'; function Get-Disk { return $script:disk }";

        var result = Run("write", UsbKeyLayout.Raw, blank, iso: true, linux: Casper);

        Assert.False(result.Succeeded);
        Assert.Contains("disque", result.Output);
        Assert.False(File.Exists(PathOf("disque")));

        Succeeds(Run("disk", UsbKeyLayout.Raw, blank, iso: true, linux: Casper));
        Succeeds(Run("write", UsbKeyLayout.Raw, blank, iso: true, linux: Casper));
        Assert.Equal(4096, new FileInfo(PathOf("disque")).Length);
    }

    [UnixPowerShellFact]
    public void Linux_files_on_fat32_keep_the_changes_of_the_session()
    {
        const string menu = "set timeout=30\nmenuentry \"Essayer\" {\n\tlinux\t/casper/vmlinuz  --- quiet splash\n\tinitrd\t/casper/initrd\n}\nmenuentry \"Mémoire\" {\n\tlinux16 /boot/memtest86+x64.bin\n}\n";
        Source("boot/grub/grub.cfg", menu);
        Source("boot/grub/loopback.cfg", "linux /casper/vmlinuz iso-scan/filename=${iso_path} persistent ---\n");
        Source("isolinux/txt.cfg", "label live\n  kernel /casper/vmlinuz\n  append file=/cdrom/x initrd=/casper/initrd quiet --- \n");
        Source("casper/filesystem.squashfs");
        Source("EFI/boot/bootx64.efi");
        Source("md5sum.txt", "00000000000000000000000000000000  ./boot/grub/grub.cfg\n11111111111111111111111111111111  ./casper/filesystem.squashfs\n");

        Succeeds(Run("source", linux: Casper, persistent: true));
        Succeeds(Run("disk", linux: Casper, persistent: true));
        Assert.Contains("create partition primary size=321", File.ReadAllLines(PathOf("diskpart.txt")));
        Succeeds(Run("copy", linux: Casper, persistent: true));
        var result = Run("menu", linux: Casper, persistent: true);
        Succeeds(result);
        Assert.DoesNotContain("AVERTISSEMENT", result.Output);

        var key = PathOf(Letters()[0]);
        var written = File.ReadAllText(Path.Combine(key, "boot", "grub", "grub.cfg"));
        Assert.Equal(menu.Replace("vmlinuz  ---", "vmlinuz persistent ---", StringComparison.Ordinal), written);
        Assert.Equal(File.ReadAllText(PathOf("source", "boot", "grub", "loopback.cfg")), File.ReadAllText(Path.Combine(key, "boot", "grub", "loopback.cfg")));
        Assert.Contains("  append file=/cdrom/x initrd=/casper/initrd quiet persistent ---", File.ReadAllText(Path.Combine(key, "isolinux", "txt.cfg")));
        Assert.Contains("  kernel /casper/vmlinuz\n", File.ReadAllText(Path.Combine(key, "isolinux", "txt.cfg")));
        var sum = Convert.ToHexStringLower(MD5.HashData(File.ReadAllBytes(Path.Combine(key, "boot", "grub", "grub.cfg"))));
        Assert.Equal($"{sum}  ./boot/grub/grub.cfg\n11111111111111111111111111111111  ./casper/filesystem.squashfs\n", File.ReadAllText(Path.Combine(key, "md5sum.txt")));

        var boot = Run("boot", linux: Casper);
        Succeeds(boot);
        Assert.Contains("seule la copie brute", boot.Output);
        Assert.DoesNotContain("bootmgr", boot.Output);
        Assert.Contains("La clé", Run("menu", linux: Casper, persistent: true, extra: "function Get-NtlikeUsbRoot { throw 'La clé' }").Output);
    }

    [UnixPowerShellFact]
    public void Menu_follows_the_label_of_the_key()
    {
        Source("EFI/BOOT/grub.cfg", "search --no-floppy --set=root -l 'Fedora-WS-Live-44'\nlinux /images/vmlinuz root=live:CDLABEL=Fedora-WS-Live-44 rd.live.image\n");
        Source("LiveOS/squashfs.img");
        var fedora = Casper with { Kind = LinuxImageKind.Anaconda, Label = "Fedora-WS-Live-44" };
        Succeeds(Run("source", linux: fedora));
        Succeeds(Run("disk", linux: fedora));
        Succeeds(Run("copy", linux: fedora));
        Succeeds(Run("menu", linux: fedora));

        Assert.Equal(
            "search --no-floppy --set=root -l 'ETE'\nlinux /images/vmlinuz root=live:CDLABEL=ETE rd.live.image\n",
            File.ReadAllText(PathOf(Letters()[0], "EFI", "BOOT", "grub.cfg")));
        Succeeds(Run("finish", linux: fedora));
        Assert.Contains("ETE", Calls);
    }

    [UnixPowerShellFact]
    public void Linux_file_above_4_GB_asks_for_the_raw_copy()
    {
        Source("casper/filesystem.squashfs", size: 5 * UsbTestData.Gigabyte);
        var result = Run("source", linux: Casper);
        Assert.False(result.Succeeded);
        Assert.Contains("choisissez la copie brute", result.Output);
    }
}

/// <summary>Voir <see cref="UnixPowerShellFactAttribute"/>.</summary>
public sealed class UnixPowerShellTheoryAttribute : TheoryAttribute
{
    public UnixPowerShellTheoryAttribute() => Skip = new UnixPowerShellFactAttribute().Skip;
}
