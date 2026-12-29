<#
.SYNOPSIS
  Coupe trois fois une construction Windows réelle, l'abandonne, la reprend, et compare l'image à celle d'une construction d'une traite.
.DESCRIPTION
  1. NTLike est tué pendant que DISM retire une application : les programmes qu'il a lancés s'arrêtent avec lui, une nouvelle construction
     est refusée, puis « ntlike image cleanup » ne laisse ni image montée, ni ruche chargée.
  2. La même construction, dans le même espace de travail, est tuée pendant que DISM ajoute .NET 3.5, reprise, tuée pendant l'inventaire
     final, puis reprise jusqu'au bout. L'image est comparée sans NTLike à celle de la référence : fichiers, services, applications, paquets.
  Une demi-heure ; un quart d'heure de plus s'il faut construire la référence. Deux fois et demie la taille de l'ISO. Console administrateur.
  Code de sortie : 0, ou 1 après un échec.
.PARAMETER Reference
  Dossier écrit par Test-Protection.ps1 -Reference. Absent : la référence est construite ici, et gardée dans le dossier de travail, sous
  « reference ». Incomplet : rien n'est comparé.
.PARAMETER Quick
  Première partie seulement : six minutes.
.EXAMPLE
  .\Test-Resume.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_French_x64.iso -WorkDirectory D:\reprise
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [int] $Index = 1,
    [string] $WorkDirectory = 'D:\ntlike-reprise',
    [string] $ReportDirectory = 'D:\ntlike\rapport',
    [string] $Reference,
    [switch] $Quick
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')
$workspace = Join-Path $WorkDirectory 'espace'
$mount = Join-Path $WorkDirectory 'montage'
$content = Join-Path $WorkDirectory 'contenu'
$preset = Join-Path $WorkDirectory 'reprise.ntlike.json'
$temporary = 'espace', 'espace-2', 'espace-reference', 'montage', 'contenu', 'reprise.ntlike.json' | ForEach-Object { Join-Path $WorkDirectory $_ }
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory | Out-Null

function Get-BuildArgument([string] $Folder, [switch] $Resume) {
    @('build', $preset, '--source', $Image, '--index', "$Index", '--workspace', $Folder, '--yes') + $(if ($Resume) { @('--resume') } else { @() })
}

# Heure de début d'une étape : la même après une reprise si l'étape n'a pas été refaite.
function Get-StepStart($Journal, [string] $Step) {
    $started = $Journal.steps | Where-Object id -match $Step | Select-Object -First 1 | ForEach-Object started
    if ($started -is [DateTime]) { $started.ToString('o') } else { "$started" }
}

# Programmes DISM lancés depuis ce moment, et depuis assez longtemps.
function Find-Dism([DateTime] $Since, [double] $Seconds) {
    Get-Process -Name 'dism' -ErrorAction SilentlyContinue | Where-Object { try { $_.StartTime -ge $Since -and ((Get-Date) - $_.StartTime).TotalSeconds -ge $Seconds } catch { $false } }
}

# Programmes lancés par un autre, puis par ceux-là, dans un relevé de Win32_Process. Windows réemploie les numéros : un programme n'est jamais
# plus ancien que celui qui l'a lancé.
function Get-Descendant($All, [int] $Id, [DateTime] $Since) {
    $family = @([pscustomobject]@{ ProcessId = $Id; CreationDate = $Since })
    for ($i = 0; $i -lt $family.Count; $i++) {
        $parent = $family[$i]
        foreach ($child in $All | Where-Object { $_.ParentProcessId -eq $parent.ProcessId -and $_.CreationDate -ge $parent.CreationDate -and $family.ProcessId -notcontains $_.ProcessId }) {
            $family += $child
            $child
        }
    }
}

