<#
.SYNOPSIS
  Relève le contenu d'une vraie image de Windows : support, applications, paquets, services, tâches, pilotes, dossiers et clés
  de registre dont dépendent les catalogues et les retraits de NTLike.
.DESCRIPTION
  L'image n'est que lue. Chaque relevé est écrit dans le journal entre « ##DEBUT nom » et « ##FIN nom », champs séparés par « | ».
  Le relevé « suppressions » essaie, sur une copie de Windows RE, ce que chaque méthode sait supprimer dans une image montée.
.PARAMETER Lists
  Relevés à faire ; tous par défaut.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Image,
    [Parameter(Mandatory)] [string] $WorkDirectory,
    [int] $Index = 1,
    [string[]] $Lists = @()
)
. (Join-Path $PSScriptRoot 'Common.ps1')
$ErrorActionPreference = 'Continue'
$mount = Join-Path $WorkDirectory 'inventaire\image'
$scratch = Join-Path $WorkDirectory 'inventaire\temporaire'
New-Item -ItemType Directory -Force -Path $mount, $scratch | Out-Null
$dism = "$env:SystemRoot\System32\dism.exe"
$out = [Console]::Out

function Write-List([string] $ListName, [scriptblock] $Body) {
    if ($Lists -and $ListName -notin $Lists) { return }
    $out.WriteLine("##DEBUT $ListName")
    try { & $Body | ForEach-Object { $out.WriteLine("$_") } }
    catch { $out.WriteLine("ERREUR|$($_.Exception.Message)") }
    $out.WriteLine("##FIN $ListName")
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
    foreach ($file in [IO.Directory]::EnumerateFiles($Path, '*', [IO.EnumerationOptions]@{ RecurseSubdirectories = $true; IgnoreInaccessible = $true; AttributesToSkip = 0 })) { $total += ([IO.FileInfo]$file).Length }
    $total
}
Add-Type -Namespace Ntlike -Name Find -MemberDefinition @'
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 4, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
public struct Data
{
    public uint Attributes; public long Created; public long Read; public long Written; public uint SizeHigh; public uint SizeLow; public uint Tag; public uint Reserved;
    [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
}
[System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)] public static extern System.IntPtr FindFirstFileW(string path, out Data data);
[System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern bool FindClose(System.IntPtr handle);
'@
# Attributs et étiquette d'analyse d'un élément, sans l'ouvrir : lire un fichier d'une image montée le fait extraire.
function Get-Tag([string] $Path) {
    $data = [Ntlike.Find+Data]::new(); $handle = [Ntlike.Find]::FindFirstFileW($Path, [ref] $data)
    if ($handle -eq [IntPtr]::new(-1)) { return 'absent' }
    $null = [Ntlike.Find]::FindClose($handle)
    '{0}|{1}' -f [IO.FileAttributes] $data.Attributes, $(if ($data.Attributes -band 0x400) { '0x{0:X8}' -f $data.Tag } else { '' })
}
function Measure-Tags([string] $Path) {
    $counts = @{}
    foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($Path, '*', [IO.EnumerationOptions]@{ RecurseSubdirectories = $true; IgnoreInaccessible = $true; AttributesToSkip = 0 })) {
        $data = [Ntlike.Find+Data]::new(); $handle = [Ntlike.Find]::FindFirstFileW($entry, [ref] $data); $null = [Ntlike.Find]::FindClose($handle)
        $counts['{0} {1}' -f $(if ($data.Attributes -band 0x10) { 'dossier' } else { 'fichier' }), $(if ($data.Attributes -band 0x400) { '0x{0:X8}' -f $data.Tag } else { 'ordinaire' })]++
    }
    ($counts.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Name) = $($_.Value)" }) -join ' ; '
}
# Exécute une suppression dans PowerShell 5.1, PowerShell 7 ou cmd et renvoie son résultat sur une ligne.
function Invoke-Removal([string] $Program, [string] $Code, [string] $Path) {
    $result = if ($Program -eq 'cmd.exe') { & cmd.exe /d /c "rd /s /q `"$Path`"" 2>&1 }
    else { & $Program -NoProfile -Command "`$ErrorActionPreference='Stop'; `$p='$Path'; try { $Code; 'fait' } catch { `$_.Exception.GetBaseException().Message }" 2>&1 }
    ("$result" -replace '\s+', ' ')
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
    $target = @{ Path = $mount }

    Write-Section 'Relevés'
    Write-List 'etiquettes' {
        foreach ($path in 'Windows', 'Windows\System32', 'Windows\explorer.exe', 'Windows\System32\Tasks', 'Windows\System32\Tasks\Microsoft', 'Windows\Fonts', 'Windows\Fonts\arial.ttf', 'Windows\WinSxS\Manifests', 'Windows\System32\drivers\etc', 'Windows\System32\drivers\etc\hosts', 'Program Files\WindowsApps', 'Program Files (x86)\Microsoft\Edge', 'Users\Default', 'Users\Default\NTUSER.DAT') { '{0}|{1}' -f $path, (Get-Tag (Join-Path $mount $path)) }
        foreach ($path in 'Users', 'Windows\System32\Tasks', 'Windows\SystemApps', 'Windows\Web', 'Program Files (x86)\Microsoft') { 'TOTAL|{0}|{1}' -f $path, (Measure-Tags (Join-Path $mount $path)) }
    }
    Write-List 'suppressions' {
        # Petite image (Windows RE), montée en écriture comme le fait NTLike, puis avec /Optimize.
        $small = Join-Path $WorkDirectory 'inventaire\winre.wim'; $folder = Join-Path $WorkDirectory 'inventaire\essai'; $outside = Join-Path $WorkDirectory 'inventaire\dehors'
        Copy-Item -LiteralPath (Join-Path $mount 'Windows\System32\Recovery\Winre.wim') -Destination $small -Force
        [IO.File]::SetAttributes($small, 'Normal')
        New-Item -ItemType Directory -Force -Path $folder, $outside | Out-Null
        Set-Content -LiteralPath (Join-Path $outside 'temoin.txt') -Value 'temoin'
        foreach ($label in 'normal', 'optimise') {
            $options = @(if ($label -eq 'optimise') { '/Optimize' })
            & $dism /English /Mount-Image /ImageFile:$small /Index:1 /MountDir:$folder @options | Select-Object -Last 1
            foreach ($path in 'Windows', 'Windows\System32', 'Windows\System32\wbem', 'Windows\System32\fr-FR', 'Windows\System32\notepad.exe', 'Windows\Fonts', 'Windows\servicing', 'sources\recovery') { "$label|ETIQUETTE|$path|$(Get-Tag (Join-Path $folder $path))" }
            foreach ($path in 'sources', 'Windows\System32\wbem', 'Windows\Boot') { "$label|TOTAL|$path|$(Measure-Tags (Join-Path $folder $path))" }
            $attempts = @(
                @('PowerShell 5.1, Directory.Delete recursif', 'powershell.exe', 'Windows\System32\wbem', '[IO.Directory]::Delete($p, $true)'),
                @('PowerShell 5.1, Remove-Item', 'powershell.exe', 'Windows\Boot', 'Remove-Item -LiteralPath $p -Recurse -Force'),
                @('PowerShell 7, Directory.Delete recursif', 'pwsh.exe', 'Windows\Fonts', '[IO.Directory]::Delete($p, $true)'),
                @('cmd, rd', 'cmd.exe', 'Windows\Help', ''))
            foreach ($attempt in $attempts) {
                $name, $program, $relative, $code = $attempt; $path = Join-Path $folder $relative
                if (-not (Test-Path -LiteralPath $path)) { "$label|ABSENT|$relative"; continue }
                "$label|AVANT|$relative|$(@([IO.Directory]::GetFileSystemEntries($path)).Count) elements|$((Get-Acl -LiteralPath $path).Owner)"
                "$label|SANS DROITS|$name|$(Invoke-Removal $program $code $path)|reste=$(Test-Path -LiteralPath $path)"
                if (Test-Path -LiteralPath $path) {
                    $null = & takeown.exe /F $path /A /R /D Y 2>&1; $null = & icacls.exe $path /grant '*S-1-5-32-544:F' /T /C /Q 2>&1
                    "$label|AVEC DROITS|$name|$(Invoke-Removal $program $code $path)|reste=$(Test-Path -LiteralPath $path)"
                }
            }
            # takeown /R et icacls /T suivent-ils une jonction ?
            $tree = Join-Path $folder 'essai-lien'; New-Item -ItemType Directory -Force -Path $tree | Out-Null
            New-Item -ItemType Junction -Path (Join-Path $tree 'jonction') -Target $outside | Out-Null
            & icacls.exe $outside /setowner "$env:USERDOMAIN\$env:USERNAME" /T /C /Q | Out-Null
            $before = (Get-Acl -LiteralPath $outside).Sddl
            $null = & takeown.exe /F $tree /A /R /D Y 2>&1; $afterOwner = (Get-Acl -LiteralPath $outside).Sddl
            $null = & icacls.exe $tree /grant '*S-1-5-32-546:R' /T /C /Q 2>&1; $afterGrant = (Get-Acl -LiteralPath $outside).Sddl
            "$label|JONCTION|takeown /R suit=$($before -ne $afterOwner)|icacls /T suit=$($afterOwner -ne $afterGrant)|contenu change=$((Get-Acl -LiteralPath (Join-Path $outside 'temoin.txt')).Sddl -match ';;;BG')|$(Get-Tag (Join-Path $tree 'jonction'))"
            "$label|JONCTION|suppression du dossier|$(Invoke-Removal 'powershell.exe' '[IO.Directory]::Delete($p, $true)' $tree)|reste=$(Test-Path -LiteralPath $tree)|temoin=$(Test-Path -LiteralPath (Join-Path $outside 'temoin.txt'))"
            & icacls.exe $outside /remove:g '*S-1-5-32-546' /T /C /Q | Out-Null
            & $dism /English /Unmount-Image /MountDir:$folder /Commit | Select-Object -Last 1
        }
    }
    Write-List 'support' { Get-Tree $media 1 $media; Get-Tree (Join-Path $media 'sources') 2 $media | Where-Object { $_ -notmatch '\\(dlmanifests|replacementmanifests|sxs|inf)\\' }; Get-Tree (Join-Path $media 'sources\sxs') 1 $media }
    Write-List 'editions' { & $dism /English /Get-ImageInfo /ImageFile:$wim; & $dism /English /Get-ImageInfo /ImageFile:$wim /Index:$Index; & $dism /English /Get-ImageInfo "/ImageFile:$(Join-Path $media 'sources\boot.wim')"; & $dism /English /Get-ImageInfo "/ImageFile:$(Join-Path $mount 'Windows\System32\Recovery\Winre.wim')" }
    Write-List 'appx' { Get-AppxProvisionedPackage @target | Sort-Object DisplayName | ForEach-Object { '{0}|{1}|{2}' -f $_.DisplayName, $_.PackageName, $_.Version } }
    Write-List 'capacites' { Get-WindowsCapability @target | Sort-Object Name | ForEach-Object { '{0}|{1}' -f $_.Name, $_.State } }
    Write-List 'fonctionnalites' { Get-WindowsOptionalFeature @target | Sort-Object FeatureName | ForEach-Object { '{0}|{1}' -f $_.FeatureName, $_.State } }
    Write-List 'fonctionnalites-paquets' {
        # Sans /PackageName, DISM ne liste que les fonctionnalités du paquet principal de Windows : où sont les autres, et que répond-il à leur sujet ?
        $root = 'INV_SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages'
        $owners = @{}
        foreach ($name in (Open-Key $root).GetSubKeyNames() | Sort-Object) {
            $key = Open-Key "$root\$name\Updates"
            if (-not $key) { continue }
            foreach ($feature in $key.GetValueNames() | Sort-Object) {
                $owners[$feature] = @($owners[$feature] | Where-Object { $_ }) + $name
                'PAQUET|{0}|{1}|{2}' -f $name, $feature, $key.GetValue($feature)
            }
            $key.Close()
        }
        $listing = @(& $dism /English "/Image:$mount" /Get-Features)
        $listing | Where-Object { $_ -match 'listing' }
        $listed = @($listing | Select-String '^Feature Name : (.+)$' | ForEach-Object { $_.Matches[0].Groups[1].Value.Trim() })
        "LISTE|$($listed.Count)"
        foreach ($feature in Get-WindowsOptionalFeature @target | Where-Object FeatureName -notin $listed) {
            $name = $feature.FeatureName
            'ABSENTE|{0}|{1}|{2}' -f $name, $feature.State, ($owners[$name] -join ',')
            Get-WindowsOptionalFeature @target -FeatureName $name | Format-List * | Out-String -Stream | Where-Object { $_.Trim() }
            'SANS PAQUET'; & $dism /English "/Image:$mount" /Get-FeatureInfo "/FeatureName:$name" | Where-Object { $_.Trim() }
            foreach ($package in $owners[$name]) {
                "AVEC|$package"; & $dism /English "/Image:$mount" /Get-FeatureInfo "/FeatureName:$name" "/PackageName:$package" | Where-Object { $_.Trim() }
                "LISTE DU PAQUET"; & $dism /English "/Image:$mount" /Get-Features "/PackageName:$package" | Where-Object { $_.Trim() }
            }
        }
    }
    Write-List 'fonctionnalites-retrait' {
        # Copie montée en écriture : DISM désactive-t-il une fonctionnalité d'un autre paquet ? Dates du fichier, pour la reprise d'une construction.
        $copy = Join-Path $WorkDirectory 'inventaire\install.wim'; $folder = Join-Path $WorkDirectory 'inventaire\ecriture'
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        Copy-Item -LiteralPath $wim -Destination $copy -Force
        [IO.File]::SetAttributes($copy, 'Normal')
        function Show-Date([string] $When) { $file = Get-Item -LiteralPath $copy; 'DATE|{0}|{1:o}|{2}|wimserv={3}' -f $When, $file.LastWriteTimeUtc, $file.Length, @(Get-Process wimserv -ErrorAction SilentlyContinue).Count }
        function Invoke-Dism([string] $What, [string[]] $Arguments) {
            $watch = [Diagnostics.Stopwatch]::StartNew()
            $text = @(& $dism /English @Arguments | Where-Object { $_.Trim() -and $_ -notmatch '^\[|^Version|^Image Version|^Deployment' })
            'DISM|{0}|code {1}|{2:0} s|{3}' -f $What, $LASTEXITCODE, $watch.Elapsed.TotalSeconds, ($text -join ' ')
        }
        Show-Date 'avant'
        Invoke-Dism 'montage' @('/Mount-Image', "/ImageFile:$copy", "/Index:$Index", "/MountDir:$folder")
        Show-Date 'montée'
        $root = 'INV_SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages'
        $listed = @(& $dism /English "/Image:$folder" /Get-Features | Select-String '^Feature Name : (.+)$' | ForEach-Object { $_.Matches[0].Groups[1].Value.Trim() })
        foreach ($feature in Get-WindowsOptionalFeature -Path $folder | Where-Object FeatureName -notin $listed) {
            $name = $feature.FeatureName
            Invoke-Dism "$name désactivée sans paquet" @("/Image:$folder", '/Disable-Feature', "/FeatureName:$name", '/NoRestart')
            "ETAT|$name|$((Get-WindowsOptionalFeature -Path $folder -FeatureName $name).State)"
            foreach ($package in (Open-Key $root).GetSubKeyNames()) {
                $key = Open-Key "$root\$package\Updates"
                if (-not $key -or $name -notin $key.GetValueNames() -or (Open-Key "$root\$package").GetValue('CurrentState') -ne 112) { continue }
                Invoke-Dism "$name désactivée avec $package" @("/Image:$folder", '/Disable-Feature', "/FeatureName:$name", "/PackageName:$package", '/NoRestart')
                "ETAT|$name|$((Get-WindowsOptionalFeature -Path $folder -FeatureName $name).State)"
                Invoke-Dism "$name activée avec $package" @("/Image:$folder", '/Enable-Feature', "/FeatureName:$name", "/PackageName:$package", '/NoRestart')
                "ETAT|$name|$((Get-WindowsOptionalFeature -Path $folder -FeatureName $name).State)"
            }
        }
        Invoke-Dism 'enregistrement' @('/Commit-Image', "/MountDir:$folder")
        Show-Date 'enregistrée'
        Invoke-Dism 'démontage' @('/Unmount-Image', "/MountDir:$folder", '/Discard')
        Show-Date 'démontée'
        foreach ($i in 1..30) { if (-not (Get-Process wimserv -ErrorAction SilentlyContinue)) { break }; Start-Sleep -Seconds 2 }
        Show-Date "après $($i * 2) s"
        Remove-Item -LiteralPath $copy -Force
    }
    Write-List 'politiques' {
        # Clé et valeur de chaque stratégie que Windows déclare, pour les comparer aux réglages du catalogue.
        foreach ($file in Get-ChildItem -Path (Join-Path $mount 'Windows\PolicyDefinitions\*.admx') | Sort-Object Name) {
            foreach ($policy in ([xml][IO.File]::ReadAllText($file.FullName)).policyDefinitions.policies.policy) {
                $on = $policy.SelectSingleNode('*[local-name()="enabledValue"]/*'); $off = $policy.SelectSingleNode('*[local-name()="disabledValue"]/*')
                '{0}|{1}|{2}|{3}|{4}|{5}|{6}' -f $file.BaseName, $policy.name, $policy.class, $policy.key, $policy.valueName, $(if ($on) { "$($on.LocalName) $($on.value)$($on.InnerText)" }), $(if ($off) { "$($off.LocalName) $($off.value)$($off.InnerText)" })
                foreach ($element in $policy.SelectNodes('*[local-name()="elements"]/*|*[local-name()="enabledList"]/*|*[local-name()="disabledList"]/*')) {
                    '  {0}|{1}|{2}' -f $element.LocalName, $(if ($element.key) { $element.key } else { $policy.key }), $element.valueName
                }
            }
        }
    }
    Write-List 'reglages' {
        # Programmes de l'image qui nomment chaque valeur écrite par les catalogues : si aucun ne le fait, rien ne la lit sans doute.
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
public static class NtlikeNames
{
    public static SortedDictionary<string, List<string>> Find(IEnumerable<string> files, IEnumerable<string> names)
    {
        var wanted = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var found = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in wanted) { found[name] = new List<string>(); }
        Parallel.ForEach(files, file =>
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(file); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return; }
            var here = Texts(bytes).Where(wanted.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            lock (found) { foreach (var name in here) { found[name].Add(file); } }
        });
        return found;
    }

    private static List<string> Texts(byte[] bytes)
    {
        var texts = new List<string>();
        for (var offset = 0; offset < 2; offset++)
        {
            var chars = MemoryMarshal.Cast<byte, char>(bytes.AsSpan(Math.Min(offset, bytes.Length)));
            for (int i = 0, start = 0; i <= chars.Length; i++)
            {
                if (i < chars.Length && chars[i] >= ' ' && chars[i] <= '~') { continue; }
                if (i - start > 2 && i - start < 100) { texts.Add(new string(chars.Slice(start, i - start))); }
                start = i + 1;
            }
        }
        return texts;
    }
}
'@
        $data = Join-Path $PSScriptRoot '..\..\src\Ntlike.Core\Catalog\Data'
        $names = foreach ($file in 'tweaks.json', 'bundles.json') { [regex]::Matches([IO.File]::ReadAllText((Join-Path $data $file)), '"key": "HK[^"]*",\s*"name": ("(?:[^"\\]|\\.)+")') | ForEach-Object { ConvertFrom-Json $_.Groups[1].Value } }
        $options = [IO.EnumerationOptions]@{ RecurseSubdirectories = $true; IgnoreInaccessible = $true; AttributesToSkip = 0 }
        $programs = @('Windows', 'Windows\System32', 'Windows\System32\drivers' | ForEach-Object { [IO.Directory]::EnumerateFiles((Join-Path $mount $_)) }) +
            @('Windows\SystemApps', 'Windows\ImmersiveControlPanel', 'Program Files\WindowsApps', 'Program Files\Windows Defender' | ForEach-Object { [IO.Directory]::EnumerateFiles((Join-Path $mount $_), '*', $options) }) |
            Where-Object { $_ -match '\.(exe|dll|sys|cpl|efi)$' }
        "PROGRAMMES|$($programs.Count)|$((@($names) | Sort-Object -Unique).Count) noms"
        foreach ($entry in [NtlikeNames]::Find([string[]] $programs, [string[]] $names).GetEnumerator()) {
            '{0}|{1}|{2}' -f $entry.Key, $entry.Value.Count, ((@($entry.Value) | Sort-Object | Select-Object -First 4 | ForEach-Object { Get-Relative $_ $mount }) -join ',')
        }
    }
    Write-List 'amorces' { foreach ($path in 'Windows\Boot', 'Windows\System32\SecureBootUpdates') { if (Test-Path -LiteralPath (Join-Path $mount $path)) { Get-Tree (Join-Path $mount $path) 4 } } }
    Write-List 'paquets-dism' { Get-WindowsPackage @target | Sort-Object PackageName | ForEach-Object { '{0}|{1}|{2}|{3}' -f $_.PackageName, $_.PackageState, $_.ReleaseType, $_.InstallTime } }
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
    Write-List 'taches-dossier' { & cmd.exe /d /c "dir /a /s /b $(Join-Path $mount 'Windows\System32\Tasks')" 2>&1 | Select-Object -First 60 }
    Write-List 'taches' {
        $root = Join-Path $mount 'Windows\System32\Tasks'
        foreach ($path in [IO.Directory]::EnumerateFiles($root, '*', [IO.EnumerationOptions]@{ RecurseSubdirectories = $true; AttributesToSkip = 0 }) | Sort-Object) {
            $xml = $null; try { $xml = [xml][IO.File]::ReadAllText($path) } catch { }
            $actions = @($xml.Task.Actions.ChildNodes | ForEach-Object { if ($_.LocalName -eq 'Exec') { "$($_.Command) $($_.Arguments)" } elseif ($_.LocalName -eq 'ComHandler') { "COM $($_.ClassId)" } }) -join ' ; '
            '\{0}|{1}|{2}' -f (Get-Relative $path $root), $(if ("$($xml.Task.Settings.Enabled)" -eq 'false') { 'desactivee' } else { 'active' }), $actions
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
    foreach ($hive in 'PROFIL', 'DRIVERS', 'SYSTEM') {
        # Copie d'origine, avant son chargement : sert à vérifier le lecteur de ruches, hors du dépôt.
        Write-List "ruche-$hive" {
            $memory = [IO.MemoryStream]::new(); $zip = [IO.Compression.BrotliStream]::new($memory, [IO.Compression.CompressionLevel]::Optimal)
            $source = [IO.File]::OpenRead((Join-Path $mount $hives[$hive])); $source.CopyTo($zip); $source.Close(); $zip.Dispose()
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
