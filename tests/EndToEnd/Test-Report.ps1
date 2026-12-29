<#
.SYNOPSIS
  Rapport d'un vrai ordinateur : écrit, déposé dans un partage par le compte de l'ordinateur, rendu à FOG par chacun de ses clients.
.DESCRIPTION
  À lancer en administrateur depuis le dépôt : le script est celui que NTLike écrit dans l'image, écrit ici par un essai du projet, et
  tourne dans Windows PowerShell 5.1. Un partage et une tâche planifiée sont créés, puis retirés. -NoBuild : le projet est déjà compilé.
#>
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $ReportDirectory, [string] $Configuration = 'Debug', [switch] $NoBuild)
. (Join-Path $PSScriptRoot 'Common.ps1')
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$work = Join-Path $env:SystemDrive 'NTLike essai rapport'
$logs = Join-Path $work 'journaux'
$drop = Join-Path $work 'depot'
$share = 'NTLikeRapports$'
$task = 'NTLike essai rapport'
$script = Join-Path $work 'Report\Report.ps1'
$utf8Bom = New-Object System.Text.UTF8Encoding $true
$system = (New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18')).Translate([System.Security.Principal.NTAccount]).Value
$everyone = (New-Object System.Security.Principal.SecurityIdentifier('S-1-1-0')).Translate([System.Security.Principal.NTAccount]).Value

# Lance le script par SYSTEM. -Bits32 : comme le client FOG historique, un programme 32 bits.
function Invoke-Report([string] $Trigger, [switch] $Bits32, [string] $Before) {
    $folder = if ($Bits32) { 'SysWOW64' } else { 'System32' }
    $output = Join-Path $work 'sortie.txt'
    Remove-Item -LiteralPath $output, "$output.code" -Force -ErrorAction SilentlyContinue
    $call = Join-Path $work 'appel.cmd'
    $lines = @('@echo off', $Before, """%SystemRoot%\$folder\WindowsPowerShell\v1.0\powershell.exe"" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""$script"" -Trigger $Trigger > ""$output"" 2>&1", ">""$output.code"" echo %errorlevel%")
    [IO.File]::WriteAllLines($call, @($lines | Where-Object { $_ }), [Text.Encoding]::ASCII)
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\cmd.exe" -Argument "/d /c ""$call"""
    Register-ScheduledTask -TaskName $task -Action $action -User $system -RunLevel Highest -Force | Out-Null
    try {
        Start-ScheduledTask -TaskName $task
        while (-not (Test-Path -LiteralPath "$output.code") -and $clock.Elapsed.TotalMinutes -lt 4) { Start-Sleep -Milliseconds 300 }
        Start-Sleep -Milliseconds 300
    }
    finally { Unregister-ScheduledTask -TaskName $task -Confirm:$false }
    [pscustomobject]@{
        Code = "$(Get-Content -LiteralPath "$output.code" -ErrorAction SilentlyContinue)".Trim()
        Sortie = "$([IO.File]::ReadAllText($output))"
        Secondes = [Math]::Round($clock.Elapsed.TotalSeconds, 1)
    }
}
function Read-Report([string] $Path) { [IO.File]::ReadAllText($Path) | ConvertFrom-Json }

# Rapport contenu dans la sortie d'un snapin.
function ConvertFrom-Output([string] $Text) {
    if ($Text -notmatch 'NTLIKE-RAPPORT:1:([A-Za-z0-9+/=]+):FIN') { return $null }
    $stream = New-Object IO.Compression.GZipStream ([IO.MemoryStream]::new([Convert]::FromBase64String($Matches[1]))), ([IO.Compression.CompressionMode]::Decompress)
    ([IO.StreamReader]::new($stream, [Text.Encoding]::UTF8)).ReadToEnd() | ConvertFrom-Json
}

try {
    foreach ($folder in "$work\Report", "$work\State\Waiting", $logs, $drop) { New-Item -ItemType Directory -Force -Path $folder | Out-Null }
    New-SmbShare -Name $share -Path $drop -FullAccess $everyone -Temporary | Out-Null

    Write-Section 'Script de NTLike'
    $env:NTLIKE_WRITE_REPORT_SCRIPT = $work
    $env:NTLIKE_REPORT_SHARE = "\\$env:COMPUTERNAME\$share"
    $project = Join-Path $root 'tests/Ntlike.Core.Tests/Ntlike.Core.Tests.csproj'
    $code = Invoke-Logged 'dotnet' (@('test', $project, '--nologo', '-c', $Configuration, '--filter', 'FullyQualifiedName~ComputerReportPostSetupTests.Script_IsWrittenForTheEndToEndTest') + @(if ($NoBuild) { '--no-build' })) -Quiet
    if ($code -ne 0 -or -not (Test-Path -LiteralPath $script)) { throw "Script non écrit (code $code)." }

    # Fin de la phase système, comme la post-installation l'écrit ; une étape en attente et son fichier de secrets, jamais à lire.
    $secret = 'Essai-' + [Guid]::NewGuid().ToString('N')
    $now = Get-Date
    $phase = @{ script = 'PostSetup'; preset = 'Essai du rapport'; started = $now.AddMinutes(-3).ToString('o'); ended = $now.ToString('o'); exitCode = 0; aborted = $false; restartPending = $false; restarts = 1
        steps = @(@{ name = "Logiciel 1 : Logiciel d'essai"; status = 'Succeeded'; message = 'Code de sortie 0'; seconds = 12 }) }
    [IO.File]::WriteAllText("$logs\PostSetup.result.json", (ConvertTo-Json -InputObject $phase -Depth 5), $utf8Bom)
    [IO.File]::WriteAllText("$work\State\PostSetup.done", 'x')
    [IO.File]::WriteAllText("$work\State\Waiting\Join.ps1.secrets", $secret)

    Write-Section 'Rapport écrit'
    $run = Invoke-Report 'PostSetup'
    Confirm-Equal 'Code du rapport' 0 $run.Code
    Confirm-That 'Rapport écrit en moins de 45 secondes' { $run.Secondes -lt 45 } "$($run.Secondes) s"
    Get-Content -LiteralPath "$logs\Report.log" -Encoding UTF8 -ErrorAction SilentlyContinue | Write-Host
    $text = [IO.File]::ReadAllText("$logs\Report.json")
    Write-Host $text
    $report = $text | ConvertFrom-Json

    # Mêmes faits, lus autrement.
    $version = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $info = Get-ComputerInfo -Property CsModel, CsManufacturer, BiosFirmwareType, CsPartOfDomain
    Confirm-Equal 'Nom' $env:COMPUTERNAME $report.name.current
    Confirm-Equal 'Modèle' "$($info.CsManufacturer) $($info.CsModel)".Trim() "$($report.computer.manufacturer) $($report.computer.model)".Trim()
    Confirm-Equal 'Numéro de série' "$((Get-CimInstance Win32_BIOS).SerialNumber)".Trim() "$($report.computer.serial)".Trim()
    Confirm-Equal 'Édition' $version.EditionID $report.image.edition
    Confirm-That 'Version et révision' { if ("$($report.image.version)".EndsWith("$($version.CurrentBuildNumber).$($version.UBR)")) { $true } else { $report.image.version } } $report.image.version
    Confirm-Equal 'Domaine' $info.CsPartOfDomain $report.domain.joined
    Confirm-Equal 'Démarrage UEFI' ("$($info.BiosFirmwareType)" -eq 'Uefi') $report.start.uefi
    $macs = @(Get-NetAdapter -Physical | Where-Object MacAddress | ForEach-Object { $_.MacAddress -replace '-' })
    Confirm-That 'Adresses des cartes réseau' { $missing = @($macs | Where-Object { $_ -notin @($report.computer.addresses) }); if ($missing) { "absentes : $($missing -join ', ')" } else { $true } } ($macs -join ', ')
    $volume = Get-Volume -DriveLetter $env:SystemDrive[0]
    Confirm-That 'Place du disque' { [Math]::Abs([double]$report.disk.free - $volume.SizeRemaining) -lt 2GB -and [Math]::Abs([double]$report.disk.size - $volume.Size) -lt 1GB } ('{0:N1} Go libres' -f ($report.disk.free / 1GB))
    $devices = @(Get-PnpDevice -PresentOnly | Where-Object { $_.ConfigManagerErrorCode -notin 'CM_PROB_NONE', 'CM_PROB_DISABLED' -and "$($_.Problem)" -notin 'CM_PROB_NONE', 'CM_PROB_DISABLED' })
    Confirm-That 'Périphériques en défaut' { if (@($report.devices).Count -eq $devices.Count) { $true } else { "$(@($report.devices).Count) au rapport, $($devices.Count) selon Windows : $($devices.InstanceId -join ' ; ')" } } $devices.Count
    Confirm-That 'Logiciel du preset' { @($report.software | Where-Object { $_.name -eq "Logiciel d'essai" -and $_.state -eq 'Succeeded' }).Count -eq 1 }
    Confirm-That 'Verdict et raisons' { $report.verdict -in 'right', 'review' -and ($report.verdict -eq 'right' -or @($report.reasons).Count) } "$($report.verdict) $(@($report.reasons) -join ' ; ')"

    Write-Section 'Dossier partagé'
    $dropped = Join-Path $drop "$env:COMPUTERNAME.json"
    Confirm-That "Déposé par le compte de l'ordinateur" { if (Test-Path -LiteralPath $dropped) { (Read-Report $dropped).key -eq $report.key } else { 'absent' } }
    Confirm-Equal 'Un seul fichier dans le partage' 1 @(Get-ChildItem -LiteralPath $drop).Count

    Write-Section 'Snapin, client FOG 1.8'
    $run = Invoke-Report 'Snapin'
    Confirm-Equal 'Code du snapin' 0 $run.Code
    Confirm-That 'Sortie dans les 4096 octets gardés par FOG' { [Text.Encoding]::UTF8.GetByteCount($run.Sortie) -le 4096 } "$([Text.Encoding]::UTF8.GetByteCount($run.Sortie)) octets"
    Confirm-That 'Sortie relue' { (ConvertFrom-Output $run.Sortie).name.current -eq $env:COMPUTERNAME }

    Write-Section 'Snapin, client FOG historique'
    $listener = New-Object Net.HttpListener
    $listener.Prefixes.Add('http://127.0.0.1:18099/')
    $listener.Start()
    try {
        $wait = $listener.GetContextAsync()
        $run = Invoke-Report 'Snapin' -Bits32 -Before "set FOG_URL=http://127.0.0.1:18099/fog`r`nset FOG_SNAPIN_TASK_ID=42`r`nset FOG_MAC_ADDRESSES=02:15:5D:00:00:21"
        Confirm-Equal 'Code du snapin 32 bits' 0 $run.Code
        Confirm-That 'Rapport rendu à FOG' {
            if (-not $wait.IsCompleted) { return 'aucune demande reçue' }
            $context = $wait.Result
            $body = ([IO.StreamReader]::new($context.Request.InputStream)).ReadToEnd()
            $context.Response.Close()
            if ($context.Request.Url.PathAndQuery -notlike '/fog/service/snapins.checkin.php?taskid=42&exitcode=0&*') { return $context.Request.Url.PathAndQuery }
            (ConvertFrom-Output ([Net.WebUtility]::UrlDecode($body))).image.edition -eq $version.EditionID
        }
    }
    finally { $listener.Stop() }

    Write-Section 'Tâche'
    [void](Invoke-Report 'Register')
    Confirm-That 'Tâche du rapport : SYSTEM, démarrage, session, quart d''heure' { $found = Get-ScheduledTask -TaskPath '\NTLike\' -TaskName 'Report'; if ($found.Principal.UserId -in 'SYSTEM', $system -and @($found.Triggers).Count -eq 3) { $true } else { $found | Out-String } }
    # Une semaine plus tard : d'ici là, un périphérique en défaut garde la tâche.
    $stateFile = "$work\Report\Report.state.json"
    $state = Read-Report $stateFile
    $state.First = [DateTime]::UtcNow.AddDays(-8).Ticks
    [IO.File]::WriteAllText($stateFile, (ConvertTo-Json -InputObject $state), $utf8Bom)
    [void](Invoke-Report 'Task')
    Confirm-That 'Tâche retirée quand plus rien ne change' { -not (Get-ScheduledTask -TaskPath '\NTLike\' -TaskName 'Report' -ErrorAction SilentlyContinue) }
    Confirm-That 'Aucun secret dans ce que le rapport a écrit' {
        $found = @(Get-ChildItem -LiteralPath $logs, $drop, "$work\Report" -File -Recurse | Where-Object { [IO.File]::ReadAllText($_.FullName).Contains($secret) })
        if ($found) { $found.FullName -join ', ' } else { $true }
    }
}
catch { Add-Check 'Déroulement du contrôle du rapport' 'ECHEC' ("{0} ({1})" -f $_.Exception.Message, $_.InvocationInfo.PositionMessage) }
finally {
    Remove-SmbShare -Name $share -Force -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskPath '\NTLike\' -TaskName 'Report' -Confirm:$false -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'rapport'))
