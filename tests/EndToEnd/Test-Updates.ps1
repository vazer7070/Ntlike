<#
.SYNOPSIS
  Essaie les mises à jour sur une vraie image : présence lue, intégration, second passage, nettoyage laissé au poste. Une ligne par contrôle.
.DESCRIPTION
  1. Compare les mises à jour que « ntlike updates list --mount » lit dans l'édition avec celles de DISM.
  2. Intègre les paquets du dossier -Updates (ou ceux que -Download fait télécharger par NTLike), puis relit l'image avec DISM : ce qui a été
     ajouté doit y être, et le rapport doit le dire.
  3. Construit une seconde fois à partir de l'image obtenue : tout doit être « déjà présent », sans rien changer.
  4. Enregistre sur cet ordinateur la tâche qui nettoie le magasin de composants, vérifie sa commande, puis la supprime.
  Vingt minutes sans paquet ; dix à quinze de plus par petit paquet, une heure avec une mise à jour cumulative. Console administrateur.
  « ntlike updates list » interroge le catalogue Microsoft Update. Code de sortie : 0, ou 1 après un échec.
.PARAMETER Image
  ISO de Windows.
.PARAMETER Updates
  Dossier de mises à jour (.msu, .cab). Vide sans -Download : l'intégration est ignorée.
.PARAMETER Download
  Types à télécharger dans ce dossier, s'ils manquent à l'image : dotNet (70 Mo), safeOS, setupDynamicUpdate, cumulative (plusieurs Go).
.PARAMETER Defender
  Met aussi à jour Microsoft Defender dans l'image, avec le kit de Microsoft (téléchargé par NTLike).
.PARAMETER DefenderKit
  Ce kit, déjà téléchargé.
.PARAMETER RunResetBase
  Exécute vraiment la tâche sur cet ordinateur : ses mises à jour ne pourront plus être désinstallées. Machine jetable seulement.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [int] $Index = 1,
    [string] $WorkDirectory = 'D:\ntlike\mises-a-jour',
    [string] $ReportDirectory,
    [string] $Updates = (Join-Path $WorkDirectory 'paquets'),
    [ValidateSet('dotNet', 'safeOS', 'setupDynamicUpdate', 'cumulative')] [string[]] $Download = @(),
    [switch] $Defender,
    [string] $DefenderKit,
    [switch] $RunResetBase
)
. (Join-Path $PSScriptRoot 'Common.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$utf8 = New-Object System.Text.UTF8Encoding $false
$mount = Join-Path $WorkDirectory 'montage'
$scratch = Join-Path $WorkDirectory 'temporaire'
New-Item -ItemType Directory -Force -Path $mount, $scratch, $ReportDirectory, $Updates | Out-Null
$console = Join-Path $ReportDirectory 'mises-a-jour-construction.txt'
if (Test-Path -LiteralPath $console) { Remove-Item -LiteralPath $console -Force }
$script:mounted = $false
$taskPath = '\NTLike\'
$taskName = 'ResetBase'

# Lance ntlike et rend son code, sa sortie et ses messages, séparés.
function Invoke-Program([string[]] $Arguments) {
    Write-Host ('> ntlike {0}' -f ($Arguments -join ' '))
    $errorFile = Join-Path $scratch 'erreurs.txt'
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $lines = @(& $Program @Arguments 2> $errorFile)
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    [pscustomobject]@{
        Code = $code; Text = $lines -join [Environment]::NewLine
        Errors = "$(Get-Content -LiteralPath $errorFile -Raw -ErrorAction SilentlyContinue)".Trim()
    }
}

# Exécute un bloc avec une image montée en lecture seule.
function Use-Image([string] $File, [int] $ImageIndex, [scriptblock] $Action) {
    Mount-WindowsImage -ImagePath $File -Index $ImageIndex -Path $mount -ReadOnly | Out-Null
    $script:mounted = $true
    try { & $Action }
    finally {
        [GC]::Collect(); [GC]::WaitForPendingFinalizers()
        Dismount-WindowsImage -Path $mount -Discard | Out-Null
        $script:mounted = $false
    }
}

# Paquets de mise à jour installés, d'après DISM.
function Get-UpdatePackages {
    @(Get-WindowsPackage -Path $mount | Where-Object { $_.PackageState -eq 'Installed' -and $_.PackageName -match '^Package_(for|\d+_for)_' } | ForEach-Object PackageName | Sort-Object)
}

# Éléments d'une liste que l'autre n'a pas ; $true s'il n'en manque aucun.
function Compare-Expected([string[]] $Expected, [string[]] $Actual) {
    $missing = @($Expected | Where-Object { $Actual -notcontains $_ })
    if ($missing.Count -eq 0) { return $true }
    'manque : ' + (($missing | Select-Object -First 10) -join ', ')
}

# Construit et rend les lignes « mises à jour » du rapport.
function Invoke-Build([string] $Name, [string] $Source, [int] $SourceIndex, $Content, [string] $Workspace) {
    $preset = Join-Path $WorkDirectory "$Name.ntlike.json"
    [IO.File]::WriteAllText($preset, ($Content | ConvertTo-Json -Depth 8), $utf8)
    Copy-Item -LiteralPath $preset -Destination $ReportDirectory -Force
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $code = Invoke-Logged $Program @('build', $preset, '--source', $Source, '--index', "$SourceIndex", '--workspace', $Workspace, '--yes', '--verbose') -LogFile $console
    Add-Check $Name $(if ($code -eq 0) { 'OK' } else { 'ECHEC' }) ('code {0}, {1:N0} min' -f $code, $clock.Elapsed.TotalMinutes)
    $file = Get-ChildItem -LiteralPath $Workspace -Recurse -File -Filter '*.rapport.json' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $file) { throw "Pas de rapport dans $Workspace" }
    Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $ReportDirectory "$Name.rapport.json") -Force
    $report = [IO.File]::ReadAllText($file.FullName, $utf8) | ConvertFrom-Json
    $entries = @($report.sections | Where-Object id -eq 'updates' | ForEach-Object { $_.entries })
    foreach ($entry in $entries) { Write-Host ('  {0} | {1} | {2} | {3}' -f $entry.image, $entry.status, $entry.name, ("$($entry.detail)" -replace '\s*\n\s*', ' ; ')) }
    $entries
}

