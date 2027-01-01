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
            ["undionly.kkpxe", "secureboot/snponly-shimx64.efi", "secureboot/snponly.efi", "secureboot/mmx64.efi", "secureboot/arm64-efi/snponly-shimaa64.efi", "secureboot/arm64-efi/snponly.efi", "secureboot/arm64-efi/mmaa64.efi", "wimboot", "wimboot.arm64"],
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

    /// <summary>En BIOS, le premier programme de WDS, gardé à part, reprend le poste ; en UEFI, le script écrit par le serveur démarre ses images.</summary>
    [Theory]
    [InlineData(10, "goto menu")]
    [InlineData(null, "exit")]
    public void Windows_entry_depends_on_the_computer(int? seconds, string end)
    {
        var text = Autoexec(o => (o.MenuSeconds, o.DefaultEntry) = (seconds, PxeWdsEntry.Windows));

        Assert.Contains(
            $$"""
            :windows
            iseq ${platform} pcbios && goto bios ||
            chain tftp://${ntl-wds}/Boot/NTLike/windows.ipxe || goto failed
            {{end}}
            :bios
            set netX/next-server ${ntl-wds}
            set netX/filename boot\x86\wdsnbp.com
            isset ${proxydhcp/next-server} && set proxydhcp/filename boot\x86\wdsnbp.com ||
            isset ${pxebs/next-server} && set pxebs/filename boot\x86\wdsnbp.com ||
            chain tftp://${ntl-wds}/Boot\NTLike\wds\x86\wdsnbp.com || goto failed
            exit
            :disk

            """.ReplaceLineEndings("\n"),
            text,
            StringComparison.Ordinal);
    }

    /// <summary>Installe deux fois puis retire : rien ne change au second passage, et tout revient comme avant. Le registre de WDS n'est jamais touché, filtre excepté.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Server_script_can_be_run_again_and_undone(bool withIis)
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer(withIis, """
            Set-Content (Join-Path $remote 'default.ipxe') 'ancien'
            Set-FakeFile (Join-Path $remote 'Boot/x64/mmx64.efi') 'ipxe/secureboot/mmx64.efi'
            Add-FakeImage -File 'winpe.wim'
            $before = Get-FakeServer
            Install
            $first = Get-FakeServer
            Install
            'SAME|' + ($first -eq (Get-FakeServer))
            Compare-Object ($first -split "`n") ((Get-FakeServer) -split "`n") | Out-String -Width 300
            foreach ($path in 'x86/wdsnbp.com', 'x86/wdsmgfw.efi', 'x64/wdsmgfw.efi', 'x64/ipxe.efi', 'x64/mmx64.efi', 'arm64/wdsmgfw.efi', 'arm64/ipxe.efi', 'arm64/mmaa64.efi', 'NTLike/wds/x86/wdsnbp.com', 'NTLike/wimboot', 'NTLike/wimboot.i386') { 'FILE|' + $path + '|' + (Read-Remote ('Boot/' + $path)) }
            'ROOT|' + ((Get-ChildItem -File $remote | Sort-Object Name).Name -join ',')
            'REGISTRY|' + (@($global:Calls -like 'registre*' | Select-Object -Unique) -join ',')
            'FILTER|' + ((Get-ItemProperty -LiteralPath ($wds + '\WDSTFTP')).ReadFilter -join ' ')
            'IIS|' + [System.IO.File]::ReadAllText([Microsoft.Web.Administration.ServerManager]::File)
            Install -Remove
            'BACK|' + ($before -eq (Get-FakeServer))
            Compare-Object ($before -split "`n") ((Get-FakeServer) -split "`n") | Out-String -Width 300
            """);

        Assert.True(result.Contains("SAME|True") && result.Contains("BACK|True"), string.Join('\n', result));
        Assert.Equal(
            [
                "FILE|x86/wdsnbp.com|ipxe/undionly.kkpxe",
                "FILE|x86/wdsmgfw.efi|ipxe/i386-efi/snponly.efi",
                "FILE|x64/wdsmgfw.efi|ipxe/secureboot/snponly-shimx64.efi",
                "FILE|x64/ipxe.efi|ipxe/secureboot/snponly.efi",
                "FILE|x64/mmx64.efi|ipxe/secureboot/mmx64.efi",
                "FILE|arm64/wdsmgfw.efi|ipxe/secureboot/arm64-efi/snponly-shimaa64.efi",
                "FILE|arm64/ipxe.efi|ipxe/secureboot/arm64-efi/snponly.efi",
                "FILE|arm64/mmaa64.efi|(absent)",
                "FILE|NTLike/wds/x86/wdsnbp.com|Windows x86 wdsnbp.com",
                "FILE|NTLike/wimboot|ipxe/wimboot",
                "FILE|NTLike/wimboot.i386|ipxe/wimboot.i386",
            ],
            result.Where(l => l.StartsWith("FILE|", StringComparison.Ordinal)));
        Assert.Contains("ROOT|autoexec.ipxe,default.ipxe", result);
        Assert.Contains("REGISTRY|registre ReadFilter", result);
        Assert.Contains(@"FILTER|\boot\* \tmp\* boot\* tmp\* boot/* /boot/* autoexec.ipxe \autoexec.ipxe /autoexec.ipxe default.ipxe \default.ipxe /default.ipxe", result);
        var iis = result.Single(l => l.StartsWith("IIS|", StringComparison.Ordinal));
        Assert.Contains("\"/ntlike/Labo\"", iis, StringComparison.Ordinal);
        Assert.Contains("\"/ntlike-wds\"", iis, StringComparison.Ordinal);
        Assert.Contains("\".squashfs\"", iis, StringComparison.Ordinal);
        Assert.Contains("\".0-31-generic\"", iis, StringComparison.Ordinal);
        Assert.Contains("\".wim\"", iis, StringComparison.Ordinal);
        Assert.Contains("allowDoubleEscaping=True", iis, StringComparison.Ordinal);
    }

    /// <summary>Les postes UEFI choisissent parmi les images activées de WDS, lues par IIS puis par TFTP ; ce qui manque à une image vient du serveur.</summary>
    [Fact]
    public void Images_of_wds_are_offered_to_uefi_computers()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer(withIis: true, """
            Add-FakeImage -File 'winpe.wim' -Name 'Réseau & WinPE' -Order 2
            Add-FakeImage -File 'boot 1.wim' -Name 'Installation' -Order 1 -Index 2 -Content '\sources\setup.exe', '\Windows\Boot\EFI\bootmgfw.efi'
            Add-FakeImage -File 'ancienne.wim' -Name 'Ancienne' -Disabled
            Install
            (Read-Remote 'Boot/NTLike/windows.ipxe') -split "`n" | ForEach-Object { 'LINE|' + $_ }
            'READ|' + (@($global:Calls -like 'dism *' | ForEach-Object { ($_ -split '[\\/]Images[\\/]')[1] }) -join ',')
            'BCD|' + (Read-Remote 'Boot/NTLike/BCD')
            $ini = @(Get-ChildItem (Join-Path $remote 'Boot/NTLike') -Filter 'winpeshl-*.ini')[0]
            'INI|' + ([System.IO.File]::ReadAllText($ini.FullName) -replace "`r`n", '~') + '|' + ($ini.BaseName -replace '^winpeshl-')
            & $server -Iis:$false 3>$null 6>$null
            'TFTP|' + (@((Read-Remote 'Boot/NTLike/windows.ipxe') -split "`n" -like '*winpe.wim*') -join '~')
            'FOLDERS|' + [System.IO.File]::ReadAllText([Microsoft.Web.Administration.ServerManager]::File).Contains('ntlike-wds')
            """);

        Assert.Equal(
            """
            #!ipxe
            imgfree
            iseq ${buildarch} i386 && goto x86 ||
            iseq ${buildarch} x86_64 && goto x64 ||
            iseq ${buildarch} arm64 && goto arm64 ||
            goto none
            :x86
            goto none
            :x64
            menu Windows (WDS)
            item x64-0 Installation
            item x64-1 Reseau WinPE
            choose --default x64-0 --timeout 30000 ntl-image || exit
            goto ${ntl-image}
            :x64-0
            kernel --name wimboot tftp://${ntl-wds}/Boot/NTLike/wimboot || goto failed
            initrd --name BCD tftp://${ntl-wds}/Boot/NTLike/BCD BCD || goto failed
            initrd --name boot.sdi tftp://${ntl-wds}/Boot/NTLike/boot.sdi boot.sdi || goto failed
            initrd --name winpeshl.ini tftp://${ntl-wds}/Boot/NTLike/winpeshl-${ntl-wds}.ini winpeshl.ini || goto failed
            initrd --name boot.wim http://192.168.1.10/ntlike-wds/x64/Images/boot%201.wim boot.wim || initrd --name boot.wim tftp://${ntl-wds}/Boot/x64/Images/boot%201.wim boot.wim || goto failed
            boot || goto failed
            :x64-1
            kernel --name wimboot tftp://${ntl-wds}/Boot/NTLike/wimboot || goto failed
            initrd --name boot.wim http://192.168.1.10/ntlike-wds/x64/Images/winpe.wim boot.wim || initrd --name boot.wim tftp://${ntl-wds}/Boot/x64/Images/winpe.wim boot.wim || goto failed
            boot || goto failed
            :arm64
            goto none
            :none
            echo Aucune image de demarrage dans WDS
            prompt --timeout 10000 ||
            exit
            :failed
            imgfree
            exit 1

            """.ReplaceLineEndings("\n").Split('\n'),
            result.Where(l => l.StartsWith("LINE|", StringComparison.Ordinal)).Select(l => l["LINE|".Length..]));

        // Chaque image n'est lue qu'une fois, à l'index que nomme son en-tête.
        Assert.Contains("READ|boot 1.wim /Index:2,winpe.wim /Index:1", result);
        Assert.Contains("BCD|Windows BCD", result);
        var ini = result.Single(l => l.StartsWith("INI|", StringComparison.Ordinal)).Split('|');
        Assert.Equal($"[LaunchApps]~%SYSTEMDRIVE%\\sources\\setup.exe, \"/wds /wdsdiscover /wdsserver:{ini[2]}\"~", ini[1]);
        Assert.Contains("TFTP|initrd --name boot.wim tftp://${ntl-wds}/Boot/x64/Images/winpe.wim boot.wim || goto failed", result);
        Assert.Contains("FOLDERS|False", result);
    }

    /// <summary>L'image par défaut de WDS, celle des postes UEFI d'abord, est la première du menu et part sans touche.</summary>
    [Theory]
    [InlineData("", "", "ancienne.wim nouvelle.wim winpe.wim")]
    [InlineData(@"Boot\x64\Images\winpe.wim", "", "winpe.wim ancienne.wim nouvelle.wim")]
    [InlineData(@"Boot\x64\Images\winpe.wim", @"\boot\X64\images\Nouvelle.wim", "nouvelle.wim ancienne.wim winpe.wim")]
    [InlineData(@"Boot\x86\Images\winpe.wim", "", "ancienne.wim nouvelle.wim winpe.wim")]
    public void Default_image_of_wds_comes_first(string bios, string uefi, string expected)
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer(withIis: false, $$"""
            foreach ($name in 'ancienne', 'nouvelle', 'winpe') { Add-FakeImage -File ($name + '.wim') -Name $name }
            $images = $wds + '\WDSPXE\Providers\BINLSVC\BootImages\'
            $global:Fake.Registry[$images + 'x64'].BootImagePath = '{{bios}}'
            $global:Fake.Registry[$images + 'x64uefi'].BootImagePath = '{{uefi}}'
            Install
            'ORDER|' + (@([regex]::Matches((Read-Remote 'Boot/NTLike/windows.ipxe'), '(?m)^item \S+ (\S+)$') | ForEach-Object { $_.Groups[1].Value + '.wim' }) -join ' ')
            """);

        Assert.Contains("ORDER|" + expected, result);
    }

    /// <summary>La première image de démarrage apporte le programme UEFI de Windows : la tâche planifiée remet iPXE et offre l'image, sans redémarrer WDS.</summary>
    [Fact]
    public void Image_added_later_is_followed_by_the_task()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer(withIis: true, """
            & $server 3>&1 6>$null | ForEach-Object { 'WARN|' + $_ }
            $task = [xml]$global:Fake.Tasks['NTLike-WDS']
            'TASK|' + $task.Task.Principals.Principal.UserId + '|' + $task.Task.Actions.Exec.Arguments.Replace($env:ProgramFiles, '').Replace('/', '\')
            'EVENT|' + $task.Task.Triggers.EventTrigger.Subscription
            'NONE|' + ((Read-Remote 'Boot/NTLike/windows.ipxe') -like '*:x64?goto none*')
            Add-FakeImage -File 'winpe.wim'
            'WDS|' + (Read-Remote 'Boot/x64/wdsmgfw.efi')
            $global:Calls.Clear()
            Refresh
            'IPXE|' + (Read-Remote 'Boot/x64/wdsmgfw.efi')
            'IMAGE|' + ((Read-Remote 'Boot/NTLike/windows.ipxe') -like '*winpe.wim*')
            'QUIET|' + @($global:Calls -like '*WDSServer').Count
            'JOURNAL|' + @(Get-Content (Join-Path $own 'journal.txt')).Count
            Remove-Item (Join-Path $own 'journal.txt')
            $global:FakeListing = $false
            Refresh
            'SAME|' + ((Read-Remote 'Boot/NTLike/windows.ipxe') -like '*winpe.wim*')
            Install -Remove
            'BACK|' + (Read-Remote 'Boot/x64/wdsmgfw.efi') + '|' + (Read-Remote 'Boot/x64/ipxe.efi') + '|' + $global:Fake.Tasks.Count
            Refresh
            'GONE|' + (Test-Path (Join-Path $env:ProgramFiles 'NTLike'))
            """);

        Assert.Contains(@"TASK|S-1-5-18|-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""\NTLike\WDS\Set-NtlikeWdsBoot.ps1"" -Refresh", result);
        Assert.Contains("EVENT|<QueryList><Query Id=\"0\" Path=\"Application\"><Select Path=\"Application\">*[System[Provider[@Name='BINLSVC'] and EventID=1305]]</Select></Query></QueryList>", result);
        Assert.DoesNotContain(result, l => l.StartsWith("WARN|", StringComparison.Ordinal));
        Assert.Contains("NONE|True", result);
        Assert.Contains("WDS|Windows x64 wdsmgfw.efi", result);
        Assert.Contains("IPXE|ipxe/secureboot/snponly-shimx64.efi", result);
        Assert.Contains("IMAGE|True", result);
        Assert.Contains("QUIET|0", result);
        Assert.Contains("JOURNAL|1", result);
        Assert.Contains("SAME|True", result);
        Assert.Contains("BACK|Windows x64 wdsmgfw.efi|(absent)|0", result);
        Assert.Contains("GONE|False", result);
    }

    /// <summary>La tâche ne remplace que les programmes de Windows ; ce qu'un administrateur a changé depuis reste, et rien de ce qui était là ne se perd.</summary>
    [Fact]
    public void What_an_administrator_changed_since_is_kept()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer(withIis: true, """
            Set-FakeFile (Join-Path $remote 'default.ipxe') 'ancien'
            Install
            Set-FakeFile (Join-Path $remote 'Boot/x86/wdsnbp.com') 'autre programme'
            Set-FakeFile (Join-Path $remote 'default.ipxe') 'mon menu'
            Refresh
            'TASK|' + (Read-Remote 'Boot/x86/wdsnbp.com') + '|' + (Read-Remote 'default.ipxe')
            'JOURNAL|' + @(@(Get-Content (Join-Path $own 'journal.txt')) -like 'Changé depuis, gardé : *').Count
            Set-FakeFile (Join-Path $remote 'Boot/x86/wdsnbp.com') 'WDSNBP started using DHCP Referral'
            Refresh
            'WINDOWS|' + (Read-Remote 'Boot/x86/wdsnbp.com')
            'AGAIN|' + @(& $server 3>&1 6>$null | Where-Object { $_ -like 'Changé depuis, remplacé : *default.ipxe.old' }).Count
            'COPY|' + (Read-Remote 'default.ipxe.old') + '|' + ((Read-Remote 'default.ipxe') -eq (Read-Remote 'autoexec.ipxe'))
            Remove-Item (Join-Path $remote 'default.ipxe.old')
            Set-FakeFile (Join-Path $remote 'default.ipxe') 'mon menu'
            Set-FakeFile (Join-Path $remote 'Boot/x86/wdsnbp.com') 'autre programme'
            'WARN|' + @(& $server -Remove 3>&1 6>$null | Where-Object { $_ -like 'Changé depuis, gardé : *' }).Count
            'KEPT|' + (Read-Remote 'Boot/x86/wdsnbp.com') + '|' + (Read-Remote 'default.ipxe') + '|' + (Read-Remote 'default.ipxe.old') + '|' + (Read-Remote 'Boot/x86/wdsnbp.com.old')
            """);

        Assert.Equal(
            ["TASK|autre programme|mon menu", "JOURNAL|2", "WINDOWS|ipxe/undionly.kkpxe", "AGAIN|1", "COPY|mon menu|True", "WARN|2", "KEPT|autre programme|mon menu|ancien|(absent)"],
            result.Where(l => l.Contains('|', StringComparison.Ordinal)));
    }

    /// <summary>La première version du script changeait les programmes choisis dans WDS, et gardait son état sous ProgramData.</summary>
    [Theory]
    [InlineData("S-1-5-32-544", true)]
    [InlineData("S-1-5-21-1-2-3-1001", false)]
    public void First_version_is_undone_when_an_administrator_wrote_it(string owner, bool converted)
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer(withIis: false, $$"""
            Set-FakeFile (Join-Path $remote 'default.ipxe') 'ancien'
            $before = Get-FakeServer
            $programs = $wds + '\WDSPXE\Providers\BINLSVC\BootPrograms\'
            $global:Fake.Registry[$programs + 'x86'] = @{ Default = 'Boot/NTLike/undionly.kkpxe'; N12 = 'Boot\NTLike\undionly.kkpxe' }
            $global:Fake.Registry[$programs + 'x64uefi'] = @{ Default = 'Boot/NTLike/secureboot/snponly-shimx64.efi'; N12 = 'Boot/NTLike/secureboot/snponly-shimx64.efi' }
            $global:Fake.Registry[$programs + 'x86uefi'] = @{ Default = 'Boot\x86\bootmgfw.efi'; N12 = 'Boot\x86\bootmgfw.efi' }
            $global:Fake.Registry[$wds + '\WDSTFTP'].ReadFilter += 'boot/*', '/boot/*'
            $null = Install-WindowsFeature -Name 'Web-Static-Content', 'Web-Filtering'
            Start-Service 'WAS'
            Start-Service 'W3SVC'
            $manager = New-Object Microsoft.Web.Administration.ServerManager
            $null = $manager.Sites['Default Web Site'].Applications['/'].VirtualDirectories.Add('/ntlike/Ancien', $remote)
            $manager.CommitChanges()
            $data = Join-Path $env:ProgramData 'NTLike'
            Set-FakeFile (Join-Path $data 'wds-boot/0123') 'ancien'
            Set-FakeFile (Join-Path $remote 'default.ipxe') 'ancien iPXE'
            Set-FakeFile (Join-Path $remote 'Boot/NTLike/undionly.kkpxe') 'ancien iPXE'
            $first = @{
                Boot = @(
                    @{ Architecture = 'x86'; Existed = $true; Default = 'boot\x86\pxeboot.com'; N12 = $null; Program = 'Boot/NTLike/undionly.kkpxe' }
                    @{ Architecture = 'x64uefi'; Existed = $false; Default = $null; N12 = $null; Program = 'Boot\NTLike\secureboot\snponly-shimx64.efi' })
                Created = @('x86uefi')
                Files = @(
                    @{ Path = (Join-Path $remote 'default.ipxe'); Backup = (Join-Path $data 'wds-boot/0123') }
                    @{ Path = (Join-Path $remote 'Boot/NTLike'); Backup = $null })
                Filter = @{ Existed = $true; Added = @('boot/*', '/boot/*') }
                Iis = @{ Features = @('Web-Server', 'Web-WebServer', 'Web-Common-Http', 'Web-Static-Content', 'Web-Filtering'); HadInetpub = $false; Services = @('WAS', 'W3SVC'); Url = 'http://localhost/ntlike/Ancien'
                    Folder = $remote; Site = 'Default Web Site'; NewSite = $false; WasStopped = $false; Path = '/ntlike/Ancien'; Location = 'Default Web Site/ntlike/Ancien'; Grants = @(); Firewall = $null }
            }
            Set-FakeFile (Join-Path $data 'wds-boot.json') (ConvertTo-Json $first -Depth 6)
            Save-FakeServer
            $global:FakeOwner = '{{owner}}'
            'IGNORED|' + @(& $server 3>&1 6>$null | Where-Object { $_ -like 'Ignoré, *' }).Count
            'PROGRAMS|' + (@($global:Fake.Registry.Keys -like ($programs + '*') | Sort-Object | ForEach-Object { ($_ -split '\\')[-1] + '=' + $global:Fake.Registry[$_].Default + ',' + $global:Fake.Registry[$_].N12 }) -join ' ')
            'STATE|' + (Test-Path $data) + '|' + (Read-Remote 'Boot/NTLike/undionly.kkpxe')
            'IIS|' + [System.IO.File]::ReadAllText([Microsoft.Web.Administration.ServerManager]::File).Contains('Ancien')
            Install -Remove
            'BACK|' + ($before -eq (Get-FakeServer))
            Compare-Object ($before -split "`n") ((Get-FakeServer) -split "`n") | Out-String -Width 300
            """);

        Assert.Equal(converted, result.Contains(@"PROGRAMS|arm=boot\arm\bootmgfw.efi,boot\arm\bootmgfw.efi arm64=boot\arm64\bootmgfw.efi,boot\arm64\bootmgfw.efi x64=boot\x64\pxeboot.com,boot\x64\pxeboot.n12 x86=boot\x86\pxeboot.com,boot\x86\pxeboot.n12"));
        Assert.Contains(converted ? "IGNORED|0" : "IGNORED|1", result);
        Assert.Equal(converted, result.Contains("STATE|False|(absent)"));
        Assert.Equal(converted, result.Contains("IIS|False"));
        Assert.True(result.Contains("BACK|" + converted), string.Join('\n', result));
    }

    /// <summary>Ce que l'administrateur a changé entre-temps est gardé, et le site d'un autre port est créé puis retiré.</summary>
    [Fact]
    public void Later_choices_of_the_administrator_are_kept()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer(withIis: true, """
            Install -WebUrl 'http://192.168.1.10:8080/labo'
            $iis = [System.IO.File]::ReadAllText([Microsoft.Web.Administration.ServerManager]::File)
            'SITE|' + $iis.Contains('*:8080:') + '|' + $iis.Contains('"/ntlike-wds"') + '|' + $global:Fake.Firewall
            New-ItemProperty -LiteralPath ($wds + '\WDSTFTP') -Name ReadFilter -PropertyType MultiString -Value ([string[]](@((Get-ItemProperty -LiteralPath ($wds + '\WDSTFTP')).ReadFilter) + 'outils\*'))
            Install -Remove
            'FILTER|' + ((Get-ItemProperty -LiteralPath ($wds + '\WDSTFTP')).ReadFilter -join ' ')
            'GONE|' + [System.IO.File]::ReadAllText([Microsoft.Web.Administration.ServerManager]::File).Contains('8080') + '|' + @($global:Fake.Firewall).Count
            """);

        Assert.Contains("SITE|True|True|NTLike-Web-8080 8080", result);
        Assert.Contains(@"FILTER|\boot\* \tmp\* boot\* tmp\* outils\*", result);
        Assert.Contains("GONE|False|0", result);
    }

    /// <summary>Un passage coupé et un dossier du même nom ne perdent aucun fichier d'origine.</summary>
    [Fact]
    public void Original_files_survive_an_interrupted_run()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer(withIis: true, """
            Set-Content (Join-Path $remote 'default.ipxe') 'ancien'
            Set-FakeFile (Join-Path $remote 'Boot/NTLike/a/b.txt') 'à moi'
            Add-FakeImage -File 'winpe.wim'
            $before = Get-FakeServer
            $loader = Join-Path $remote 'Boot/x64/wdsmgfw.efi'
            $global:FakeLocked = @($loader)
            $global:FakeStop = 'refus'
            'ERROR|' + $(try { Install; '' } catch { [string]$_ })
            'FIRST|' + (Read-Remote 'Boot/x64/wdsmgfw.efi') + '|' + (Read-Remote 'Boot/x86/wdsnbp.com')
            $global:FakeLocked = @()
            $global:FakeStop = $null
            Install
            'SECOND|' + (Read-Remote 'Boot/x64/wdsmgfw.efi')
            Install -Remove
            'BACK|' + ($before -eq (Get-FakeServer))
            Compare-Object ($before -split "`n") ((Get-FakeServer) -split "`n") | Out-String -Width 300
            """);

        Assert.Contains("ERROR|refus", result);
        Assert.Contains("FIRST|Windows x64 wdsmgfw.efi|ipxe/undionly.kkpxe", result);
        Assert.Contains("SECOND|ipxe/secureboot/snponly-shimx64.efi", result);
        Assert.True(result.Contains("BACK|True"), string.Join('\n', result));
    }

    /// <summary>WDS est arrêté pour remplacer un fichier qu'il tient ouvert, et repart toujours, même si la suite échoue.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void File_held_by_wds_is_replaced(bool fails)
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer(withIis: true, $$"""
            $global:FakeLocked = @(Join-Path $remote 'Boot/x86/wdsnbp.com')
            {{(fails ? "function New-ItemProperty { throw 'refus' }" : string.Empty)}}
            'ERROR|' + $(try { Install; '' } catch { [string]$_ })
            'FILE|' + (Read-Remote 'Boot/x86/wdsnbp.com')
            'WDS|' + $global:Fake.Services['WDSServer'] + '|' + (@($global:Calls -like '*WDSServer') -join ',')
            """);

        Assert.Contains(fails ? "ERROR|refus" : "ERROR|", result);
        Assert.Contains("FILE|ipxe/undionly.kkpxe", result);
        Assert.Contains("WDS|Running|arrêt WDSServer,démarrage WDSServer", result);
    }

    /// <summary>Sans tâche planifiée, ou sans wimboot, iPXE est quand même servi.</summary>
    [Fact]
    public void Missing_parts_are_only_announced()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer(withIis: true, """
            $before = Get-FakeServer
            $global:FakeTaskRefusal = 'service arrêté'
            Remove-Item (Join-Path (Split-Path $server -Parent) 'ipxe/wimboot')
            & $server 3>&1 6>$null | ForEach-Object { 'WARN|' + $_ }
            'FILE|' + (Read-Remote 'Boot/x64/wdsmgfw.efi')
            'MENU|' + ((Read-Remote 'Boot/NTLike/windows.ipxe') -like '*goto x64*') + '|' + ((Read-Remote 'Boot/NTLike/windows.ipxe') -like '*goto arm64*')
            Install -Remove
            'BACK|' + ($before -eq (Get-FakeServer))
            """);

        var warnings = result.Where(l => l.StartsWith("WARN|", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.StartsWith("WARN|wimboot absent de ", warnings[0], StringComparison.Ordinal);
        Assert.Contains("service arrêté", warnings[1], StringComparison.Ordinal);
        Assert.Contains("FILE|ipxe/secureboot/snponly-shimx64.efi", result);
        Assert.Contains("MENU|False|True", result);
        Assert.Contains("BACK|True", result);
    }

    /// <summary>Le chargeur signé d'une distribution garde les noms de sa suite, aussi cherchée à la racine.</summary>
    [Fact]
    public void Loader_of_a_distribution_keeps_its_names()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer(
            withIis: true,
            """
            $before = Get-FakeServer
            Install
            foreach ($path in 'Boot/x64/wdsmgfw.efi', 'Boot/x64/grubx64.efi', 'grubx64.efi', 'Boot/x64/ipxe.efi') { 'FILE|' + (Read-Remote $path) }
            'FILTER|' + (@((Get-ItemProperty -LiteralPath ($wds + '\WDSTFTP')).ReadFilter -like '*grub*') -join ' ')
            Install -Remove
            'BACK|' + ($before -eq (Get-FakeServer))
            """,
            p => p.Deployment.Pxe.UefiX64BootFile = "shimx64.efi");

        Assert.Equal(["FILE|ipxe/shimx64.efi", "FILE|ipxe/grubx64.efi", "FILE|ipxe/grubx64.efi", "FILE|(absent)"], result.Where(l => l.StartsWith("FILE|", StringComparison.Ordinal)));
        Assert.Contains(@"FILTER|grubx64.efi \grubx64.efi /grubx64.efi", result);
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

        var result = RunServer(withIis: false, """
            Set-Content (Join-Path $remote 'default.ipxe') 'ancien'
            Install
            foreach ($key in @($global:Fake.Registry.Keys)) { $global:Fake.Registry.Remove($key) }
            $global:Fake.Services.Remove('WDSServer')
            Remove-Item -LiteralPath $remote -Recurse -Force
            Save-FakeServer
            Refresh
            Install -Remove
            'IIS|' + ($global:Fake.Features -contains 'Web-Static-Content') + '|' + @($global:Fake.Grants | Where-Object { Test-Path ($_ -split '\|')[0] }).Count
            'DATA|' + (Test-Path (Join-Path $env:ProgramFiles 'NTLike')) + '|' + $global:Fake.Tasks.Count
            """);

        Assert.Contains("IIS|False|0", result);
        Assert.Contains("DATA|False|0", result);
    }

    [Fact]
    public void Web_address_is_read_back_and_a_missing_library_is_installed()
    {
        if (!PwshRunner.IsAvailable)
        {
            return;
        }

        var result = RunServer(withIis: false, """
            Add-FakeImage -File 'winpe.wim'
            $global:FakeLibrary = $false
            Install
            'TOOLS|' + ($global:Fake.Features -contains 'Web-Scripting-Tools')
            $global:Calls -like 'web *' | ForEach-Object { 'READ|' + $_ }
            $iis = [System.IO.File]::ReadAllText([Microsoft.Web.Administration.ServerManager]::File)
            'OPEN|' + $iis.Contains('hiddenSegments=clear') + '|' + $iis.Contains('fileExtensions=clear')
            $global:FakeWeb = 'refus 404'
            & $server 3>&1 6>$null | ForEach-Object { 'WARN|' + $_ }
            Install -Remove
            'GONE|' + ($global:Fake.Features -join ' ')
            """);

        Assert.Contains("TOOLS|True", result);
        Assert.Equal(["READ|web http://192.168.1.10/ntlike/Labo/casper/vmlinuz-6.8.0-31-generic", "READ|web http://192.168.1.10/ntlike-wds/x64/Images/winpe.wim"], result.Where(l => l.StartsWith("READ|", StringComparison.Ordinal)));
        Assert.Contains("OPEN|True|True", result);
        Assert.Equal(
            ["WARN|http://192.168.1.10/ntlike/Labo/casper/vmlinuz-6.8.0-31-generic : refus 404", "WARN|http://192.168.1.10/ntlike-wds/x64/Images/winpe.wim : refus 404"],
            result.Where(l => l.StartsWith("WARN|", StringComparison.Ordinal)));
        Assert.Contains("GONE|WDS WDS-Deployment", result);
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
        foreach (var (address, name) in IpxePrograms.Archives.Zip(["undionly.kkpxe", "secureboot/snponly-shimx64.efi"]))
        {
            pages[address] = TarGz("./" + name);
            pages[address + ".sha256"] = Encoding.ASCII.GetBytes(Convert.ToHexStringLower(SHA256.HashData(pages[address])) + "  archive.tar.gz\n");
        }

        IpxeFile[] files = [new("undionly.kkpxe"), new("secureboot/snponly-shimx64.efi")];
        await CollectAsync(files, null, "fog", pages);
        Assert.Equal("./undionly.kkpxe", await File.ReadAllTextAsync(Path.Combine(_folder, "fog", "undionly.kkpxe")));

        pages[IpxePrograms.Archives[0]][^1] ^= 1;
        await Assert.ThrowsAnyAsync<Exception>(() => CollectAsync(files, null, "faux", pages));
        Assert.False(File.Exists(Path.Combine(_folder, "faux", "undionly.kkpxe")));
    }

    /// <summary>wimboot vient de la même origine que les autres programmes, sinon de son éditeur, avec son empreinte ; sans lui, le reste est écrit.</summary>
    [Fact]
    public async Task Missing_wimboot_comes_from_its_publisher()
    {
        var source = Path.Combine(_folder, "source");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "undionly.kkpxe"), "bios");
        var published = Encoding.ASCII.GetBytes("publié");
        IpxeFile[] files =
        [
            new("undionly.kkpxe"),
            new("wimboot", IsOptional: true) { Address = "https://exemple.test/v1/wimboot", Sha256 = Convert.ToHexStringLower(SHA256.HashData(published)) },
        ];
        var pages = new Dictionary<string, byte[]> { [files[1].Address!] = published };

        Assert.Empty(await CollectAsync(files, source, "éditeur", pages));
        Assert.Equal(published, await File.ReadAllBytesAsync(Path.Combine(_folder, "éditeur", "wimboot")));

        foreach (var (folder, answer) in new[] { ("faux", new Dictionary<string, byte[]> { [files[1].Address!] = [1, 2] }), ("absent", []) })
        {
            Assert.StartsWith("wimboot non téléchargé : ", Assert.Single(await CollectAsync(files, source, folder, answer)), StringComparison.Ordinal);
            Assert.Equal(["undionly.kkpxe"], Directory.GetFiles(Path.Combine(_folder, folder)).Select(f => Path.GetFileName(f)));
        }

        await File.WriteAllTextAsync(Path.Combine(source, "wimboot"), "du dossier");
        Assert.Empty(await CollectAsync(files, source, "dossier", pages));
        Assert.Equal("du dossier", await File.ReadAllTextAsync(Path.Combine(_folder, "dossier", "wimboot")));
    }

    /// <summary>Sans entrée « Windows », ou sans poste UEFI, wimboot ne sert à rien.</summary>
    [Theory]
    [InlineData(true, "secureboot/snponly-shimx64.efi", "wimboot wimboot.arm64")]
    [InlineData(true, "", "wimboot.arm64")]
    [InlineData(false, "secureboot/snponly-shimx64.efi", "")]
    public void Wimboot_is_taken_for_the_uefi_computers_that_need_it(bool entry, string x64, string expected)
    {
        var steps = PxePlanner.CreateArtifacts(Deploy.Global(Preset(p =>
        {
            p.Deployment.Pxe.UefiX64BootFile = x64;
            p.Deployment.Pxe.Wds.WindowsEntry = entry;
        }))).ToList();

        var files = Assert.IsType<CollectIpxeProgramsAction>(Assert.Single(steps[^1].Actions)).Files.Where(f => f.Address is not null).ToList();
        Assert.Equal(expected, string.Join(' ', files.Select(f => f.Path)));
        Assert.All(files, f => Assert.True(f.IsOptional && f.Sha256 is { Length: 64 } && f.Address!.StartsWith("https://github.com/ipxe/wimboot/releases/download/", StringComparison.Ordinal)));
        Assert.Contains($"$windows = {(entry ? "$true" : "$false")}", steps.OutputFile(@"PXE\Set-NtlikeWdsBoot.ps1").Content, StringComparison.Ordinal);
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

    /// <summary>Réunit les programmes dans un dossier, et rend les avertissements.</summary>
    private async Task<List<string>> CollectAsync(IReadOnlyList<IpxeFile> files, string? source, string folder, Dictionary<string, byte[]>? pages = null)
    {
        using var client = new HttpClient(new PagesHandler(pages ?? []));
        var action = new CollectIpxeProgramsAction(files, source, Path.Combine(_folder, folder)) { Work = Path.Combine(_folder, "travail") };
        var context = new Context(new FileDownloader(client, new FileDownloaderOptions { RetryDelays = [] }));
        await action.RunAsync(context, CancellationToken.None);
        return context.Warnings;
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
        public List<string> Warnings { get; } = [];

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

        public void Warn(string message) => Warnings.Add(message);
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

    /// <summary>
    /// Lance le script généré sur <c>tests/EndToEnd/linux/wds/Serveur-Simule.ps1</c>. <c>Install</c> le lance avec ses options, <c>Refresh</c> comme la tâche
    /// planifiée, <c>Read-Remote</c> rend un fichier de RemoteInstall ; <c>$own</c> est le dossier du script sur le serveur.
    /// </summary>
    private List<string> RunServer(bool withIis, string body, Action<Preset>? change = null)
    {
        var pxe = Path.Combine(_folder, "PXE");
        string[] files =
        [
            "ipxe/undionly.kkpxe", "ipxe/i386-efi/snponly.efi", "ipxe/secureboot/snponly-shimx64.efi", "ipxe/secureboot/snponly.efi", "ipxe/secureboot/mmx64.efi",
            "ipxe/secureboot/arm64-efi/snponly-shimaa64.efi", "ipxe/secureboot/arm64-efi/snponly.efi", "ipxe/shimx64.efi", "ipxe/grubx64.efi",
            "ipxe/wimboot", "ipxe/wimboot.i386", "ipxe/wimboot.arm64", "Labo/casper/vmlinuz-6.8.0-31-generic",
        ];
        foreach (var file in files)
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
            change?.Invoke(p);
        }))!;
        foreach (var file in PxePlanner.Files(settings, DhcpServerKinds.Wds))
        {
            File.WriteAllText(Path.Combine(pxe, file.Name), file.Content, new UTF8Encoding(file.Name.EndsWith(".ps1", StringComparison.Ordinal)));
        }

        var fake = Path.Combine(PresetTestFiles.Root, "tests", "EndToEnd", "linux", "wds", "Serveur-Simule.ps1");
        var result = PwshRunner.Run($$"""
            $ErrorActionPreference = 'Stop'
            . '{{fake}}' -State '{{Path.Combine(_folder, "etat.json")}}' -Root '{{Path.Combine(_folder, "serveur")}}' -WithIis:{{(withIis ? "$true" : "$false")}}
            $server = '{{Path.Combine(pxe, "Set-NtlikeWdsBoot.ps1")}}'
            $own = Join-Path $env:ProgramFiles 'NTLike/WDS'
            function Install { & $server @args 3>$null 6>$null }
            function Refresh {
                $copy = Join-Path $own 'Set-NtlikeWdsBoot.ps1'
                & $(if (Test-Path $copy) { $copy } else { $server }) -Refresh 3>$null 6>$null
            }
            function Read-Remote([string]$File) {
                $path = Join-Path $remote $File
                if (Test-Path $path) { [System.IO.File]::ReadAllText($path) } else { '(absent)' }
            }
            {{body}}
            """);
        Assert.True(result.Succeeded, result.Output);
        return [.. result.Output.Split('\n', StringSplitOptions.TrimEntries)];
    }
}
