<#
.SYNOPSIS
  Ce que seul un vrai Windows montre de l'entretien des images : programme qui tient un montage, processeurs laissés à DISM, WinRE de l'ordinateur.
.DESCRIPTION
  1. Construit une image avec un seul processeur pendant qu'un autre programme garde un fichier de l'image ouvert : NTLike doit le nommer, puis finir
     sans rien perdre.
     Chaque dism.exe et DismHost.exe vu pendant ce temps doit n'avoir qu'un processeur. D'une ISO, seul boot.wim est pris : 600 Mo au lieu de 6 Go.
  2. Avec -Recovery : « host updates --preset » met à jour WinRE de cet ordinateur avec la mise à jour Safe OS qu'il trouve dans le Catalogue Microsoft
     Update, puis sa version et son état sont relus sans NTLike.
  Cinq minutes, quinze de plus avec -Esd, une avec -Recovery, et deux fois et demie la place de l'image. Ordinateur jetable, console administrateur. Code de
  sortie : 0, ou 1 après un échec.
.PARAMETER Program
  ntlike.exe publié.
.PARAMETER Image
  ISO de Windows, ou fichier .wim ; sans elle, l'image WinRE de cet ordinateur.
.PARAMETER Esd
  Compresse l'image en ESD, la compression la plus longue.
.PARAMETER Recovery
  Met aussi à jour WinRE de cet ordinateur.
.EXAMPLE
  .\Test-Servicing.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11.iso -Recovery
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [string] $Image,
    [int] $Index = 1,
    [switch] $Esd,
    [switch] $Recovery,
    [string] $WorkDirectory = 'D:\ntlike\entretien',
    [string] $ReportDirectory
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$space = Join-Path $WorkDirectory 'espace'
$log = Join-Path $ReportDirectory 'entretien.log'
$seen = Join-Path $ReportDirectory 'processeurs.txt'
$story = Join-Path $ReportDirectory 'veille.txt'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory | Out-Null

# Dossier de WinRE donné par reagentc ; rien s'il n'est pas actif.
function Get-RecoveryFolder { [regex]::Match((Invoke-Native (Join-Path $env:SystemRoot 'System32\ReAgentc.exe') @('/info')), '\\\\\?\\GLOBALROOT\S+').Value }

if (-not $Image) {
    $folder = Get-RecoveryFolder
    if (-not $folder) { throw "WinRE de cet ordinateur n'est pas actif : donnez -Image." }
    $Image = Join-Path $WorkDirectory 'winre.wim'
    [IO.File]::Copy("$folder\Winre.wim", $Image, $true)
    [IO.File]::SetAttributes($Image, 'Normal')
}
Assert-Input

function Save-TestPreset([string] $Name, $Content) {
    $path = Join-Path $ReportDirectory "$Name.ntlike.json"
    [IO.File]::WriteAllText($path, ($Content | ConvertTo-Json -Depth 6), $script:Utf8)
    $path
}

# Programme à part : ouvre un fichier de la première image montée, le garde jusqu'à ce que le journal de NTLike le nomme (deux minutes et demie après le
# premier démontage au plus), et note les processeurs de DISM avec son opération.
$watch = @'
param([string] $Space, [string] $Seen, [string] $Story, [string] $Log)
# Hérités de PowerShell 7, ses dossiers de modules cacheraient ceux de Windows PowerShell.
$env:PSModulePath = [Environment]::GetEnvironmentVariable('PSModulePath', 'Machine')
$ErrorActionPreference = 'Stop'
function Write-Story([string] $Text) { [IO.File]::AppendAllText($Story, ('{0:HH:mm:ss} {1}' -f (Get-Date), $Text) + "`r`n") }
$held = $null; $until = $null; $kept = $false; $last = ''
Write-Story "PID $PID"
while ($true) {
    try {
        foreach ($process in Get-Process dism, DismHost -ErrorAction SilentlyContinue) {
            # Celui que Get-WindowsImage aurait lancé ici n'est pas à NTLike.
            $known = Get-CimInstance Win32_Process -Filter "ProcessId = $($process.Id)"
            if ($known.ParentProcessId -eq $PID) { continue }
            try { [IO.File]::AppendAllText($Seen, ('{0} {1} {2}' -f $process.ProcessName, $process.ProcessorAffinity.ToInt64(), [regex]::Match($known.CommandLine, ' /(?!English|Image:|LogPath)[\w-]+').Value.Trim()) + "`r`n") } catch { }
        }
        if (-not $held -and -not $kept) {
            $mount = Get-WindowsImage -Mounted | Where-Object { $_.Path -like "$Space\*" -and $_.MountStatus -eq 'Ok' } | Select-Object -First 1
            $file = if ($mount) { Join-Path $mount.Path 'Windows\System32\ntdll.dll' }
            if ($file -and (Test-Path -LiteralPath $file)) { $held = [IO.File]::Open($file, 'Open', 'Read', 'ReadWrite'); Write-Story "ouvert : $file" }
        }
        if ($held -and -not $until -and (Get-CimInstance Win32_Process -Filter "Name = 'dism.exe'" | Where-Object CommandLine -match '/Unmount-')) { $until = (Get-Date).AddSeconds(150); Write-Story 'premier démontage' }
        if ($until -and ((Get-Date) -gt $until -or (Select-String -LiteralPath $Log -SimpleMatch "(PID $PID)" -Quiet))) { $held.Dispose(); $held = $until = $null; $kept = $true; Write-Story 'refermé' }
    }
    catch { if ("$_" -ne $last) { $last = "$_"; Write-Story $last } }
    Start-Sleep -Milliseconds 500
}
'@

