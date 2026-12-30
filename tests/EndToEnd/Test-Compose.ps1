<#
.SYNOPSIS
  Compose une image Windows à jour en une demande, la redemande, puis coupe et reprend la mise à jour d'une autre. Une ligne par contrôle.
.DESCRIPTION
  1. « ntlike compose build » part d'une ISO déjà sur le disque et rend une ISO à jour : install.wim, WinRE, boot.wim et programme
     d'installation. Le build et les paquets que NTLike annonce sont comparés à ceux que DISM lit dans l'ISO.
  2. La même demande avec --if-newer ne trouve rien à faire : code 0, image intacte.
  3. Une seconde composition, sans mise à jour, donne un install.wim ; un preset lui est ajouté, et sa mise à jour est tuée au milieu :
     l'image précédente reste identique, une autre construction est refusée, puis la même demande reprend et remplace l'image.
  Deux à trois heures sur deux processeurs ; une heure avec -Quick (estimations). 80 Go libres. Console administrateur.
  Code de sortie : 0, ou 1 après un échec.
.PARAMETER Quick
  Première composition limitée à la mise à jour de .NET (100 Mo).
.EXAMPLE
  .\Test-Compose.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_French_x64.iso -WorkDirectory D:\composition
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [int] $Index = 1,
    [string] $Language = 'fr-FR',
    [string] $WorkDirectory = 'D:\ntlike-composition',
    [string] $ReportDirectory = 'D:\ntlike\rapport',
    [switch] $Quick
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')
$workspace = Join-Path $WorkDirectory 'espace'
$mount = Join-Path $WorkDirectory 'montage'
$onlyDotNet = Join-Path $WorkDirectory 'dotnet.ntlike.json'
$lighter = Join-Path $WorkDirectory 'allege.ntlike.json'
$temporary = $workspace, $mount, $onlyDotNet, $lighter
$apps = 'Microsoft.WindowsCalculator', 'Microsoft.MicrosoftSolitaireCollection', 'Microsoft.BingWeather', 'Microsoft.WindowsAlarms', 'Microsoft.GetHelp'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory | Out-Null

function Get-ComposeArgument([string] $Name, [string[]] $More) { @('compose', 'build', $Name, '--workspace', $workspace) + $More }

# Réponse JSON d'une composition, gardée dans le rapport de l'essai.
function Invoke-Compose([string] $Label, [string] $Name, [string[]] $More) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $answer = Invoke-Program (Get-ComposeArgument $Name ($More + '--json'))
    [IO.File]::WriteAllText((Join-Path $ReportDirectory "composition-$Label.json"), $answer.Text, $script:Utf8)
    $result = $null
    try { $result = $answer.Text | ConvertFrom-Json } catch { Write-Host $answer.Text }
    if ($result.error) { Write-Host "$($result.error) $($result.detail)" }
    [pscustomobject]@{ Code = $answer.Code; Errors = $answer.Errors; Result = $result; Minutes = $clock.Elapsed.TotalMinutes }
}

# Fichier inchangé : taille, date et empreinte.
function Get-FileState([string] $File) {
    $item = Get-Item -LiteralPath $File
    '{0} {1:o} {2}' -f $item.Length, $item.LastWriteTimeUtc, (Get-FileHash -LiteralPath $File).Hash
}

# Paquets de mise à jour installés, ou à finir au premier démarrage, selon DISM.
function Get-UpdatePackage([string] $Path) {
    Get-WindowsPackage -Path $Path | Where-Object { $_.PackageName -like 'Package_for_*' -and "$($_.PackageState)" -in 'Installed', 'InstallPending' } | ForEach-Object PackageName
}

# Lance une composition et tue NTLike, lui seul, quelques secondes après le début de l'étape voulue.
function Stop-Compose([string] $Name, [string] $Step, [double] $Seconds) {
    $arguments = Get-ComposeArgument $Name @('--yes')
    Write-Host ('> ntlike {0}' -f ($arguments -join ' '))
    $log = Join-Path $ReportDirectory 'composition-coupure'
    $process = Start-Process -FilePath $Program -ArgumentList @($arguments | ForEach-Object { '"' + $_ + '"' }) -PassThru -NoNewWindow -RedirectStandardOutput "$log.txt" -RedirectStandardError "$log.erreurs.txt"
    # Sans cette lecture, le code de sortie n'est plus connu après la fin.
    $null = $process.Handle
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $since = $null
    while (-not $process.WaitForExit(300)) {
        if ($clock.Elapsed.TotalMinutes -gt 40) { Stop-Process -Id $process.Id -Force; $process.WaitForExit(); throw "étape $Step jamais atteinte" }
        # Le programme remplace ce fichier : la lecture suivante sera la bonne.
        try { $journal = Get-Journal $workspace } catch { continue }
        if (-not $journal -or $journal.processId -ne $process.Id) { continue }
        $running = "$($journal.steps | Where-Object state -eq 'running' | Select-Object -First 1 | ForEach-Object id)"
        if ($running -notmatch $Step) { continue }
        if (-not $since) { $since = Get-Date }
        if (((Get-Date) - $since).TotalSeconds -ge $Seconds) {
            Stop-Process -Id $process.Id -Force
            $process.WaitForExit()
            Write-Host ('Tué après {0:N1} min, pendant {1}' -f $clock.Elapsed.TotalMinutes, $running)
            return Get-Journal $workspace
        }
    }
    Get-Content -LiteralPath "$log.txt", "$log.erreurs.txt" -Tail 40 -Encoding UTF8 | Write-Host
    throw "mise à jour finie avant la coupure, code $($process.ExitCode)"
}