# Construit, et tue NTLike, lui seul, pendant l'étape voulue : quand DISM exécute la commande donnée, ou au bout de quelques secondes d'étape.
# Une étape finie trop vite est suivie d'une coupure quand même : la suite de l'essai en a besoin. Rend le journal laissé par la coupure.
function Stop-Build([int] $Number, [string] $Step, [string] $Command, [double] $Seconds, [switch] $Resume) {
    $label = "Coupure $Number"
    $log = Join-Path $ReportDirectory "reprise-coupure-$Number"
    $arguments = Get-BuildArgument $workspace -Resume:$Resume
    Write-Host ('> ntlike {0}' -f ($arguments -join ' '))
    $begun = Get-Date
    $process = Start-Process -FilePath $Program -ArgumentList @($arguments | ForEach-Object { '"' + $_ + '"' }) -PassThru -NoNewWindow -RedirectStandardOutput "$log.txt" -RedirectStandardError "$log.erreurs.txt"
    # Sans cette lecture, le code de sortie n'est plus connu après la fin.
    $null = $process.Handle
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $current = ''; $read = [DateTime]::MinValue; $since = $begun; $reached = $cut = $false; $examined = @()
    try {
        # Le premier appel est long, et le moment de la coupure compte.
        $all = @(Get-CimInstance Win32_Process)
        while (-not $cut -and -not $process.WaitForExit(200)) {
            if ($clock.Elapsed.TotalMinutes -gt 30) { throw "$label : construction trop longue, arrêtée pendant « $current »" }
            $file = Get-JournalFile $workspace
            if ($file -and $file.LastWriteTimeUtc -ne $read) {
                # Le programme remplace ce fichier : la lecture suivante sera la bonne.
                try { $journal = Get-Journal $workspace } catch { continue }
                $read = $file.LastWriteTimeUtc
                if ($journal.processId -ne $process.Id) { continue }
                $running = "$($journal.steps | Where-Object state -eq 'running' | Select-Object -First 1 | ForEach-Object id)"
                if ($running -ne $current) { $current = $running; $since = Get-Date }
            }
            if ($current -notmatch $Step) { if ($reached) { break } else { continue } }
            $reached = $true
            if (-not $Command) { $cut = ((Get-Date) - $since).TotalSeconds -ge $Seconds; continue }
            foreach ($dism in Find-Dism $begun $Seconds | Where-Object { $examined -notcontains $_.Id }) {
                $examined += $dism.Id
                $all = @(Get-CimInstance Win32_Process)
                if ("$($all | Where-Object ProcessId -eq $dism.Id | ForEach-Object CommandLine)" -match $Command) { $cut = $true }
            }
        }
    }
    catch {
        # La suite de l'essai se sert du même espace de travail.
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        $process.WaitForExit()
        throw
    }
    if ($process.HasExited) {
        Add-Check "$label : construction coupée" 'ECHEC' "terminée avant, code $($process.ExitCode)"
        foreach ($name in "$log.txt", "$log.erreurs.txt") { Get-Content -LiteralPath $name -Tail 40 -Encoding UTF8 | Write-Host }
        Show-Build $workspace $true
        return
    }

    if (-not ($cut -and $Command)) { $all = @(Get-CimInstance Win32_Process) }
    Stop-Process -Id $process.Id -Force
    $process.WaitForExit()
    $children = @(Get-Descendant $all $process.Id $begun | Where-Object Name -notmatch '^conhost')
    foreach ($attempt in 1..20) {
        $alive = @($children | Where-Object { Get-Process -Id $_.ProcessId -ErrorAction SilentlyContinue })
        if (-not $alive) { break }
        Start-Sleep -Milliseconds 500
    }
    $journal = Get-Journal $workspace
    $running = $journal.steps | Where-Object state -eq 'running' | Select-Object -First 1
    Write-Host ('Tué après {0:N1} min, pendant « {1} ». Programmes lancés : {2}' -f $clock.Elapsed.TotalMinutes, $running.title, (@($children | ForEach-Object Name) -join ', '))
    # Une étape manquée ne dit rien contre NTLike : la suite est jugée quand même.
    if ($journal.state -eq 'running' -and "$($running.id)" -notmatch $Step) { Add-Check "$label : coupée au moment voulu" 'IGNORE' "étape finie trop vite, coupée pendant $($running.id)" }
    else { Confirm-That "$label : coupée au moment voulu" { $journal.state -eq 'running' } "$($running.id), état « $($journal.state) »" }
    if ($cut -and $Command) { Confirm-None "$label : les programmes lancés s'arrêtent avec NTLike" @($alive | ForEach-Object Name) $children.Count 'programmes' }
    foreach ($child in $alive) { Stop-Process -Id $child.ProcessId -Force -ErrorAction SilentlyContinue }
    $images = @(Get-MountUnder $workspace)
    Confirm-That "$label : image restée montée" { $images.Count -eq 1 } (@($images | ForEach-Object { "$($_.Path), $($_.MountStatus)" }) -join ' ; ')
    Write-Host "Ruches restées chargées : $(@(Get-HiveUnder $workspace) -join ', ')"
    $journal
}

