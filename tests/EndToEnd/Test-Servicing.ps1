<#
.SYNOPSIS
  Ce que seul un vrai Windows montre de l'entretien des images : programme qui tient un montage, processeurs laissés à DISM, WinRE de l'ordinateur.
.DESCRIPTION
  1. Construit une image ESD avec un seul processeur pendant qu'un autre programme garde un fichier de l'image ouvert : NTLike doit le nommer, puis finir.
     Chaque dism.exe et DismHost.exe vu pendant ce temps doit n'avoir qu'un processeur.
  2. Avec -SafeOS : met à jour WinRE de cet ordinateur par « host updates --preset », puis relit sa version et son état sans NTLike.
  Une heure et 40 Go libres, dix minutes de plus avec -SafeOS. Ordinateur jetable, console administrateur. Code de sortie : 0, ou 1 après un échec.
.PARAMETER Program
  ntlike.exe publié.
.PARAMETER Image
  install.wim, ou ISO de Windows.
.PARAMETER SafeOS
  Mise à jour Safe OS (.cab) du même Windows que cet ordinateur.
.EXAMPLE
  .\Test-Servicing.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11.iso -SafeOS D:\MAJ\safeos.cab
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [int] $Index = 1,
    [string] $SafeOS,
    [string] $WorkDirectory = 'D:\ntlike\entretien',
    [string] $ReportDirectory
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$space = Join-Path $WorkDirectory 'espace'
$log = Join-Path $ReportDirectory 'entretien.log'
$seen = Join-Path $ReportDirectory 'processeurs.txt'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory | Out-Null
Assert-Input

function Save-TestPreset([string] $Name, $Content) {
    $path = Join-Path $ReportDirectory "$Name.ntlike.json"
    [IO.File]::WriteAllText($path, ($Content | ConvertTo-Json -Depth 6), $script:Utf8)
    $path
}

# Programme à part : ouvre un fichier de la première image montée, le garde vingt secondes après le premier démontage, et note les processeurs de DISM.
$watch = @'
param([string] $Space, [string] $Seen)
$held = $null; $until = $null; $kept = $false
while ($true) {
    foreach ($process in Get-Process dism, DismHost -ErrorAction SilentlyContinue) {
        try { [IO.File]::AppendAllText($Seen, ('{0} {1}' -f $process.ProcessName, $process.ProcessorAffinity.ToInt64()) + "`r`n") } catch { }
    }
    if (-not $held -and -not $kept) {
        $mount = Get-WindowsImage -Mounted | Where-Object { $_.Path -like "$Space\*" -and $_.MountStatus -eq 'Ok' } | Select-Object -First 1
        $file = if ($mount) { Join-Path $mount.Path 'Windows\System32\drivers\etc\hosts' }
        if ($file -and (Test-Path -LiteralPath $file)) { $held = [IO.File]::Open($file, 'Open', 'Read', 'ReadWrite') }
    }
    if ($held -and -not $until -and (Get-CimInstance Win32_Process -Filter "Name = 'dism.exe'" | Where-Object CommandLine -match '/Unmount-')) { $until = (Get-Date).AddSeconds(20) }
    if ($until -and (Get-Date) -gt $until) { $held.Dispose(); $held = $until = $null; $kept = $true }
    Start-Sleep -Milliseconds 500
}
'@

Invoke-Part 'Montage tenu, un seul processeur' {
    $script = Join-Path $WorkDirectory 'veille.ps1'
    [IO.File]::WriteAllText($script, $watch, (New-Object System.Text.UTF8Encoding $true))
    Remove-Item -LiteralPath $seen, $log -ErrorAction SilentlyContinue
    $preset = Save-TestPreset 'entretien' ([ordered]@{
            schemaVersion = 1
            name = 'Entretien'
            registry = [ordered]@{ tweaks = @('system.disable-hibernation') }
            output = [ordered]@{ compression = 'recovery'; createIso = $false }
        })
    $holder = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$script`" -Space `"$space`" -Seen `"$seen`"" -WindowStyle Hidden -PassThru
    try { $null = Confirm-Program 'Construction ESD avec un processeur' @('build', $preset, '--source', $Image, '--index', "$Index", '--workspace', $space, '--processors', '1', '--yes', '--verbose', '--log', $log) }
    finally { if (-not $holder.HasExited) { Stop-Process -Id $holder.Id -Force } }
    Show-Build $space $false
    $line = Get-Content -LiteralPath $log -Encoding UTF8 | Where-Object { $_ -match "PID $($holder.Id)\)" } | Select-Object -First 1
    Confirm-That 'Programme qui tient le montage nommé au journal' { [bool]$line } "$line"
    $all = @(Get-Content -LiteralPath $seen | Group-Object)
    Confirm-None 'DISM sur un seul processeur' @($all | Where-Object { [Convert]::ToString([long]($_.Name -split ' ')[1], 2).Replace('0', '').Length -ne 1 } | ForEach-Object Name) $all.Count 'programme(s)'
}

if ($SafeOS) {
    Invoke-Part 'WinRE de cet ordinateur' {
        function Read-Recovery {
            $text = Invoke-Native (Join-Path $env:SystemRoot 'System32\ReAgentc.exe') @('/info')
            $folder = [regex]::Match($text, '\\\\\?\\GLOBALROOT\S+').Value
            $info = if ($folder) { Get-WindowsImage -ImagePath "$folder\Winre.wim" -Index 1 }
            [pscustomobject]@{ IsEnabled = [bool]$folder; Version = [version]$info.Version }
        }
        $before = Read-Recovery
        $preset = Save-TestPreset 'winre' ([ordered]@{
                schemaVersion = 1
                name = 'WinRE'
                updates = [ordered]@{ packages = @([ordered]@{ path = $SafeOS; kind = 'safeOS' }) }
                bootImage = [ordered]@{ serviceWinRE = $true }
            })
        $null = Confirm-Program 'Mise à jour de WinRE' @('host', 'updates', '--preset', $preset, '--workspace', $space, '--yes') @(0, 11)
        $after = Read-Recovery
        Confirm-That 'WinRE toujours actif' { $after.IsEnabled }
        Confirm-That 'WinRE plus récent' { $after.Version -gt $before.Version } "$($before.Version) -> $($after.Version)"
    }
}

Clear-Work @($space)
if (Save-Checks $ReportDirectory 'entretien') { exit 1 }
exit 0