try {
    if (-not (Test-Path -LiteralPath $Image)) { throw "Image introuvable : $Image" }
    Write-Section 'Mises à jour déjà dans l''image'
    $wim = Join-Path $scratch 'install.wim'
    $disk = Mount-DiskImage -ImagePath $Image -PassThru
    try {
        $letter = ($disk | Get-Volume).DriveLetter
        $source = Get-ChildItem -LiteralPath "${letter}:\sources" -File | Where-Object Name -match '^install\.(wim|esd)$' | Select-Object -First 1
        if (-not $source) { throw "Pas d'install.wim ni d'install.esd dans $Image" }
        if (Test-Path -LiteralPath $wim) { Remove-Item -LiteralPath $wim -Force }
        Export-WindowsImage -SourceImagePath $source.FullName -SourceIndex $Index -DestinationImagePath $wim -CompressionType fast | Out-Null
        Copy-Item -LiteralPath "${letter}:\sources\boot.wim" -Destination (Join-Path $scratch 'boot.wim') -Force
        (Get-Item -LiteralPath (Join-Path $scratch 'boot.wim')).IsReadOnly = $false
    }
    finally { Dismount-DiskImage -ImagePath $Image | Out-Null }
    $before = Use-Image $wim 1 { Get-UpdatePackages }
    $answer = Invoke-Program @('updates', 'list', $wim, '--index', '1', '--mount', '--json')
    [IO.File]::WriteAllText((Join-Path $ReportDirectory 'mises-a-jour-lues.json'), $answer.Text, $utf8)
    $list = $answer.Text | ConvertFrom-Json
    $images = @($list.installed)
    Confirm-Equal 'Images lues (édition, WinRE, boot.wim)' 3 $images.Count
    Confirm-That 'Toutes les images sont lisibles' { $bad = @($images | Where-Object error | ForEach-Object { '{0} : {1}' -f $_.image, $_.error }); if ($bad.Count) { $bad -join ' ; ' } else { $true } }
    $read = @($images[0].updates | Where-Object state -eq 112 | ForEach-Object identity)
    Confirm-That "Paquets de l'édition, comme DISM les donne" { Compare-Expected $before $read } "$(@($before).Count) selon DISM, $($read.Count) selon NTLike"
    Confirm-That "Rien d'installé que DISM ne connaisse" { Compare-Expected $read $before }
    $revision = [int](Get-WindowsImage -ImagePath $wim -Index 1).SPBuild
    Confirm-That 'Révision de la mise à jour cumulative' { if ([int]$images[0].revision -eq $revision) { $true } else { "DISM : $revision, NTLike : $($images[0].revision)" } } "$revision"
    foreach ($item in $images) { Write-Host ('  {0} : {1}' -f $item.image, (@($item.updates | Where-Object state -eq 112 | ForEach-Object { '{0} {1}' -f $_.kind, $_.version }) -join ', ')) }
    Confirm-That 'Aucune image ne reste montée' { @(Get-WindowsImage -Mounted | Where-Object { $_.Path -match 'NTLike-' }).Count -eq 0 }
    foreach ($kind in $Download) {
        $wanted = $list.updates | Where-Object { $_.kind -eq $kind } | Select-Object -First 1
        if ($wanted.state -ne 'missing' -or -not $wanted.kb) { Add-Check "Téléchargement : $kind" 'IGNORE' "état : $($wanted.state)"; continue }
        $answer = Invoke-Program @('updates', 'get', "KB$($wanted.kb)", '--architecture', 'amd64', '--output', (Join-Path $Updates $kind), '--all')
        Add-Check "Téléchargement : $kind" $(if ($answer.Code -eq 0) { 'OK' } else { 'ECHEC' }) "KB$($wanted.kb) $($answer.Errors)"
    }

    Write-Section 'Intégration'
    $files = @(Get-ChildItem -LiteralPath $Updates -Recurse -File | Where-Object Extension -match '^\.(msu|cab)$')
    $content = [ordered]@{
        schemaVersion = 1
        name = 'Essai des mises a jour'
        updates = [ordered]@{ resetBaseAtFirstStart = $true; packages = @() }
        bootImage = [ordered]@{ serviceWinRE = $true }
        output = [ordered]@{ rebuildImage = $false; createIso = $false }
    }
    if ($files) { $content.updates.packages = @([ordered]@{ path = $Updates; recurse = $true; targets = 'install, winRE' }) }
    if ($Defender -or $DefenderKit) {
        $content.updates.defender = [ordered]@{ inImage = $true }
        if ($DefenderKit) { $content.updates.defender.kit = $DefenderKit }
    }
    $workspace = Join-Path $WorkDirectory 'espace'
    $first = @(Invoke-Build 'Premiere construction' $Image $Index $content $workspace)
    $added = @($first | Where-Object { $_.status -eq 'added' })
    $refused = @($first | Where-Object { $_.status -eq 'refused' -or $_.status -eq 'notFound' })
    Confirm-That 'Aucune mise à jour refusée ni manquante' { if ($refused.Count) { ($refused | ForEach-Object { '{0} : {1}' -f $_.name, $_.detail }) -join ' ; ' } else { $true } } "$($added.Count) ajout(s)"
    $built = Join-Path $workspace 'Media\sources\install.wim'
    if (-not (Test-Path -LiteralPath $built)) { throw "Pas d'image construite dans $workspace" }
    $hook = $null
    $after = Use-Image $built $Index {
        Get-UpdatePackages
        $scripts = Join-Path $mount 'Windows\Setup\NTLike'
        foreach ($file in Get-ChildItem -LiteralPath $scripts -Recurse -File -Filter '*.ps1') {
            foreach ($match in [regex]::Matches([IO.File]::ReadAllText($file.FullName), "FromBase64String\('([A-Za-z0-9+/=]{200,})'\)")) {
                $text = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($match.Groups[1].Value))
                if ($text -match "-TaskName 'ResetBase'") { $script:hook = $text }
            }
        }
        $script:definitions = @(Get-ChildItem -Path (Join-Path $mount 'ProgramData\Microsoft\Windows Defender\Definition Updates') -Recurse -File -Filter 'mpavdlta.vdm' -ErrorAction SilentlyContinue |
            ForEach-Object { [Diagnostics.FileVersionInfo]::GetVersionInfo($_.FullName).FileVersion })
    }
    $hook = $script:hook
    $new = @($after | Where-Object { $before -notcontains $_ })
    if ($files) {
        Add-Check 'Paquets ajoutés selon DISM' $(if ($new.Count) { 'OK' } else { 'ECHEC' }) ($new -join ', ')
        Confirm-That 'Le rapport nomme chaque fichier' { Compare-Expected @($files | Where-Object Name -match 'kb(\d+)' | ForEach-Object { if ($_.Name -match 'kb(\d+)') { $Matches[1] } } | Select-Object -Unique) @($first | ForEach-Object { if ("$($_.name) $($_.detail)" -match 'KB(\d+)') { $Matches[1] } }) }
        $content = $first | Where-Object { $_.name -eq "Contenu de l'image" -and $_.image -like 'install.wim*' } | Select-Object -Last 1
        Confirm-That 'Le rapport donne ce que l''image contient vraiment' { @($new | Where-Object { $version = ($_ -split '~')[-1]; "$($content.detail)" -notlike "*$version*" }).Count -eq 0 }
    }
    else { Add-Check 'Intégration' 'IGNORE' "aucun .msu ni .cab dans $Updates" }
    if ($Defender -or $DefenderKit) {
        $entry = $first | Where-Object name -eq 'Microsoft Defender' | Select-Object -Last 1
        Add-Check 'Microsoft Defender' $(if ($entry.status -eq 'added' -or $entry.status -eq 'info') { 'OK' } else { 'ECHEC' }) "$($entry.detail) ; dans l'image : $($script:definitions -join ', ')"
    }

    Write-Section 'Second passage sur la même image'
    if ($files) {
        # Une copie seule : le second essai ne touche pas au résultat du premier.
        $second = Join-Path $scratch 'second'
        New-Item -ItemType Directory -Force -Path $second | Out-Null
        Move-Item -LiteralPath $built -Destination (Join-Path $second 'install.wim') -Force
        Remove-Item -LiteralPath $workspace -Recurse -Force -ErrorAction SilentlyContinue
        $again = [ordered]@{ schemaVersion = 1; name = 'Second passage'; updates = [ordered]@{ packages = @([ordered]@{ path = $Updates; recurse = $true; targets = 'install' }) }; output = [ordered]@{ rebuildImage = $false; createIso = $false } }
        $workspace = Join-Path $WorkDirectory 'espace2'
        $entries = @(Invoke-Build 'Seconde construction' (Join-Path $second 'install.wim') $Index $again $workspace)
        Confirm-That 'Rien n''est ajouté une seconde fois' { $twice = @($entries | Where-Object status -eq 'added' | ForEach-Object name); if ($twice.Count) { $twice -join ', ' } else { $true } }
        Confirm-That 'Le rapport dit « Déjà présent »' { @($entries | Where-Object { "$($_.detail)" -like 'Déjà présent*' }).Count -gt 0 }
    }
    else { Add-Check 'Second passage' 'IGNORE' 'rien à intégrer' }

    Write-Section 'Nettoyage laissé au poste'
    if (-not $hook) { Add-Check 'Tâche de nettoyage dans l''image' 'ECHEC' 'extrait introuvable dans Windows\Setup\NTLike' }
    else {
        Add-Check 'Tâche de nettoyage dans l''image' 'OK'
        $file = Join-Path $scratch 'tache.ps1'
        [IO.File]::WriteAllText($file, "`$NtlikeLogDir = '$ReportDirectory'`r`n" + $hook, (New-Object System.Text.UTF8Encoding $true))
        Confirm-Equal 'Enregistrement de la tâche' 0 (Invoke-Logged "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $file))
        $task = Get-ScheduledTask -TaskPath $taskPath -TaskName $taskName
        $encoded = ($task.Actions[0].Arguments -split '-EncodedCommand ')[-1]
        $command = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($encoded))
        Confirm-That 'Commande de la tâche entière' { $command.TrimEnd().EndsWith('}') -and $command.Contains('/ResetBase') -and $command.Contains((Join-Path $ReportDirectory 'ResetBase.log')) } "$($task.Actions[0].Arguments.Length) caractères"
        Confirm-Equal 'Compte de la tâche' 'S-1-5-18' $((New-Object Security.Principal.NTAccount $task.Principal.UserId).Translate([Security.Principal.SecurityIdentifier]).Value)
        Confirm-Equal 'Déclencheurs (ouverture de session, démarrage)' 2 @($task.Triggers).Count
        if ($RunResetBase) {
            Start-ScheduledTask -TaskPath $taskPath -TaskName $taskName
            $limit = (Get-Date).AddMinutes(60)
            while ((Get-ScheduledTask -TaskPath $taskPath -TaskName $taskName -ErrorAction SilentlyContinue) -and (Get-Date) -lt $limit) { Start-Sleep -Seconds 10 }
            $log = Join-Path $ReportDirectory 'ResetBase.log'
            $text = "$(Get-Content -LiteralPath $log -Raw -Encoding UTF8 -ErrorAction SilentlyContinue)".Trim()
            Confirm-That 'Nettoyage mené au bout, tâche supprimée' { $text -match 'Terminé' -and -not (Get-ScheduledTask -TaskPath $taskPath -TaskName $taskName -ErrorAction SilentlyContinue) } ($text -replace '\r?\n', ' ; ')
        }
        else { Add-Check 'Exécution du nettoyage' 'IGNORE' 'sans -RunResetBase' }
    }
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally {
    if ($script:mounted) { try { Dismount-WindowsImage -Path $mount -Discard | Out-Null } catch { Add-Check "Démontage de l'image" 'ECHEC' $_.Exception.Message } }
    if (Get-ScheduledTask -TaskPath $taskPath -TaskName $taskName -ErrorAction SilentlyContinue) { Unregister-ScheduledTask -TaskPath $taskPath -TaskName $taskName -Confirm:$false }
    foreach ($item in @(Get-ChildItem -LiteralPath $scratch -Force -ErrorAction SilentlyContinue)) { Remove-Item -LiteralPath $item.FullName -Recurse -Force -ErrorAction SilentlyContinue }
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'mises-a-jour'))
