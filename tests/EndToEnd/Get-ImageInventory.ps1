<#
.SYNOPSIS
  Relève le contenu d'une vraie image de Windows : support, applications, paquets, services, tâches, pilotes, dossiers et clés
  de registre dont dépendent les catalogues et les retraits de NTLike.
.DESCRIPTION
  Lecture seule. Chaque relevé est écrit dans le journal entre « ##DEBUT nom » et « ##FIN nom », champs séparés par « | ».
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Image,
    [Parameter(Mandatory)] [string] $WorkDirectory,
    [int] $Index = 1
)
. (Join-Path $PSScriptRoot 'Common.ps1')
$ErrorActionPreference = 'Continue'
$mount = Join-Path $WorkDirectory 'inventaire\image'
$scratch = Join-Path $WorkDirectory 'inventaire\temporaire'
New-Item -ItemType Directory -Force -Path $mount, $scratch | Out-Null
$dism = "$env:SystemRoot\System32\dism.exe"
$out = [Console]::Out

function Write-List([string] $Name, [scriptblock] $Body) {
    $out.WriteLine("##DEBUT $Name")
    try { & $Body | ForEach-Object { $out.WriteLine("$_") } }
    catch { $out.WriteLine("ERREUR|$($_.Exception.Message)") }
    $out.WriteLine("##FIN $Name")
    $out.Flush()
}
function Get-Relative([string] $Path, [string] $Root) { $Path.Substring($Root.TrimEnd('\').Length).TrimStart('\') }
function Get-Tree([string] $Path, [int] $Depth, [string] $Root = $mount) {
    foreach ($entry in Get-ChildItem -LiteralPath $Path -Force -ErrorAction SilentlyContinue) {
        $link = [bool]($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -and $entry.LinkType
        '{0}|{1}|{2}' -f $(if ($link) { 'L' } elseif ($entry.PSIsContainer) { 'D' } else { 'F' }), (Get-Relative $entry.FullName $Root), $(if ($entry.PSIsContainer) { '' } else { $entry.Length })
        if ($entry.PSIsContainer -and -not $link -and $Depth -gt 1) { Get-Tree $entry.FullName ($Depth - 1) $Root }
    }
}
function Get-Size([string] $Path) {
    $total = 0L
    foreach ($file in [IO.Directory]::EnumerateFiles($Path, '*', [IO.EnumerationOptions]@{ RecurseSubdirectories = $true; IgnoreInaccessible = $true; AttributesToSkip = 'ReparsePoint' })) { $total += ([IO.FileInfo]$file).Length }
    $total
}
function Open-Key([string] $Path) { [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($Path) }
function Show-Value($Key, [string] $Name) {
    $value = $Key.GetValue($Name, $null, 'DoNotExpandEnvironmentNames')
    $text = switch ("$($Key.GetValueKind($Name))") {
        'Binary' { $hex = [Convert]::ToHexString([byte[]]$value); if ($hex.Length -gt 400) { $hex.Substring(0, 400) + "...($($value.Length))" } else { $hex } }
        'MultiString' { $value -join '\0' }
        default { "$value" }
    }
    '{0}|{1}|{2}' -f $(if ($Name) { $Name } else { '(defaut)' }), $Key.GetValueKind($Name), ($text -replace "[`r`n]+", ' ')
}
function Show-Key([string] $Path, [int] $Depth = 1, [int] $Limit = 200) {
    $key = Open-Key $Path
    if (-not $key) { "ABSENTE|$Path"; return }
    $script:shown = 0
    $names = $key.GetSubKeyNames()
    "CLE|$Path|$($names.Count) sous-cles"
    foreach ($name in $key.GetValueNames()) { '  ' + (Show-Value $key $name) }
    $key.Close()
    if ($Depth -gt 1) { foreach ($name in $names | Select-Object -First $Limit) { Show-Key "$Path\$name" ($Depth - 1) $Limit } }
    else { foreach ($name in $names | Select-Object -First $Limit) { "  \$name" } }
}
function Get-Sddl([string] $Path) { try { '{0}|{1}' -f $Path, (Get-Acl -LiteralPath "Registry::HKEY_LOCAL_MACHINE\$Path" -ErrorAction Stop).Sddl } catch { "$Path|ERREUR $($_.Exception.Message)" } }

$iso = Join-Path $WorkDirectory 'source.iso'
Write-Section 'Téléchargement'
Save-Download $Image $iso
$disk = Mount-DiskImage -ImagePath $iso -PassThru
$media = "$(($disk | Get-Volume).DriveLetter):\"
$wim = @('install.wim', 'install.esd' | ForEach-Object { Join-Path $media "sources\$_" } | Where-Object { Test-Path -LiteralPath $_ })[0]
Write-Section "Montage de $wim"
$hives = @{ SOFTWARE = 'Windows\System32\config\SOFTWARE'; SYSTEM = 'Windows\System32\config\SYSTEM'; DRIVERS = 'Windows\System32\config\DRIVERS'; COMPONENTS = 'Windows\System32\config\COMPONENTS'; DEFAULT = 'Windows\System32\config\DEFAULT'; PROFIL = 'Users\Default\NTUSER.DAT' }
try {
    & $dism /English /Mount-Image /ImageFile:$wim /Index:$Index /MountDir:$mount /ReadOnly /Optimize | Select-Object -Last 2
    foreach ($name in $hives.Keys) {
        Copy-Item -LiteralPath (Join-Path $mount $hives[$name]) -Destination (Join-Path $scratch $name) -Force
        & reg.exe load "HKLM\INV_$name" (Join-Path $scratch $name) | Out-Null
    }
    $image = @{ Path = $mount }

    Write-Section 'Relevés'
    Write-List 'support' { Get-Tree $media 1 $media; Get-Tree (Join-Path $media 'sources') 2 $media | Where-Object { $_ -notmatch '\\(dlmanifests|replacementmanifests|sxs|inf)\\' }; Get-Tree (Join-Path $media 'sources\sxs') 1 $media }
    Write-List 'editions' { & $dism /English /Get-ImageInfo /ImageFile:$wim; & $dism /English /Get-ImageInfo /ImageFile:$wim /Index:$Index; & $dism /English /Get-ImageInfo /ImageFile:(Join-Path $media 'sources\boot.wim'); & $dism /English /Get-ImageInfo /ImageFile:(Join-Path $mount 'Windows\System32\Recovery\Winre.wim') }
    Write-List 'appx' { Get-AppxProvisionedPackage @image | Sort-Object DisplayName | ForEach-Object { '{0}|{1}|{2}' -f $_.DisplayName, $_.PackageName, $_.Version } }
    Write-List 'capacites' { Get-WindowsCapability @image | Sort-Object Name | ForEach-Object { '{0}|{1}' -f $_.Name, $_.State } }
    Write-List 'fonctionnalites' { Get-WindowsOptionalFeature @image | Sort-Object FeatureName | ForEach-Object { '{0}|{1}' -f $_.FeatureName, $_.State } }
    Write-List 'paquets-dism' { Get-WindowsPackage @image | Sort-Object PackageName | ForEach-Object { '{0}|{1}|{2}|{3}' -f $_.PackageName, $_.PackageState, $_.ReleaseType, $_.InstallTime } }
    Write-List 'paquets-cbs' {
        $root = 'INV_SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages'
        foreach ($name in (Open-Key $root).GetSubKeyNames() | Sort-Object) { $key = Open-Key "$root\$name"; '{0}|{1}|{2}|{3}' -f $name, $key.GetValue('CurrentState'), $key.GetValue('Visibility'), $(if ($key.GetSubKeyNames() -contains 'Owners') { 'proprietaire' } else { '' }); $key.Close() }
    }
    Write-List 'applications-systeme' { foreach ($folder in Get-ChildItem -LiteralPath (Join-Path $mount 'Windows\SystemApps') -Directory -Force) { $manifest = Join-Path $folder.FullName 'AppxManifest.xml'; $xml = if (Test-Path -LiteralPath $manifest) { [xml][IO.File]::ReadAllText($manifest) }; '{0}|{1}|{2}|{3}' -f $folder.Name, $xml.Package.Identity.Name, $xml.Package.Identity.Version, (Get-Size $folder.FullName) } }
    Write-List 'applications-registre' { Show-Key 'INV_SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore' 2; Show-Key 'INV_SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\InboxApplications' 2; Show-Key 'INV_SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Applications' 2 }
    Write-List 'services' {
        foreach ($name in (Open-Key 'INV_SYSTEM\ControlSet001\Services').GetSubKeyNames() | Sort-Object) {
            $key = Open-Key "INV_SYSTEM\ControlSet001\Services\$name"
            '{0}|{1}|{2}|{3}|{4}|{5}|{6}' -f $name, $key.GetValue('Type'), $key.GetValue('Start'), $key.GetValue('DelayedAutostart'), $key.GetValue('DisplayName', '', 'DoNotExpandEnvironmentNames'), $key.GetValue('ImagePath', '', 'DoNotExpandEnvironmentNames'), (@($key.GetValue('DependOnService')) -join ',')
            $key.Close()
        }
    }
    Write-List 'taches' {
        $root = Join-Path $mount 'Windows\System32\Tasks'
        foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -File -Force | Sort-Object FullName) {
            $xml = $null; try { $xml = [xml][IO.File]::ReadAllText($file.FullName) } catch { }
            $actions = @($xml.Task.Actions.ChildNodes | ForEach-Object { if ($_.LocalName -eq 'Exec') { "$($_.Command) $($_.Arguments)" } elseif ($_.LocalName -eq 'ComHandler') { "COM $($_.ClassId)" } }) -join ' ; '
            '\{0}|{1}|{2}' -f (Get-Relative $file.FullName $root), $(if ("$($xml.Task.Settings.Enabled)" -eq 'false') { 'desactivee' } else { 'active' }), $actions
        }
    }
    Write-List 'taches-registre' {
        $cache = 'INV_SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache'
        Show-Key $cache 1
        Show-Key "$cache\Tree\Microsoft\Windows\Application Experience" 2
        $id = (Open-Key "$cache\Tree\Microsoft\Windows\Application Experience\Microsoft Compatibility Appraiser").GetValue('Id')
        foreach ($part in 'Tasks', 'Boot', 'Logon', 'Plain', 'Maintenance') { Show-Key "$cache\$part\$id" 1 }
        function Get-TreeNames([string] $Path, [string] $Prefix) { foreach ($n in (Open-Key $Path).GetSubKeyNames()) { "$Prefix\$n|$((Open-Key "$Path\$n").GetValue('Id'))"; Get-TreeNames "$Path\$n" "$Prefix\$n" } }
        Get-TreeNames "$cache\Tree" ''
    }
    Write-List 'pilotes-magasin' { foreach ($folder in Get-ChildItem -LiteralPath (Join-Path $mount 'Windows\System32\DriverStore\FileRepository') -Directory -Force | Sort-Object Name) { '{0}|{1}' -f $folder.Name, (Get-Size $folder.FullName) } }
    Write-List 'pilotes-registre' {
        Show-Key 'INV_DRIVERS' 2
        $base = 'INV_DRIVERS\DriverDatabase'
        foreach ($sample in 'usbstor.inf', 'ntprint.inf', 'netl1c63x64.inf', 'bth.inf') { Show-Key "$base\DriverInfFiles\$sample" 2; $package = (Open-Key "$base\DriverInfFiles\$sample"); if ($package) { foreach ($p in @($package.GetValue(''))) { Show-Key "$base\DriverPackages\$p" 3 30 } } }
        foreach ($name in (Open-Key "$base\DriverInfFiles").GetSubKeyNames() | Sort-Object) { "INF|$name|$(@((Open-Key "$base\DriverInfFiles\$name").GetValue('')) -join ',')" }
        Show-Key 'INV_SYSTEM\DriverDatabase' 2 40
    }
    Write-List 'dossiers' {
        Get-Tree $mount 1
        foreach ($path in 'Program Files', 'Program Files (x86)', 'ProgramData\Microsoft', 'Users') { Get-Tree (Join-Path $mount $path) 3 }
        Get-Tree (Join-Path $mount 'Windows') 1
        Get-ChildItem -LiteralPath (Join-Path $mount 'Windows\System32') -Directory -Force | ForEach-Object { "D|Windows\System32\$($_.Name)|" }
        foreach ($path in 'Windows\SystemResources', 'Windows\Web', 'Windows\Resources', 'Windows\Speech_OneCore', 'Windows\InputMethod', 'Windows\Help', 'Windows\Setup', 'Windows\System32\Recovery', 'Windows\System32\config', 'Windows\System32\GroupPolicy', 'Windows\System32\oobe') { Get-Tree (Join-Path $mount $path) 2 }
        foreach ($pattern in 'OneDrive*', '*WebView*', 'Edge*', 'Copilot*', 'mstsc*', 'WindowsUpdate*', 'usocoreworker*', 'smartscreen*', 'SecurityHealth*') { Get-ChildItem -Path (Join-Path $mount "Windows\System32\$pattern"), (Join-Path $mount "Windows\SysWOW64\$pattern") -Force -ErrorAction SilentlyContinue | ForEach-Object { '{0}|{1}|{2}' -f $(if ($_.PSIsContainer) { 'D' } else { 'F' }), (Get-Relative $_.FullName $mount), $(if ($_.PSIsContainer) { '' } else { $_.Length }) } }
    }
    Write-List 'tailles' { foreach ($path in 'Windows\WinSxS', 'Windows\System32', 'Windows\SysWOW64', 'Windows\Installer', 'Windows\assembly', 'Windows\Microsoft.NET', 'Windows\Fonts', 'Windows\Web', 'Windows\InputMethod', 'Windows\Speech', 'Windows\Speech_OneCore', 'Windows\SystemApps', 'Windows\servicing', 'Windows\System32\DriverStore', 'Program Files\WindowsApps', 'Program Files\Windows Defender', 'Program Files\Windows Defender Advanced Threat Protection', 'Program Files (x86)\Microsoft') { $full = Join-Path $mount $path; if (Test-Path -LiteralPath $full) { "$path|$(Get-Size $full)" } } }
    Write-List 'winsxs' { $folders = Get-ChildItem -LiteralPath (Join-Path $mount 'Windows\WinSxS') -Directory -Force; $folders | Where-Object Name -notmatch '^(amd64|x86|wow64|msil|arm|arm64)_' | ForEach-Object { "S|$($_.Name)" }; $folders | Where-Object Name -match '^(amd64|x86|wow64|msil)_' | Group-Object { ($_.Name -split '_')[0..1] -join '_' } | Sort-Object Name | ForEach-Object { "A|$($_.Name)|$($_.Count)" } }
    Write-List 'registre' {
        Show-Key 'INV_SYSTEM\Select' 1
        Show-Key 'INV_SOFTWARE\Microsoft\Windows NT\CurrentVersion' 1 5
        Show-Key 'INV_SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts' 1 5
        Show-Key 'INV_SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall' 2
        Show-Key 'INV_SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall' 2
        Show-Key 'INV_SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate' 3
        Show-Key 'INV_SOFTWARE\Microsoft\Edge' 2; Show-Key 'INV_SOFTWARE\Microsoft\EdgeUpdate' 2
        Show-Key 'INV_SOFTWARE\Microsoft\Windows\CurrentVersion\Run' 1; Show-Key 'INV_SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run' 1
        Show-Key 'INV_SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved' 2
        Show-Key 'INV_SOFTWARE\Microsoft\WindowsUpdate\Orchestrator' 4
        Show-Key 'INV_SOFTWARE\Microsoft\SystemCertificates' 1; Show-Key 'INV_SOFTWARE\Microsoft\SystemCertificates\ROOT\Certificates' 2 3
        $rules = Open-Key 'INV_SYSTEM\ControlSet001\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules'; $rules.GetValueNames() | Select-Object -First 12 | ForEach-Object { '  ' + (Show-Value $rules $_) }
        Show-Key 'INV_SYSTEM\ControlSet001\Control\Power\User\PowerSchemes' 2
        Show-Key 'INV_SYSTEM\ControlSet001\Control\Session Manager\Environment' 1
        Show-Key 'INV_SYSTEM\Setup' 2 20
        Show-Key 'INV_SYSTEM\ControlSet001\Services\WinDefend' 2; Show-Key 'INV_SYSTEM\ControlSet001\Services\edgeupdate' 2
        Show-Key 'INV_PROFIL\Software\Microsoft\Windows\CurrentVersion\Run' 1; Show-Key 'INV_PROFIL\Software\Microsoft\Windows\CurrentVersion\RunOnce' 1; Show-Key 'INV_PROFIL\Control Panel\Desktop' 1
        Show-Key 'INV_PROFIL\Software\Microsoft\Windows\CurrentVersion' 1; Show-Key 'INV_PROFIL\Software\Policies' 3
    }
    Write-List 'droits' { 'INV_SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore', 'INV_SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\InboxApplications', 'INV_SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree', 'INV_SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tasks', 'INV_SYSTEM\ControlSet001\Services', 'INV_SYSTEM\ControlSet001\Services\WinDefend', 'INV_SYSTEM\ControlSet001\Services\wuauserv', 'INV_SYSTEM\ControlSet001\Services\DiagTrack', 'INV_DRIVERS\DriverDatabase\DriverPackages', 'INV_SOFTWARE\Microsoft\SystemCertificates\ROOT\Certificates', 'INV_SYSTEM\ControlSet001\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules' | ForEach-Object { Get-Sddl $_ } }
    Write-List 'ruches' { foreach ($file in Get-ChildItem -LiteralPath (Join-Path $mount 'Windows\System32\config') -File -Force) { $stream = [IO.File]::Open($file.FullName, 'Open', 'Read', 'ReadWrite'); $buffer = [byte[]]::new(64); $null = $stream.Read($buffer, 0, 64); $stream.Close(); '{0}|{1}|{2}' -f $file.Name, $file.Length, [Convert]::ToHexString($buffer) } }
    foreach ($name in 'PROFIL', 'DRIVERS', 'SYSTEM') {
        # Copie d'origine, avant son chargement : sert à vérifier le lecteur de ruches, hors du dépôt.
        Write-List "ruche-$name" {
            $memory = [IO.MemoryStream]::new(); $zip = [IO.Compression.BrotliStream]::new($memory, [IO.Compression.CompressionLevel]::Optimal)
            $source = [IO.File]::OpenRead((Join-Path $mount $hives[$name])); $source.CopyTo($zip); $source.Close(); $zip.Dispose()
            $text = [Convert]::ToBase64String($memory.ToArray())
            for ($i = 0; $i -lt $text.Length; $i += 16000) { $text.Substring($i, [Math]::Min(16000, $text.Length - $i)) }
        }
    }
}
finally {
    [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    foreach ($name in $hives.Keys) { & reg.exe unload "HKLM\INV_$name" | Out-Null }
    & $dism /English /Unmount-Image /MountDir:$mount /Discard | Select-Object -Last 1
    Dismount-DiskImage -ImagePath $iso | Out-Null
}
exit 0