Invoke-Part 'Montage tenu, un seul processeur' {
    $source = $Image
    if ([IO.Path]::GetExtension($Image) -eq '.iso') {
        $source = Join-Path $WorkDirectory 'boot.wim'
        $media = Mount-Iso $Image
        try { Copy-Item -LiteralPath "${media}sources\boot.wim" -Destination $source -Force } finally { Dismount-DiskImage -ImagePath $Image | Out-Null }
        [IO.File]::SetAttributes($source, 'Normal')
    }
    $script = Join-Path $WorkDirectory 'veille.ps1'
    [IO.File]::WriteAllText($script, $watch, (New-Object System.Text.UTF8Encoding $true))
    Remove-Item -LiteralPath $seen, $story, $log -ErrorAction SilentlyContinue
    $preset = Save-TestPreset 'entretien' ([ordered]@{
            schemaVersion = 1
            name = 'Entretien'
            registry = [ordered]@{ tweaks = @('system.disable-hibernation') }
            output = [ordered]@{ compression = $(if ($Esd) { 'recovery' } else { 'fast' }); createIso = $false }
        })
    $holder = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$script`" -Space `"$space`" -Seen `"$seen`" -Story `"$story`" -Log `"$log`"" -WindowStyle Hidden -PassThru
    try { $null = Confirm-Program 'Construction avec un processeur' @('build', $preset, '--source', $source, '--index', "$Index", '--workspace', $space, '--processors', '1', '--yes', '--verbose', '--log', $log) }
    finally { if (-not $holder.HasExited) { Stop-Process -Id $holder.Id -Force } }
    Show-Build $space $false
    Write-Host '--- Programme qui tient le montage'
    Get-Content -LiteralPath $story -Encoding UTF8 -ErrorAction SilentlyContinue | Write-Host
    Write-Host '--- Démontage au journal'
    Get-Content -LiteralPath $log -Encoding UTF8 | Where-Object { $_ -match '/Commit-|/Unmount-|tentative|Dossier utilisé|Aucun programme trouvé|encore chargé' } | Write-Host
    $line = Get-Content -LiteralPath $log -Encoding UTF8 | Where-Object { $_ -match "PID $($holder.Id)\)" } | Select-Object -First 1
    if ($line -or (Select-String -LiteralPath $log -Pattern 'tentative' -Quiet)) { Confirm-That 'Programme qui tient le montage nommé au journal' { [bool]$line } "$line" }
    else { Add-Check 'Programme qui tient le montage nommé au journal' 'IGNORE' 'aucun essai refusé : DISM a attendu le fichier' }
    if (-not $Esd) {
        # L'image a remplacé celle qui était modifiée.
        Mount-Install $source $Index (Join-Path $WorkDirectory 'relecture') -ReadOnly
        $value = Use-Hive $script:Mounts.Peek() 'SYSTEM' { param($Root) Get-RegistryValue $Root ('ControlSet{0:000}\Control\Power' -f (Get-RegistryValue $Root 'Select' 'Current')) 'HibernateEnabled' }
        Dismount-Install
        Confirm-Equal 'Réglage enregistré malgré le programme' 0 $value
    }
    $all = @(Get-Content -LiteralPath $seen | Group-Object | Sort-Object Name)
    Write-Host '--- Programmes de DISM : processeurs (masque), opération, relevés'
    $all | ForEach-Object { Write-Host ('{0} : {1}' -f $_.Name, $_.Count) }
    # La source est lue avant la construction, avec tous les processeurs.
    $counted = @($all | Where-Object { $_.Name -notmatch ' /Get-ImageInfo$' })
    Confirm-None 'DISM sur un seul processeur' @($counted | Where-Object { [Convert]::ToString([long]($_.Name -split ' ')[1], 2).Replace('0', '').Length -ne 1 } | ForEach-Object Name) $counted.Count 'programme(s)'
}

if ($Recovery) {
    Invoke-Part 'WinRE de cet ordinateur' {
        function Read-Recovery {
            $folder = Get-RecoveryFolder
            $info = if ($folder) { Get-WindowsImage -ImagePath "$folder\Winre.wim" -Index 1 }
            [pscustomobject]@{ IsEnabled = [bool]$folder; Version = [version]$info.Version }
        }
        $before = Read-Recovery
        if (-not $before.IsEnabled) { Add-Check 'WinRE de cet ordinateur' 'IGNORE' "reagentc ne le dit pas actif"; return }
        $preset = Save-TestPreset 'winre' ([ordered]@{
                schemaVersion = 1
                name = 'WinRE'
                updates = [ordered]@{ online = [ordered]@{ enabled = $true; kinds = @('safeOS') } }
                bootImage = [ordered]@{ serviceWinRE = $true }
            })
        $null = Confirm-Program 'Mise à jour de WinRE' @('host', 'updates', '--preset', $preset, '--workspace', $space, '--yes') @(0, 11)
        $after = Read-Recovery
        Confirm-That 'WinRE toujours actif' { $after.IsEnabled }
        if ($after.Version -eq $before.Version) { Add-Check 'WinRE plus récent' 'IGNORE' "déjà à jour : $($after.Version)" }
        else { Confirm-That 'WinRE plus récent' { $after.Version -gt $before.Version } "$($before.Version) -> $($after.Version)" }
    }
}

Clear-Work @($space)
if (Save-Checks $ReportDirectory 'entretien') { exit 1 }
exit 0