# Après un abandon ou une fin normale, Windows ne doit plus rien tenir dans l'espace de travail.
function Confirm-Released([string] $When) {
    Confirm-Equal "$When : aucune image montée" '' (@(Get-MountUnder $workspace | ForEach-Object Path) -join ', ')
    Confirm-Equal "$When : aucune ruche chargée" '' (@(Get-HiveUnder $workspace) -join ', ')
}

$script:cut = $script:last = $script:finished = $null
$script:released = $false
try {
    # Un essai arrêté avant la fin a pu laisser une image montée.
    Clear-Work $temporary
    if ($Image -match '^https://') {
        $local = Join-Path $WorkDirectory 'source.iso'
        Save-Download $Image $local
        $Image = $local
    }
    Assert-Input

    $files = 'preset.ntlike.json', 'rapport.json', 'fichiers.txt', 'services.txt', 'applications.txt', 'dism.txt'
    $comparable = -not $Quick
    if ($Reference) { $comparable = $comparable -and -not @($files | Where-Object { -not (Test-Path -LiteralPath (Join-Path $Reference $_)) }) }
    if ($Reference -and $comparable) { Copy-Item -LiteralPath (Join-Path $Reference 'preset.ntlike.json') -Destination $preset -Force }
    else {
        [IO.File]::WriteAllText($preset, ([ordered]@{
            schemaVersion = 1; name = 'Reprise'
            components = [ordered]@{
                removeAppx = @('Microsoft.WindowsCalculator', 'Microsoft.MicrosoftSolitaireCollection', 'Microsoft.BingWeather', 'Microsoft.WindowsAlarms', 'Microsoft.GetHelp')
                removeCapabilities = @('Microsoft.Windows.PowerShell.ISE*'); disableFeatures = @('WorkFolders-Client'); cleanApps = $true
            }
            services = [ordered]@{ remove = @('MapsBroker') }
            features = [ordered]@{ enableFeatures = @('NetFx3'); featureSource = '{media}\sources\sxs' }
            output = [ordered]@{ rebuildImage = $false; createIso = $false }
        } | ConvertTo-Json -Depth 6), $script:Utf8)
    }
    Confirm-Equal 'ntlike validate' 0 (Invoke-Logged $Program @('validate', $preset, '--source', $Image, '--index', "$Index", '--workspace', $workspace))

    if ($comparable -and -not $Reference) {
        $Reference = Join-Path $WorkDirectory 'reference'
        Invoke-Part 'Référence, sans coupure' {
            $script:comparable = $false
            $other = Join-Path $WorkDirectory 'espace-reference'
            $code = Invoke-Logged $Program (Get-BuildArgument $other)
            Show-Build $other ($code -ne 0)
            Confirm-Equal 'Référence construite' 0 $code
            Mount-Install (Get-BuiltImage $other) $Index $mount -ReadOnly
            Save-Reference (Read-ImageContent $mount) $mount $preset $other $Reference
            Clear-Work $other, $mount
            $script:comparable = $true
        }
    }

    Invoke-Part 'Coupure et abandon' {
        $journal = Stop-Build 1 ':appx-remove:' '/Remove-ProvisionedAppxPackage' 1.5
        if (-not $journal) { return }
        $answer = Invoke-Program (Get-BuildArgument $workspace)
        Confirm-Equal 'Nouvelle construction refusée' '2 NTL-EXEC-009' "$($answer.Code) $([regex]::Match($answer.Errors, 'NTL-EXEC-\d+').Value)"
        Confirm-Equal 'Construction interrompue laissée telle quelle' "$($journal.id) running" "$((Get-Journal $workspace).id) $((Get-Journal $workspace).state)"
        $answer = Invoke-Program @('image', 'cleanup', '--workspace', $workspace)
        Write-Host $answer.Text
        if ($answer.Code -ne 0) { Show-DismError (Join-Path $workspace 'Logs\dism.log') }
        Confirm-Equal 'Code de « ntlike image cleanup »' 0 $answer.Code
        Confirm-Released 'Abandon'
        Confirm-Equal 'État au journal' 'abandoned' (Get-Journal $workspace).state
        $script:released = -not (Get-MountUnder $workspace)
    }

    if (-not $Quick) {
        Invoke-Part 'Coupure pendant une commande DISM' {
            # Une construction abandonnée laisse son espace de travail utilisable : le support déjà extrait n'est pas recopié.
            if (-not $script:released) { $script:workspace = Join-Path $WorkDirectory 'espace-2' }
            $script:cut = Stop-Build 2 ':feature-enable:' '/Enable-Feature' 5
        }
        Invoke-Part "Reprise coupée pendant l'inventaire" -Possible ($null -ne $script:cut) {
            $script:last = Stop-Build 3 ':inventory-after:' '' 3 -Resume
            if (-not $script:last) { return }
            $same = foreach ($step in ':media.extract:', ':mount:') { (Get-StepStart $script:last $step) -eq (Get-StepStart $script:cut $step) }
            Confirm-Equal 'Support extrait gardé, image montée de nouveau' 'True False' "$same"
        }
        Invoke-Part "Reprise jusqu'au bout" -Possible ($null -ne $script:last) {
            $code = Invoke-Logged $Program (Get-BuildArgument $workspace -Resume) -LogFile (Join-Path $ReportDirectory 'reprise-fin.txt')
            Show-Build $workspace ($code -ne 0)
            Confirm-Equal 'Construction finie' 0 $code
            $journal = Get-Journal $workspace
            Confirm-Equal 'État au journal et reprises' "$($script:cut.id) succeeded 2" "$($journal.id) $($journal.state) $(@($journal.resumed).Count)"
            Confirm-That 'Temps gardé des reprises' { $journal.keptSeconds -gt 0 } ('{0:N0} s sur {1:N0} s' -f $journal.keptSeconds, $journal.seconds)
            Confirm-That 'Image gardée montée pour finir' { (Get-StepStart $journal ':feature-enable:') -eq (Get-StepStart $script:last ':feature-enable:') } (Get-StepStart $journal ':feature-enable:')
            Confirm-Released 'Fin'
            if ($code -eq 0) { $script:finished = $journal }
        }
        Invoke-Part 'Image reprise' -Possible ($null -ne $script:finished) {
            Mount-Install (Get-BuiltImage $workspace) $Index $mount -ReadOnly
            $actual = Read-ImageContent $mount
            Confirm-Equal "Identité de la construction dans l'image" $script:finished.id (Get-BuildIdentity $mount)
            $wanted = [IO.File]::ReadAllText($preset, $script:Utf8) | ConvertFrom-Json
            $apps = @($wanted.components.removeAppx)
            Confirm-None 'Applications retirées' @($apps | Where-Object { $actual.Apps.DisplayName -contains $_ }) $apps.Count 'applications'
            $features = @($wanted.features.enableFeatures)
            $enabled = @($actual.Features | Where-Object { "$($_.State)" -match '^Enable' } | ForEach-Object FeatureName)
            Confirm-None 'Fonctionnalités activées' @($features | Where-Object { $enabled -notcontains $_ }) $features.Count ($features -join ', ')
            if (-not $comparable) { Add-Check "Comparaison avec une construction d'une traite" 'IGNORE' "pas de référence complète : $Reference"; return }
            Save-ImageContent $actual $mount $content
            Compare-ImageContent $Reference $content
            $report = Join-Path $workspace "Constructions\$($script:finished.id)\rapport.json"
            $answer = Invoke-Program @('report', 'compare', (Join-Path $Reference 'rapport.json'), $report, '--json')
            Confirm-Equal 'Code de « ntlike report compare »' 0 $answer.Code
            $result = $answer.Text | ConvertFrom-Json
            $wrong = @($result.entries) + @($result.images | ForEach-Object differences) | Where-Object { $_ } | ForEach-Object { $_ | ConvertTo-Json -Compress -Depth 5 }
            Confirm-None "Mêmes lignes dans les deux rapports, mêmes changements dans l'image" $wrong @($result.images).Count 'image comparée'
        }
    }
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally { Clear-Work $temporary }
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'reprise'))