$script:first = $script:second = $script:stopped = $null
$script:state = $script:stateBefore = ''
try {
    Clear-Work $temporary
    if ($Image -match '^https://') {
        $local = Join-Path $WorkDirectory 'source.iso'
        Save-Download $Image $local
        $Image = $local
    }
    Assert-Input
    [IO.File]::WriteAllText($onlyDotNet, ([ordered]@{ schemaVersion = 1; name = 'Point NET'; updates = [ordered]@{ online = [ordered]@{ kinds = @('dotNet') } } } | ConvertTo-Json -Depth 5), $script:Utf8)
    [IO.File]::WriteAllText($lighter, ([ordered]@{ schemaVersion = 1; name = 'Allégé'; components = [ordered]@{ removeAppx = $apps } } | ConvertTo-Json -Depth 5), $script:Utf8)

    Invoke-Part 'Image à jour en une demande' {
        $choices = @('--source', $Image, '--edition', "$Index", '--language', $Language, '--yes') + $(if ($Quick) { @('--preset', $onlyDotNet) } else { @() })
        $check = Invoke-Program (Get-ComposeArgument 'À jour' ($choices + '--what-if', '--json'))
        $planned = $check.Text | ConvertFrom-Json
        Confirm-Equal 'Simulation' '0 planned' "$($check.Code) $($planned.state)"
        Confirm-That 'Taille, place et durée dites avant' { $planned.downloadBytes -gt 0 -and $planned.diskBytes -gt 0 -and $planned.durationSeconds -gt 0 } `
            ('{0:N1} Go à recevoir, {1:N0} Go de place, {2:N0} min' -f ($planned.downloadBytes / 1GB), ($planned.diskBytes / 1GB), ($planned.durationSeconds / 60))
        $answer = Invoke-Compose 'premiere' 'À jour' $choices
        Show-Build $workspace ($answer.Code -ne 0)
        Confirm-Equal 'Composition construite' '0 built' "$($answer.Code) $($answer.Result.state)"
        if ($answer.Code -ne 0) { return }
        Write-Host ('Durée : {0:N0} min, {1:N0} annoncées' -f $answer.Minutes, ($planned.durationSeconds / 60))
        $script:first = $answer.Result
        $script:state = Get-FileState $script:first.image
        Confirm-That 'Rapport à côté de l''image' { Test-Path -LiteralPath $script:first.report } $script:first.report
        Confirm-Equal 'Aucune image montée' '' (@(Get-MountUnder $workspace | ForEach-Object Path) -join ', ')
    }

    Invoke-Part 'ISO relue par DISM' -Possible ($null -ne $script:first) {
        $kept = (Invoke-Program @('compose', 'show', 'À jour', '--workspace', $workspace, '--json')).Text | ConvertFrom-Json
        # Nom des paquets que chaque type laisse dans install.wim ; WinRE et le programme d'installation sont l'affaire de Test-Updates.ps1.
        $revision = "$($script:first.version)".Split('.')[-1]
        $wanted = @(foreach ($update in $kept.updates) {
            Write-Host "  annoncée : $($update.kind) | $($update.name)"
            switch ($update.kind) { 'dotNet' { 'Package_for_DotNetRollup*' } 'cumulative' { "Package_for_RollupFix~*.$revision.*" } }
        })
        Confirm-That 'Mises à jour annoncées dans install.wim' { $wanted.Count -gt 0 } "$($wanted.Count) sur $(@($kept.updates).Count)"
        $copy = Join-Path $WorkDirectory 'montage\install.wim'
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $copy) | Out-Null
        $disk = Mount-DiskImage -ImagePath $script:first.image -PassThru
        try {
            $drive = "$(($disk | Get-Volume).DriveLetter):\"
            Confirm-That 'Une seule édition' { @(Get-WindowsImage -ImagePath (Join-Path $drive 'sources\install.wim')).Count -eq 1 }
            [IO.File]::Copy((Join-Path $drive 'sources\install.wim'), $copy, $true)
            [IO.File]::SetAttributes($copy, 'Normal')
            Confirm-That 'Démarrage BIOS et UEFI' { (Test-Path -LiteralPath (Join-Path $drive 'boot\etfsboot.com')) -and (Test-Path -LiteralPath (Join-Path $drive 'efi\boot\bootx64.efi')) }
        }
        finally { $null = Dismount-DiskImage -ImagePath $script:first.image }
        $information = Get-WindowsImage -ImagePath $copy -Index 1
        Confirm-Equal 'Build annoncé, comme DISM le donne' "$(([Version]$information.Version).Build).$($information.SPBuild)" $script:first.version
        $folder = Join-Path $mount 'windows'
        Mount-Install $copy 1 $folder -ReadOnly
        try {
            $present = @(Get-UpdatePackage $folder)
            $present | ForEach-Object { Write-Host "  $_" }
            Confirm-None 'Mises à jour annoncées, présentes selon DISM' @($wanted | Where-Object { -not ($present -like $_) }) $wanted.Count 'mise(s) à jour'
        }
        finally { Dismount-Install }
    }

    Invoke-Part 'Rien de nouveau' -Possible ($null -ne $script:first) {
        $answer = Invoke-Compose 'rien' 'À jour' @('--if-newer')
        Confirm-Equal 'Demande sans nouveauté' '0 nothingToDo' "$($answer.Code) $($answer.Result.state)"
        if ($answer.Result.reasons) { Write-Host ($answer.Result.reasons -join ' ; ') }
        Confirm-That 'Image intacte' { (Get-FileState $script:first.image) -eq $script:state } ('{0:N1} min' -f $answer.Minutes)
        $check = Invoke-Program @('compose', 'check', 'À jour', '--workspace', $workspace, '--json')
        Confirm-Equal '« compose check » dit la même chose' '0 False' "$($check.Code) $(($check.Text | ConvertFrom-Json).needed)"
    }

    Invoke-Part 'Mise à jour coupée' {
        $answer = Invoke-Compose 'seconde' 'Coupée' @('--source', $Image, '--edition', "$Index", '--language', $Language, '--updates', 'none', '--format', 'wim', '--yes')
        Show-Build $workspace ($answer.Code -ne 0)
        Confirm-Equal 'Image telle que publiée' '0 built' "$($answer.Code) $($answer.Result.state)"
        if ($answer.Code -ne 0) { return }
        $script:second = $answer.Result
        $script:stateBefore = Get-FileState $script:second.image
        Confirm-Equal 'Preset ajouté' 0 (Invoke-Program @('compose', 'set', 'Coupée', '--preset', $lighter, '--workspace', $workspace)).Code
        $script:stopped = Stop-Compose 'Coupée' ':appx-remove:' 3
        Confirm-Equal 'État au journal' 'running' $script:stopped.state
        Confirm-That 'Image précédente intacte après la coupure' { (Get-FileState $script:second.image) -eq $script:stateBefore } $script:second.image
        $other = Invoke-Compose 'refusee' 'Autre' @('--source', $Image, '--edition', "$Index", '--updates', 'none', '--yes')
        Confirm-Equal 'Autre construction refusée' 'refused' $other.Result.state
        Confirm-That 'Code de refus' { $other.Code -ne 0 } "$($other.Code)"
    }

    Invoke-Part 'Mise à jour reprise' -Possible ($null -ne $script:stopped) {
        $answer = Invoke-Compose 'reprise' 'Coupée' @('--if-newer')
        Show-Build $workspace ($answer.Code -ne 0)
        Confirm-Equal 'Mise à jour finie' '0 built' "$($answer.Code) $($answer.Result.state)"
        $journal = Get-Journal $workspace
        Confirm-Equal 'Même construction, reprise une fois' "$($script:stopped.id) succeeded 1" "$($journal.id) $($journal.state) $(@($journal.resumed).Count)"
        Confirm-Equal 'Aucune image montée' '' (@(Get-MountUnder $workspace | ForEach-Object Path) -join ', ')
        if ($answer.Code -ne 0) { return }
        Confirm-That 'Image remplacée à la même place' { $answer.Result.image -eq $script:second.image -and (Get-FileState $script:second.image) -ne $script:stateBefore } $answer.Result.image
        Confirm-That 'Dossier de travail effacé' { -not (Test-Path -LiteralPath "$($script:second.image).nouveau") }
        $folder = Join-Path $mount 'reprise'
        Mount-Install $script:second.image 1 $folder -ReadOnly
        try {
            $left = @(Get-AppxProvisionedPackage -Path $folder | ForEach-Object DisplayName)
            Confirm-None 'Applications du preset retirées' @($apps | Where-Object { $left -contains $_ }) $apps.Count 'applications'
        }
        finally { Dismount-Install }
        $again = Invoke-Compose 'reprise-rien' 'Coupée' @('--if-newer')
        Confirm-Equal 'Puis plus rien à faire' '0 nothingToDo' "$($again.Code) $($again.Result.state)"
    }
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally { Clear-Work $temporary }
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'composition'))
