using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Deployment.Pxe;

/// <summary>iPXE servi par WDS : fichiers écrits, script exécuté sur un serveur simulé, réunion des programmes.</summary>
public sealed class PxeWdsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ntlike-wds-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Files_are_written_for_windows_and_linux()
    {
        var windows = PxePlanner.CreateArtifacts(Deploy.Global(Preset())).ToList();
        PlanAssert.WellFormed(windows);
        var script = windows.OutputFile(@"PXE\Set-NtlikeWdsBoot.ps1");
        Assert.Equal(TextFileEncoding.Utf8Bom, script.Encoding);
        Deploy.AssertCrlf(script.Content);
        Deploy.AssertPowerShell51(("Set-NtlikeWdsBoot", script.Content));
        Deploy.AssertLf(windows.OutputFile(@"PXE\autoexec.ipxe").Content);
        Assert.Contains("set ntl-script tftp://192.168.1.10/default.ipxe\n", windows.OutputFile(@"PXE\autoexec.ipxe").Content, StringComparison.Ordinal);
        var action = Assert.IsType<CollectIpxeProgramsAction>(Assert.Single(windows[^1].Actions));
        Assert.Equal(
            ["undionly.kkpxe", "secureboot/snponly-shimx64.efi", "secureboot/snponly.efi", "secureboot/mmx64.efi", "secureboot/arm64-efi/snponly-shimaa64.efi", "secureboot/arm64-efi/snponly.efi", "secureboot/arm64-efi/mmaa64.efi"],
            action.Files.Select(f => f.Path));
        Assert.Null(action.Source);

        var linux = PxePlanner.CreateArtifacts(Deploy.Global(Preset(Linux))).ToList();
        Assert.Contains("set ntl-script http://192.168.1.10/ntlike/Labo/boot.ipxe\n", linux.OutputFile(@"PXE\autoexec.ipxe").Content, StringComparison.Ordinal);
        Assert.Contains("[string]$WebUrl = 'http://192.168.1.10/ntlike/Labo'", linux.OutputFile(@"PXE\Set-NtlikeWdsBoot.ps1").Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Fog_gives_the_script_and_the_programs()
    {
        var steps = PxePlanner.CreateArtifacts(Deploy.Global(Preset(p =>
        {
            p.Deployment.Pxe.ServerAddress = null;
            p.Deployment.Fog.Enabled = true;
            p.Deployment.Fog.ServerUrl = "http://192.168.1.20/fog";
        }))).ToList();

        var text = steps.OutputFile(@"PXE\autoexec.ipxe").Content;
        Assert.Contains("item script FOG\n", text, StringComparison.Ordinal);
        Assert.Contains("set next-server 192.168.1.20\nchain ${ntl-script}", text, StringComparison.Ordinal);
        Assert.Equal("tftp://192.168.1.20", Assert.IsType<CollectIpxeProgramsAction>(steps[^1].Actions[0]).Source);
    }

    /// <summary>iPXE n'accepte qu'une adresse dans <c>next-server</c> : un nom est résolu à l'écriture.</summary>
    [Fact]
    public void Server_name_is_replaced_by_its_address()
    {
        var preset = Preset(p => p.Deployment.Pxe.ServerAddress = "fog.exemple.local");
        var settings = PxeSettings.FromPreset(preset)!;
        Assert.Contains("set ntl-script tftp://SERVEUR_PXE/default.ipxe\n", Autoexec(settings), StringComparison.Ordinal);
        Assert.Contains("set next-server SERVEUR_PXE\n", Autoexec(settings), StringComparison.Ordinal);

        var resolved = Autoexec(settings with { Server = "192.168.1.30" });
        Assert.Contains("set ntl-script tftp://192.168.1.30/default.ipxe\n", resolved, StringComparison.Ordinal);
        Assert.Contains("set next-server 192.168.1.30\n", resolved, StringComparison.Ordinal);

        var actions = PxePlanner.CreateArtifacts(Deploy.Global(preset)).First().Actions;
        Assert.Contains("autoexec.ipxe", Assert.Single(actions.OfType<PowerShellAction>()).Script, StringComparison.Ordinal);
    }

    /// <summary>WDS donne ses propres fichiers : l'adresse web du script suffit.</summary>
    [Theory]
    [InlineData(DhcpServerKinds.Wds, false, "wds.exemple.local")]
    [InlineData(DhcpServerKinds.Wds, true, "wds.exemple.local")]
    [InlineData(DhcpServerKinds.Wds | DhcpServerKinds.Windows, false, null)]
    public void Script_address_is_enough_for_wds_alone(DhcpServerKinds servers, bool linux, string? expected)
    {
        var preset = Preset(p =>
        {
            p.Deployment.Pxe.ServerAddress = null;
            p.Deployment.Pxe.DhcpServers = servers;
            if (linux)
            {
                Linux(p);
                p.Deployment.Pxe.Linux.Url = "http://wds.exemple.local/labo";
                p.Deployment.Pxe.Linux.Folder = @"{output}\web";
                p.Deployment.Pxe.Wds.Iis = true;
            }
            else
            {
                p.Deployment.Pxe.IpxeBootFile = "http://wds.exemple.local/labo/menu.ipxe";
            }
        });

        var settings = PxeSettings.FromPreset(preset);
        Assert.Equal(expected, settings?.Server);
        Assert.Equal(expected is null, PresetValidator.Validate(preset).Any(i => i.Code == "NTL-PXE-102"));
        if (settings is not null)
        {
            Assert.Contains($"set ntl-script http://wds.exemple.local/labo/{(linux ? "boot" : "menu")}.ipxe\n", Autoexec(settings), StringComparison.Ordinal);
            Assert.Equal("http://wds.exemple.local/labo", settings.Wds!.WebUrl);
            Assert.Equal(linux ? "Labo" : "web", settings.Wds.WebFolder);
        }
    }

    [Theory]
    [InlineData(10, "choose --default script --timeout 10000 ntl-entry")]
    [InlineData(0, "choose --default script ntl-entry")]
    [InlineData(null, null)]
    public void Menu_follows_the_preset(int? seconds, string? choice)
    {
        var text = Autoexec(o => o.MenuSeconds = seconds);

        Assert.StartsWith("#!ipxe\n", text, StringComparison.Ordinal);
        Assert.True(text.All(char.IsAscii));
        Assert.Equal(choice is not null, text.Contains("menu NTLike", StringComparison.Ordinal));
        Assert.Contains(choice ?? "set ntl-entry script\n:menu\ngoto ${ntl-entry}", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Menu_entries_can_be_removed_but_the_default_one_stays()
    {
        var text = Autoexec(o => (o.WindowsEntry, o.DiskEntry, o.DefaultEntry) = (false, false, PxeWdsEntry.Disk));

        Assert.DoesNotContain("item windows", text, StringComparison.Ordinal);
        Assert.Contains("item disk", text, StringComparison.Ordinal);
        Assert.Contains("--default disk", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("undionly.kkpxe", "")]
    [InlineData("secureboot/snponly-shimx64.efi", "secureboot/snponly.efi secureboot/mmx64.efi?")]
    [InlineData("a/shimaa64.efi", "a/grubaa64.efi a/mmaa64.efi?")]
    public void Signed_loader_brings_what_it_reads(string file, string expected) =>
        Assert.Equal(expected, string.Join(' ', IpxePrograms.Next(file).Select(f => f.Path + (f.IsOptional ? "?" : string.Empty))));

    /// <summary>Installe deux fois puis retire : rien ne change au second passage, et tout revient comme avant.</summary>
    [Theory]
    [InlineData("Garder", false, "x86 x64 x86uefi x64uefi arm64")]
    [InlineData("Refuser", true, "x86 x64 x86uefi x64uefi arm64")]
    [InlineData("Convertir", false, "x86 x64 x64uefi")]
    public void Server_script_can_be_run_again_and_undone(string slash, bool withIis, string architectures)
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer(slash, withIis, architectures, """
            Set-Content (Join-Path $remote 'default.ipxe') 'ancien'
            $before = Get-FakeServer
            Install
            $first = Get-FakeServer
            Install
            'SAME|' + ($first -eq (Get-FakeServer))
            foreach ($a in 'x86', 'x64uefi', 'arm64') {
                $key = $wds + '\WDSPXE\Providers\BINLSVC\BootPrograms\' + $a
                if (Test-Path $key) { $v = Get-ItemProperty -LiteralPath $key; 'BOOT|' + $a + '|' + $v.Default + '|' + $v.N12 }
            }
            'WINDOWS|' + (@([System.IO.File]::ReadAllText((Join-Path $remote 'default.ipxe')) -split '\n' | Where-Object { $_ -like 'set ntl-wds-*' }) -join ',')
            'ROOT|' + ((Get-ChildItem -File $remote | Sort-Object Name).Name -join ',')
            'IIS|' + [System.IO.File]::ReadAllText([Microsoft.Web.Administration.ServerManager]::File)
            Install -Remove
            'BACK|' + ($before -eq (Get-FakeServer))
            Compare-Object ($before -split "`n") ((Get-FakeServer) -split "`n") | Out-String -Width 300
            """);

        Assert.Contains("SAME|True", result);
        Assert.True(result.Contains("BACK|True"), string.Join('\n', result));
        var separator = slash == "Garder" ? '/' : '\\';
        Assert.Contains($"BOOT|x86|Boot{separator}NTLike{separator}undionly.kkpxe|Boot{separator}NTLike{separator}undionly.kkpxe", result);
        Assert.Contains(result, l => l.StartsWith("BOOT|x64uefi|Boot" + separator + "NTLike", StringComparison.Ordinal));
        Assert.Contains(
            @"WINDOWS|set ntl-wds-bios boot\x64\pxeboot.n12,set ntl-wds-i386 Boot\x86\bootmgfw.efi,set ntl-wds-x86_64 Boot\x64\bootmgfw.efi,set ntl-wds-arm64 boot\arm64\bootmgfw.efi",
            result);

        // iPXE et shim ne séparent les dossiers que sur « / » : avec « \ », la suite est cherchée à la racine.
        Assert.Equal(slash == "Garder" ? "ROOT|autoexec.ipxe,default.ipxe" : "ROOT|autoexec.ipxe,default.ipxe,mmx64.efi,snponly.efi", result.Single(l => l.StartsWith("ROOT|", StringComparison.Ordinal)));
        var iis = result.Single(l => l.StartsWith("IIS|", StringComparison.Ordinal));
        Assert.Contains("\"/ntlike/Labo\"", iis, StringComparison.Ordinal);
        Assert.Contains("\".squashfs\"", iis, StringComparison.Ordinal);
        Assert.Contains("\".0-31-generic\"", iis, StringComparison.Ordinal);
        Assert.Contains("allowDoubleEscaping=True", iis, StringComparison.Ordinal);
    }

    /// <summary>
    /// wdsmgfw.efi redemande son programme à WDS, qui rendrait iPXE : l'entrée « Windows » démarre celui que WDS donne ensuite. Le registre,
    /// lui, retrouve le choix d'origine.
    /// </summary>
    [Fact]
    public void Windows_entry_never_asks_wds_again()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer("Garder", withIis: true, "x86 x64 x86uefi x64uefi arm64", """
            wdsutil.exe /Set-Server '/BootProgram:Boot\x64\wdsmgfw.efi' '/N12BootProgram:Boot\x64\wdsmgfw.efi' /Architecture:x64uefi > $null
            $before = Get-FakeServer
            Install
            Install
            'WINDOWS|' + (@([System.IO.File]::ReadAllText((Join-Path $remote 'Boot/NTLike/secureboot/autoexec.ipxe')) -split '\n') -contains 'set ntl-wds-x86_64 Boot\x64\bootmgfw.efi')
            Install -Remove
            'BACK|' + ($before -eq (Get-FakeServer))
            """);

        Assert.Contains("WINDOWS|True", result);
        Assert.Contains("BACK|True", result);
    }

    /// <summary>
    /// Sans image de démarrage, WDS annonce aux postes UEFI un programme qu'il n'a pas : celui du serveur est copié, puis retiré, sauf si une image ajoutée
    /// depuis s'en sert. Sur un vrai Windows, le test écrirait dans son dossier : il n'y est pas joué.
    /// </summary>
    [NonWindowsFact]
    public void Uefi_computers_get_the_first_program_of_wds()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer("Garder", withIis: true, "x86 x64 x86uefi x64uefi arm64", """
            $loader = Join-Path $remote 'Boot/x64/wdsmgfw.efi'
            Remove-Item $loader
            'WARN|' + (@(& $server 3>&1 6>$null | Where-Object { $_ -match 'wdsmgfw' }).Count)
            Install -Remove
            $own = Join-Path $env:SystemRoot 'Boot/PXE'
            $null = New-Item -ItemType Directory -Force $own
            [System.IO.File]::WriteAllText((Join-Path $own 'wdsmgfw.efi'), 'celui du serveur')
            $before = Get-FakeServer
            'SILENT|' + (@(& $server 3>&1 6>$null | Where-Object { $_ -match 'wdsmgfw' }).Count)
            Install
            'COPIED|' + [System.IO.File]::ReadAllText($loader)
            Install -Remove
            'BACK|' + ($before -eq (Get-FakeServer))
            Install
            $null = New-Item -ItemType Directory -Force (Join-Path $remote 'Boot/x64/Images')
            [System.IO.File]::WriteAllText((Join-Path $remote 'Boot/x64/Images/boot.wim'), 'image')
            Install -Remove
            'KEPT|' + (Test-Path $loader)
            """);

        Assert.Equal(["WARN|1", "SILENT|0", "COPIED|celui du serveur", "BACK|True", "KEPT|True"], result.Where(l => l.Contains('|', StringComparison.Ordinal)));
    }

    /// <summary>Une première version du script ne trouvait pas le programme sans F12 : son état ne le dit pas, et il revient quand même.</summary>
    [Fact]
    public void State_of_the_first_version_gives_the_program_back()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer("Garder", withIis: true, "x86 x64 x86uefi x64uefi arm64", """
            $before = Get-FakeServer
            Install
            $file = Join-Path $env:ProgramData 'NTLike/wds-boot.json'
            $saved = [System.IO.File]::ReadAllText($file) | ConvertFrom-Json
            'KNOWN|' + (@($saved.Boot | ForEach-Object { [string]$_.N12 }) -join ',')
            foreach ($entry in $saved.Boot) { $entry.N12 = $null }
            [System.IO.File]::WriteAllText($file, (ConvertTo-Json -InputObject $saved -Depth 6))
            Install -Remove
            'BACK|' + ($before -eq (Get-FakeServer))
            Compare-Object ($before -split "`n") ((Get-FakeServer) -split "`n") | Out-String -Width 300
            """);

        Assert.Contains(@"KNOWN|boot\x86\pxeboot.n12,boot\x64\pxeboot.n12,,,boot\arm64\bootmgfw.efi", result);
        Assert.True(result.Contains("BACK|True"), string.Join('\n', result));
    }

    /// <summary>Ce que l'administrateur a changé entre-temps est gardé, et le site d'un autre port est créé puis retiré.</summary>
    [Fact]
    public void Later_choices_of_the_administrator_are_kept()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer("Garder", withIis: true, "x86 x64 x64uefi x86uefi arm64", """
            $before = Get-FakeServer
            Install -WebUrl 'http://192.168.1.10:8080/labo'
            'SITE|' + [System.IO.File]::ReadAllText([Microsoft.Web.Administration.ServerManager]::File).Contains('*:8080:') + '|' + $global:Fake.Firewall
            wdsutil.exe /Set-Server '/BootProgram:Boot\x86\wdsmgfw.efi' /Architecture:x86uefi > $null
            New-ItemProperty -LiteralPath ($wds + '\WDSTFTP') -Name ReadFilter -PropertyType MultiString -Value ([string[]](@((Get-ItemProperty -LiteralPath ($wds + '\WDSTFTP')).ReadFilter) + 'outils\*'))
            Install -Remove
            'KEPT|' + (Get-ItemProperty -LiteralPath ($wds + '\WDSPXE\Providers\BINLSVC\BootPrograms\x86uefi')).Default
            'FILTER|' + ((Get-ItemProperty -LiteralPath ($wds + '\WDSTFTP')).ReadFilter -join ' ')
            'GONE|' + [System.IO.File]::ReadAllText([Microsoft.Web.Administration.ServerManager]::File).Contains('8080') + '|' + @($global:Fake.Firewall).Count
            """);

        Assert.Contains("SITE|True|NTLike-Web-8080 8080", result);
        Assert.Contains(@"KEPT|Boot\x86\wdsmgfw.efi", result);
        Assert.Contains(@"FILTER|\boot\* \tmp\* boot\* tmp\* outils\*", result);
        Assert.Contains("GONE|False|0", result);
    }

    /// <summary>Un passage coupé, un dossier du même nom et un script coupé avant le déplacement ne perdent aucun fichier d'origine.</summary>
    [Fact]
    public void Original_files_survive_an_interrupted_run()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer("Garder", withIis: true, "x86 x64 x86uefi x64uefi arm64", """
            $script = Join-Path $remote 'default.ipxe'
            Set-Content $script 'ancien'
            $folder = Join-Path $remote 'Boot/NTLike'
            $null = New-Item -ItemType Directory (Join-Path $folder 'a')
            Set-Content (Join-Path $folder 'a/b.txt') 'à moi'
            $before = Get-FakeServer
            $null = New-Item -ItemType Directory (Join-Path $env:ProgramData 'NTLike')
            $backup = Join-Path $env:ProgramData 'NTLike/wds-boot/0123'
            ConvertTo-Json @{ Boot = @(); Filter = $null; Files = @(@{ Path = $script; Backup = $backup }); Iis = $null } -Depth 4 | Set-Content (Join-Path $env:ProgramData 'NTLike/wds-boot.json')
            Install
            'MOVED|' + (Get-Content $backup)
            Install
            Install -Remove
            'BACK|' + ($before -eq (Get-FakeServer))
            """);

        Assert.Contains("MOVED|ancien", result);
        Assert.Contains("BACK|True", result);
    }

    [Fact]
    public void Uefi_programs_are_set_even_if_wdsutil_refuses_the_second_one()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer("Garder", withIis: true, "x86 x64 x86uefi x64uefi arm64", """
            $global:FakeUefiN12 = $false
            $before = Get-FakeServer
            Install
            $v = Get-ItemProperty -LiteralPath ($wds + '\WDSPXE\Providers\BINLSVC\BootPrograms\x64uefi')
            'BOOT|' + $v.Default + '|' + $v.N12
            Install -Remove
            'BACK|' + ($before -eq (Get-FakeServer))
            """);

        Assert.Contains("BOOT|Boot/NTLike/secureboot/snponly-shimx64.efi|Boot/NTLike/secureboot/snponly-shimx64.efi", result);
        Assert.Contains("BACK|True", result);
    }

    /// <summary>WDS désinstallé avant <c>-Remove</c> : le reste est quand même remis.</summary>
    [Fact]
    public void Removal_works_after_the_wds_role_is_gone()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer("Garder", withIis: false, "x86 x64 x86uefi x64uefi arm64", """
            Set-Content (Join-Path $remote 'default.ipxe') 'ancien'
            Install
            foreach ($key in @($global:Fake.Registry.Keys)) { $global:Fake.Registry.Remove($key) }
            $global:Fake.Services.Remove('WDSServer')
            Remove-Item -LiteralPath $remote -Recurse -Force
            Save-FakeServer
            Install -Remove
            'IIS|' + ($global:Fake.Features -contains 'Web-Static-Content') + '|' + @($global:Fake.Grants).Count
            'DATA|' + (Test-Path (Join-Path $env:ProgramData 'NTLike'))
            """);

        Assert.Contains("IIS|False|0", result);
        Assert.Contains("DATA|False", result);
    }

    [Fact]
    public void Web_address_is_read_back_and_a_missing_library_is_installed()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer("Garder", withIis: false, "x86 x64 x86uefi x64uefi arm64", """
            $global:FakeLibrary = $false
            Install
            'TOOLS|' + ($global:Fake.Features -contains 'Web-Scripting-Tools')
            'READ|' + ($global:Calls -like 'web *')
            $iis = [System.IO.File]::ReadAllText([Microsoft.Web.Administration.ServerManager]::File)
            'OPEN|' + $iis.Contains('hiddenSegments=clear') + '|' + $iis.Contains('fileExtensions=clear')
            $global:FakeWeb = 'refus 404'
            'WARN|' + (([string](& $server 3>&1 6>$null)) -replace '\s')
            Install -Remove
            'GONE|' + ($global:Fake.Features -join ' ')
            """);

        Assert.Contains("TOOLS|True", result);
        Assert.Contains("READ|web http://192.168.1.10/ntlike/Labo/casper/vmlinuz-6.8.0-31-generic", result);
        Assert.Contains("OPEN|True|True", result);
        Assert.Contains("WARN|http://192.168.1.10/ntlike/Labo/casper/vmlinuz-6.8.0-31-generic:refus404", result);
        Assert.Contains("GONE|WDS WDS-Deployment", result);
    }

    /// <summary>Par un tube, wdsutil écrit en UTF-16 : la raison de son refus reste lisible dans l'avertissement.</summary>
    [Fact]
    public void Refusal_of_wdsutil_is_readable()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer("Garder", withIis: true, "x86 x64 x64uefi x86uefi", "([string](& $server 3>&1 6>$null)).Contains([char]0); & $server 3>&1 6>$null | ForEach-Object { 'WARN|' + $_ }");

        Assert.Contains("False", result);
        Assert.Contains(result, l => l.StartsWith("WARN|Architecture arm64", StringComparison.Ordinal) && l.EndsWith("Architecture non valide : arm64", StringComparison.Ordinal));
    }

    /// <summary>L'essai sur un vrai serveur Windows ne se lance qu'à la demande : sa syntaxe est contrôlée ici, comme celle du serveur simulé.</summary>
    [Theory]
    [InlineData("Test-Wds.ps1")]
    [InlineData("Test-WdsMachines.ps1")]
    [InlineData("wds", "Serveur-Simule.ps1")]
    public void Scripts_of_the_trials_are_valid_in_powershell_51(params string[] file) =>
        ScriptChecks.AssertPowerShell51(File.ReadAllText(Path.Combine([PresetTestFiles.Root, "tests", "EndToEnd", "linux", .. file])));

    [Fact]
    public async Task Programs_come_from_a_folder_or_an_archive()
    {
        IpxeFile[] files = [new("undionly.kkpxe"), new("secureboot/snponly-shimx64.efi"), new("secureboot/mmx64.efi", IsOptional: true)];
        var source = Path.Combine(_folder, "source");
        Directory.CreateDirectory(Path.Combine(source, "secureboot"));
        await File.WriteAllTextAsync(Path.Combine(source, "undionly.kkpxe"), "bios");
        await File.WriteAllTextAsync(Path.Combine(source, "snponly-shimx64.efi"), "shim");
        await CollectAsync(files, source, "dossier");
        Assert.Equal("shim", await File.ReadAllTextAsync(Path.Combine(_folder, "dossier", "secureboot", "snponly-shimx64.efi")));

        var zip = Path.Combine(_folder, "ipxe.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "fog/undionly.kkpxe", "fog/secureboot/snponly-shimx64.efi", "fog/../../ailleurs" })
            {
                await using var entry = archive.CreateEntry(name).Open();
                await entry.WriteAsync(Encoding.ASCII.GetBytes(name));
            }
        }

        await CollectAsync(files, zip, "zip");
        Assert.Equal("fog/undionly.kkpxe", await File.ReadAllTextAsync(Path.Combine(_folder, "zip", "undionly.kkpxe")));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_folder, "zip"), "*", SearchOption.AllDirectories).Length);

        var error = await Assert.ThrowsAsync<FileNotFoundException>(() => CollectAsync([new("i386-efi/ipxe.efi")], zip, "manque"));
        Assert.Contains("i386-efi/ipxe.efi", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Published_archives_are_checked_against_their_hash()
    {
        var pages = new Dictionary<string, byte[]>();
        foreach (var (address, name) in IpxePrograms.Published.Zip(["undionly.kkpxe", "secureboot/snponly-shimx64.efi"]))
        {
            pages[address] = TarGz("./" + name);
            pages[address + ".sha256"] = Encoding.ASCII.GetBytes(Convert.ToHexStringLower(SHA256.HashData(pages[address])) + "  archive.tar.gz\n");
        }

        IpxeFile[] files = [new("undionly.kkpxe"), new("secureboot/snponly-shimx64.efi")];
        await CollectAsync(files, null, "fog", pages);
        Assert.Equal("./undionly.kkpxe", await File.ReadAllTextAsync(Path.Combine(_folder, "fog", "undionly.kkpxe")));

        pages[IpxePrograms.Published[0]][^1] ^= 1;
        await Assert.ThrowsAnyAsync<Exception>(() => CollectAsync(files, null, "faux", pages));
        Assert.False(File.Exists(Path.Combine(_folder, "faux", "undionly.kkpxe")));
    }

    private static byte[] TarGz(string name)
    {
        var content = new MemoryStream();
        using (var gzip = new GZipStream(content, CompressionLevel.Fastest))
        using (var tar = new TarWriter(gzip))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.ASCII.GetBytes(name)) });
        }

        return content.ToArray();
    }

    private async Task CollectAsync(IReadOnlyList<IpxeFile> files, string? source, string folder, Dictionary<string, byte[]>? pages = null)
    {
        using var client = new HttpClient(new PagesHandler(pages ?? []));
        var action = new CollectIpxeProgramsAction(files, source, Path.Combine(_folder, folder)) { Work = Path.Combine(_folder, "travail") };
        await action.RunAsync(new Context(new FileDownloader(client, new FileDownloaderOptions { RetryDelays = [] })), CancellationToken.None);
    }

    private sealed class PagesHandler(Dictionary<string, byte[]> pages) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(
            pages.TryGetValue(request.RequestUri!.AbsoluteUri, out var content)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content), RequestMessage = request }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
    }

    private sealed class Context(FileDownloader downloader) : IHostedActionContext
    {
        public IProcessRunner Processes => throw new NotSupportedException();

        public IFileSystem Files => throw new NotSupportedException();

        public IToolLocator Tools => throw new NotSupportedException();

        public T? GetService<T>()
            where T : class => downloader as T;

        public void Report(string message)
        {
        }

        public void ReportProgress(double percent)
        {
        }

        public void Warn(string message)
        {
        }
    }

    private static Preset Preset(Action<Preset>? change = null) => Deploy.Preset(p =>
    {
        p.Name = "Labo";
        p.Deployment.Pxe.Enabled = true;
        p.Deployment.Pxe.DhcpServers = DhcpServerKinds.Wds;
        p.Deployment.Pxe.ServerAddress = "192.168.1.10";
        change?.Invoke(p);
    });

    private static void Linux(Preset preset)
    {
        preset.System = PresetSystem.Linux;
        preset.Deployment.Pxe.Linux.Enabled = true;
    }

    private static string Autoexec(Action<PxeWdsOptions> change) => Autoexec(PxeSettings.FromPreset(Preset(p => change(p.Deployment.Pxe.Wds)))!);

    private static string Autoexec(PxeSettings settings) =>
        PxePlanner.Files(settings, DhcpServerKinds.Wds).Single(f => f.Name == DeploymentLayout.PxeAutoexecFileName).Content;

    /// <summary>Lance le script généré sur <c>tests/EndToEnd/linux/wds/Serveur-Simule.ps1</c>.</summary>
    private List<string> RunServer(string slash, bool withIis, string architectures, string body)
    {
        var pxe = Path.Combine(_folder, "PXE");
        foreach (var file in new[] { "ipxe/undionly.kkpxe", "ipxe/i386-efi/snponly.efi", "ipxe/secureboot/snponly-shimx64.efi", "ipxe/secureboot/snponly.efi", "ipxe/secureboot/mmx64.efi", "ipxe/secureboot/arm64-efi/snponly-shimaa64.efi", "ipxe/secureboot/arm64-efi/snponly.efi", "Labo/casper/vmlinuz-6.8.0-31-generic" })
        {
            var path = Path.Combine([pxe, .. file.Split('/')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file);
        }

        var settings = PxeSettings.FromPreset(Preset(p =>
        {
            Linux(p);
            p.Deployment.Pxe.UefiX86BootFile = "i386-efi/snponly.efi";
            p.Deployment.Pxe.Wds.Iis = true;
        }))!;
        foreach (var file in PxePlanner.Files(settings, DhcpServerKinds.Wds))
        {
            File.WriteAllText(Path.Combine(pxe, file.Name), file.Content, new UTF8Encoding(file.Name.EndsWith(".ps1", StringComparison.Ordinal)));
        }

        var fake = Path.Combine(PresetTestFiles.Root, "tests", "EndToEnd", "linux", "wds", "Serveur-Simule.ps1");
        var result = PwshRunner.Run($$"""
            $ErrorActionPreference = 'Stop'
            . '{{fake}}' -State '{{Path.Combine(_folder, "etat.json")}}' -Root '{{Path.Combine(_folder, "serveur")}}' -Slash {{slash}} -Architectures {{string.Join(',', architectures.Split(' '))}} -WithIis:{{(withIis ? "$true" : "$false")}}
            $server = '{{Path.Combine(pxe, "Set-NtlikeWdsBoot.ps1")}}'
            function Install { & $server @args 3>$null 6>$null }
            {{body}}
            """);
        Assert.True(result.Succeeded, result.Output);
        return [.. result.Output.Split('\n', StringSplitOptions.TrimEntries)];
    }
}
