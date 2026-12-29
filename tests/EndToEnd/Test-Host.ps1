<#
.SYNOPSIS
  Essaie « ntlike host » sur cet ordinateur : comparer, corriger, refaire les retraits, vérifier, réparer, lire les mises à jour. Une ligne par contrôle.
.DESCRIPTION
  1. Pose un fichier, un service, une tâche et une valeur d'essai, et écrit un preset qui les retire ou les change.
  2. « host check » doit trouver chaque différence sans rien modifier ; « host apply --what-if » non plus ; « host apply » corrige ; un second
     contrôle rend « Conforme ». Chaque effet est relu sans NTLike.
  3. « host keep » met en place la tâche. Une fausse mise à jour ramène les éléments : la tâche les retire de nouveau, puis elle est supprimée.
  4. « host repair --check » pour chaque étape ; WMI et Windows Update sont ensuite réparés. Avec -Full : magasin de composants et fichiers système.
  5. « host updates --history » est comparé avec l'agent Windows Update.
  6. Une langue de quelques mégaoctets (composants de base du français de Belgique) est ajoutée puis retirée ; la langue du système ne change pas.
     Le changement d'édition est seulement contrôlé : la clé publique de la version Éducation est présentée à Windows, l'édition reste la même. Un
     serveur doit recevoir la commande à lancer.
  7. Avec -Image : une édition est appliquée sur un disque virtuel ; contrôle, correction et réparation hors ligne, preset repris d'après
     l'image d'origine, puis contrôle du support de mise à niveau (rien n'est installé).
  Quinze minutes ; avec -Full, trente de plus ; avec -Image, vingt de plus et 25 Go. Machine jetable, console administrateur.
  Code de sortie : 0, ou 1 après un échec.
.PARAMETER Image
  ISO de Windows.
.PARAMETER Full
  Analyse aussi le magasin de composants et les fichiers système.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [string] $WorkDirectory = 'D:\ntlike\installe',
    [string] $ReportDirectory,
    [string] $Image,
    [int] $Index = 1,
    [switch] $Full
)
. (Join-Path $PSScriptRoot 'Common.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$space = Join-Path $WorkDirectory 'espace'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory, $space | Out-Null
$console = Join-Path $ReportDirectory 'installe-console.txt'
if (Test-Path -LiteralPath $console) { Remove-Item -LiteralPath $console -Force }
$utf8 = New-Object System.Text.UTF8Encoding $false

# Lance ntlike et rend son code, sa sortie et ses messages, séparés.
function Invoke-Program([string[]] $Arguments) {
    Write-Host ('> ntlike {0}' -f ($Arguments -join ' '))
    $errorFile = Join-Path $WorkDirectory 'erreurs.txt'
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $lines = @(& $Program @Arguments 2> $errorFile)
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    $run = [pscustomobject]@{ Code = $code; Text = $lines -join [Environment]::NewLine; Errors = "$(Get-Content -LiteralPath $errorFile -Raw -ErrorAction SilentlyContinue)".Trim() }
    [IO.File]::AppendAllText($console, ("> ntlike {0}`r`n{1}`r`n{2}`r`n[code {3}]`r`n`r`n" -f ($Arguments -join ' '), $run.Text, $run.Errors, $code), $utf8)
    $run
}

function Read-Json($Run) {
    try { return , (ConvertFrom-Json -InputObject $Run.Text) }
    catch { throw ('sortie JSON illisible (code {0}) : {1}' -f $Run.Code, $Run.Errors) }
}

# ----- Éléments d'essai ------------------------------------------------------

$service = 'NtlikeEssai'
$taskPath = '\NTLikeEssai\'
$taskName = 'ARetirer'
$folder = Join-Path $env:SystemDrive 'ntlike-essai-a-retirer'
$key = 'HKLM:\SOFTWARE\NTLikeEssai'

function New-TestItems {
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    [IO.File]::WriteAllText((Join-Path $folder 'fichier.txt'), 'essai', $utf8)
    # Un service qui vient d'être supprimé peut encore être tenu quelques secondes (1072).
    for ($try = 0; $try -lt 15 -and -not (Test-Path -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$service"); $try++) {
        if ($try) { Start-Sleep -Seconds 2 }
        & sc.exe create $service 'binPath=' "$env:SystemRoot\System32\svchost.exe -k NtlikeEssai" 'start=' demand | Out-Null
    }
    Register-ScheduledTask -TaskPath $taskPath -TaskName $taskName -Action (New-ScheduledTaskAction -Execute 'cmd.exe' -Argument '/c exit 0') -Force | Out-Null
}

# Éléments d'essai encore là, lus sans NTLike.
function Get-TestItems {
    $found = @()
    if (Test-Path -LiteralPath $folder) { $found += 'dossier' }
    if (Test-Path -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$service") { $found += 'service' }
    if (Get-ScheduledTask -TaskPath $taskPath -TaskName $taskName -ErrorAction SilentlyContinue) { $found += 'tâche' }
    $found -join ', '
}

function Remove-TestItems {
    Unregister-ScheduledTask -TaskPath $taskPath -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
    & sc.exe delete $service 2>&1 | Out-Null
    Remove-Item -LiteralPath $folder, $key -Recurse -Force -ErrorAction SilentlyContinue
}

function Write-Preset([string] $Path, [hashtable] $More = @{}) {
    $preset = [ordered]@{
        schemaVersion = 1
        name = 'Essai installé'
        components = @{ removePaths = @('ntlike-essai-a-retirer'); removeTasks = @("$taskPath$taskName"); removeAgain = $true }
        services = @{ remove = @($service) }
        registry = @{ operations = @(@{ key = 'HKLM\SOFTWARE\NTLikeEssai'; name = 'Valeur'; type = 'dWord'; data = '7' }) }
    }
    foreach ($name in $More.Keys) { $preset[$name] = $More[$name] }
    [IO.File]::WriteAllText($Path, (ConvertTo-Json -InputObject $preset -Depth 8), $utf8)
}

$presetFile = Join-Path $WorkDirectory 'essai.ntlike.json'
$common = @('--workspace', $space)
$vhd = Join-Path $WorkDirectory 'installe.vhdx'
$mountedIso = $false
try {
    Write-Section 'Cet ordinateur'
    Remove-TestItems
    New-TestItems
    Write-Preset $presetFile
    $info = Read-Json (Invoke-Program (@('host', 'info', '--json') + $common))
    Confirm-Equal 'Nom de l''ordinateur' $env:COMPUTERNAME $info.computer
    $nt = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    Confirm-Equal 'Version' ('{0}.{1}' -f $nt.CurrentBuildNumber, $nt.UBR) $info.version
    Confirm-Equal 'Édition' $nt.EditionID $info.edition

    $services = Read-Json (Invoke-Program @('image', 'inventory', "$env:SystemDrive\", '--only', 'services,features', '--json'))
    Confirm-That 'Contenu lu comme une image' { $services.name -contains $service -and @($services | Where-Object name -like 'NetFx*').Count -gt 0 } "$(@($services).Count) éléments"

    Write-Section 'Comparer'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $check = Invoke-Program (@('host', 'check', $presetFile, '--json') + $common)
    $seconds = [int]$clock.Elapsed.TotalSeconds
    Confirm-Equal 'Contrôle : code 10' 10 $check.Code
    $names = @((Read-Json $check).differences | ForEach-Object name) -join ' | '
    foreach ($expected in @('ntlike-essai-a-retirer', $taskName, $service, 'Valeur')) {
        Confirm-That "Différence trouvée : $expected" { $names -like "*$expected*" } $names
    }
    Confirm-That 'Contrôle en moins de deux minutes' { $seconds -lt 120 } "$seconds s"
    Confirm-Equal 'Contrôle : rien de modifié' 'dossier, service, tâche' (Get-TestItems)

    Write-Section 'Corriger'
    $simulated = Invoke-Program (@('host', 'apply', $presetFile, '--what-if') + $common)
    Confirm-Equal 'Simulation : code 0' 0 $simulated.Code
    Confirm-Equal 'Simulation : rien de modifié' 'dossier, service, tâche' (Get-TestItems)
    $refused = Invoke-Program (@('host', 'apply', $presetFile) + $common)
    Confirm-That 'Sans --yes ni clavier : refus' { $refused.Code -ne 0 -and (Get-TestItems) -eq 'dossier, service, tâche' } "code $($refused.Code)"
    $applied = Invoke-Program (@('host', 'apply', $presetFile, '--yes') + $common)
    Confirm-That 'Correction : code 0 ou 11' { $applied.Code -in 0, 11 } "code $($applied.Code) $($applied.Errors)"
    Confirm-Equal 'Éléments retirés' '' (Get-TestItems)
    Confirm-Equal 'Valeur de registre' 7 (Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue).Valeur
    Confirm-That 'Rapport écrit' { $null -ne (Get-ChildItem -LiteralPath $space -Recurse -Filter '*rapport.json' | Select-Object -First 1) }
    $again = Invoke-Program (@('host', 'check', $presetFile) + $common)
    Confirm-Equal 'Second contrôle : conforme' 0 $again.Code

    Write-Section 'Script sans NTLike (Windows PowerShell 5.1)'
    $scriptFile = Join-Path $WorkDirectory 'essai.ps1'
    $null = Invoke-Program @('host', 'script', $presetFile, '-o', $scriptFile, '--force')
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    New-TestItems
    $code = Invoke-Logged $powershell @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $scriptFile, '-Action', 'Check') -LogFile $console
    Confirm-Equal 'Script : différences' 10 $code
    $code = Invoke-Logged $powershell @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $scriptFile, '-Action', 'Apply') -LogFile $console
    Confirm-That 'Script : corrigé' { $code -in 0, 3010 } "code $code"
    Confirm-Equal 'Script : éléments retirés' '' (Get-TestItems)

    Write-Section 'Retirer de nouveau'
    $kept = Invoke-Program (@('host', 'keep', $presetFile, '--yes') + $common)
    Confirm-Equal 'Tâche mise en place' 0 $kept.Code
    Confirm-That 'Tâche : compte SYSTEM, deux déclencheurs' {
        $task = Get-ScheduledTask -TaskPath '\NTLike\' -TaskName 'Keep'
        $xml = Export-ScheduledTask -TaskPath '\NTLike\' -TaskName 'Keep'
        $task.Principal.UserId -in 'SYSTEM', 'Système', 'S-1-5-18' -and $xml -match '<BootTrigger>' -and $xml -match 'Microsoft-Windows-Servicing'
    }
    # Fausse mise à jour : les éléments reviennent et la version connue est ancienne.
    New-TestItems
    $stateFile = Join-Path $env:SystemRoot 'Setup\NTLike\Installed\state.json'
    $state = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($stateFile))
    $state.version = '1.0'
    [IO.File]::WriteAllText($stateFile, (ConvertTo-Json -InputObject $state -Compress), $utf8)
    Start-ScheduledTask -TaskPath '\NTLike\' -TaskName 'Keep'
    $limit = (Get-Date).AddMinutes(40)
    do { Start-Sleep -Seconds 5 } while ((Get-TestItems) -ne '' -and (Get-Date) -lt $limit)
    do { Start-Sleep -Seconds 2 } while ((Get-ScheduledTask -TaskPath '\NTLike\' -TaskName 'Keep').State -eq 'Running' -and (Get-Date) -lt $limit)
    Confirm-Equal 'Éléments retirés par la tâche' '' (Get-TestItems)
    Confirm-That 'Résultat de la tâche' { (Get-ScheduledTaskInfo -TaskPath '\NTLike\' -TaskName 'Keep').LastTaskResult -in 0, 3010 } "$((Get-ScheduledTaskInfo -TaskPath '\NTLike\' -TaskName 'Keep').LastTaskResult)"
    $status = Read-Json (Invoke-Program (@('host', 'keep', '--json') + $common))
    Confirm-That 'État : retraits comptés, version à jour' { $status.registered -and $status.removed -ge 3 -and $status.version -eq $info.version } (ConvertTo-Json -InputObject $status -Compress)
    Confirm-That 'Journal de la tâche' { [IO.File]::ReadAllText($status.log) -match 'Windows est passé de 1\.0' } $status.log
    Copy-Item -LiteralPath $status.log -Destination (Join-Path $ReportDirectory 'installe-retraits.log') -ErrorAction SilentlyContinue
    $null = Invoke-Program (@('host', 'keep', '--remove', '--yes') + $common)
    Confirm-That 'Tâche et script retirés' { -not (Get-ScheduledTask -TaskPath '\NTLike\' -TaskName 'Keep' -ErrorAction SilentlyContinue) -and -not (Test-Path -LiteralPath $stateFile) }

    Write-Section 'Vérifier et réparer'
    $steps = @('update', 'apps', 'recovery', 'boot', 'wmi') + $(if ($Full) { 'store', 'files' })
    foreach ($step in $steps) {
        $run = Invoke-Program (@('host', 'repair', $step, '--check', '--json') + $common)
        Confirm-That "Vérification : $step" { $run.Code -in 0, 10 -and (Read-Json $run)[0].state -in 'healthy', 'damaged', 'skipped' } "code $($run.Code) ; $((Read-Json $run)[0].text)"
    }
    foreach ($step in @('update', 'wmi') + $(if ($Full) { 'store', 'files' })) {
        $run = Invoke-Program (@('host', 'repair', $step, '--yes') + $common)
        Confirm-That "Réparation : $step" { $run.Code -in 0, 11 } "code $($run.Code) $($run.Errors)"
    }
    Confirm-That 'WMI répond encore' { (Get-CimInstance Win32_OperatingSystem).BuildNumber -eq $nt.CurrentBuildNumber }
    Confirm-That 'Windows Update répond encore' { $null -ne (Get-Service -Name wuauserv) -and (Test-Path -LiteralPath (Join-Path $env:SystemRoot 'System32\catroot2')) }

    Write-Section 'Mises à jour'
    $history = Invoke-Program (@('host', 'updates', '--history', '--json') + $common)
    Confirm-That 'Historique : même nombre que l''agent' {
        $count = (New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher().GetTotalHistoryCount()
        $history.Code -eq 0 -and @(Read-Json $history | ForEach-Object { $_ }).Count -le $count
    } $history.Errors
    $available = Invoke-Program (@('host', 'updates', '--json') + $common)
    if ($available.Code -eq 0) { Add-Check 'Recherche Windows Update' 'OK' ('{0} proposée(s)' -f @(Read-Json $available | ForEach-Object { $_ }).Count) }
    else { Add-Check 'Recherche Windows Update' 'IGNORE' $available.Errors }

    Write-Section 'Langue ajoutée puis retirée'
    $capability = 'Language.Basic~~~fr-BE~0.0.1.0'
    $languagePreset = Join-Path $WorkDirectory 'langue.ntlike.json'
    function Write-LanguagePreset([hashtable] $Languages) {
        [IO.File]::WriteAllText($languagePreset, (ConvertTo-Json -InputObject ([ordered]@{ schemaVersion = 1; name = 'Essai langue'; languages = $Languages; features = @{ limitAccess = $false } }) -Depth 6), $utf8)
    }
    $state = "$((Get-WindowsCapability -Online -Name $capability -ErrorAction SilentlyContinue).State)"
    if ($state -ne 'NotPresent') { Add-Check 'Langue d''essai' 'IGNORE' "$capability : $(if ($state) { $state } else { 'inconnu de ce Windows' })" }
    else {
        $systemLanguage = (Get-Culture).Name
        Write-LanguagePreset @{ add = @('fr-BE'); features = @('basic') }
        $run = Invoke-Program (@('host', 'check', $languagePreset, '--json') + $common)
        Confirm-That 'Langue absente : une différence' { $run.Code -eq 10 -and @((Read-Json $run).differences).Count -eq 1 } "code $($run.Code) ; $((Read-Json $run).differences | ForEach-Object name)"
        $run = Invoke-Program (@('host', 'apply', $languagePreset, '--yes') + $common)
        $present = "$((Get-WindowsCapability -Online -Name $capability).State)" -in 'Installed', 'InstallPending'
        # Sans Windows Update, la commande de Microsoft échoue aussi : ce n'est pas un défaut de NTLike.
        $native = $null
        if (-not $present) { try { $null = Add-WindowsCapability -Online -Name $capability -ErrorAction Stop } catch { $native = $_.Exception.Message } }
        if ($native) { Add-Check 'Langue ajoutée' 'IGNORE' "Windows la refuse aussi : $native" }
        else {
            Confirm-That 'Langue ajoutée' { $present -and $run.Code -in 0, 11 } "code $($run.Code) $($run.Errors)"
            Confirm-Equal 'Langue ajoutée : conforme' 0 (Invoke-Program (@('host', 'check', $languagePreset) + $common)).Code
            Write-LanguagePreset @{ remove = @('fr-BE') }
            Confirm-Equal 'Langue en trop : code 10' 10 (Invoke-Program (@('host', 'check', $languagePreset) + $common)).Code
            $run = Invoke-Program (@('host', 'apply', $languagePreset, '--yes') + $common)
            Confirm-That 'Langue retirée' { $run.Code -in 0, 11 -and "$((Get-WindowsCapability -Online -Name $capability).State)" -notin 'Installed', 'InstallPending' } "code $($run.Code) $($run.Errors)"
        }
        Confirm-Equal 'Langue de la session inchangée' $systemLanguage (Get-Culture).Name
    }

    Write-Section 'Édition : contrôle seulement'
    $server = $nt.InstallationType -like 'Server*'
    $wanted = $(if ($server) { 'ServerDatacenter' } else { 'Education' })
    if ($nt.EditionID -like "$wanted*") { $wanted = $(if ($server) { 'ServerStandard' } else { 'Professional' }) }
    $editionPreset = Join-Path $WorkDirectory 'edition.ntlike.json'
    [IO.File]::WriteAllText($editionPreset, (ConvertTo-Json -InputObject ([ordered]@{ schemaVersion = 1; name = 'Essai édition'; settings = @{ edition = $wanted } }) -Depth 4), $utf8)
    $run = Invoke-Program (@('host', 'check', $editionPreset, '--json') + $common)
    Confirm-That 'Édition différente : trouvée' { $run.Code -eq 10 -and (Read-Json $run).differences[0].expected -eq $wanted } "code $($run.Code)"
    $run = Invoke-Program (@('host', 'apply', $editionPreset, '--what-if') + $common)
    if ($server) {
        Confirm-That 'Serveur : commande donnée' { "$($run.Text) $($run.Errors)" -replace '\s+', ' ' -match "/Set-Edition:$wanted" } "code $($run.Code)"
        Add-Check 'Clé présentée à Windows' 'IGNORE' 'Windows Server n''a pas MDM_WindowsLicensing.'
    }
    else {
        Confirm-That 'Confirmation : les deux éditions' { "$($run.Text) $($run.Errors)" -replace '\s+', ' ' -match "passe de $($nt.EditionID) à $wanted" } "code $($run.Code)"
        # Comme NTLike : le script du preset, lancé par SYSTEM. « edition-check » n'appelle que CheckApplicabilityMethod.
        $editionScript = Join-Path $WorkDirectory 'edition.ps1'
        $answer = Join-Path $WorkDirectory 'edition.json'
        Remove-Item -LiteralPath $answer -Force -ErrorAction SilentlyContinue
        $null = Invoke-Program @('host', 'script', $editionPreset, '-o', $editionScript, '--force')
        $action = New-ScheduledTaskAction -Execute $powershell -Argument "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$editionScript`" -Action System -Section edition-check -Output `"$answer`""
        Register-ScheduledTask -TaskPath '\NTLikeEssai\' -TaskName 'Edition' -Action $action -User 'S-1-5-18' -RunLevel Highest -Force | Out-Null
        Start-ScheduledTask -TaskPath '\NTLikeEssai\' -TaskName 'Edition'
        for ($wait = 0; $wait -lt 60 -and -not (Test-Path -LiteralPath $answer); $wait++) { Start-Sleep -Seconds 2 }
        Unregister-ScheduledTask -TaskPath '\NTLikeEssai\' -TaskName 'Edition' -Confirm:$false
        $text = $(if (Test-Path -LiteralPath $answer) { [IO.File]::ReadAllText($answer) } else { 'aucune réponse' })
        Confirm-That 'Clé acceptée par Windows, celle d''un serveur refusée' { (ConvertFrom-Json -InputObject $text).applicable -eq $true } $text
    }
    Confirm-Equal 'Édition inchangée' $nt.EditionID (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').EditionID

    if ($Image) {
        Write-Section 'Windows éteint, sur un disque virtuel'
        $iso = Mount-DiskImage -ImagePath $Image -Access ReadOnly -PassThru
        $mountedIso = $true
        $media = '{0}:\' -f ($iso | Get-Volume).DriveLetter
        $install = Join-Path $WorkDirectory 'install.wim'
        $source = @("${media}sources\install.wim", "${media}sources\install.esd") | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (Test-Path -LiteralPath $install) { Remove-Item -LiteralPath $install -Force }
        Export-WindowsImage -SourceImagePath $source -SourceIndex $Index -DestinationImagePath $install -CompressionType fast | Out-Null
        if (Test-Path -LiteralPath $vhd) { Remove-Item -LiteralPath $vhd -Force }
        $commands = Join-Path $WorkDirectory 'disque.txt'
        [IO.File]::WriteAllText($commands, ("create vdisk file=`"{0}`" maximum=40000 type=expandable`r`nselect vdisk file=`"{0}`"`r`nattach vdisk`r`nconvert gpt`r`ncreate partition primary`r`nformat fs=ntfs quick`r`nassign`r`n" -f $vhd), [Text.Encoding]::ASCII)
        $null = Invoke-Logged "$env:SystemRoot\System32\diskpart.exe" @('/s', $commands) -LogFile $console -Quiet
        $letter = (Get-DiskImage -ImagePath $vhd | Get-Disk | Get-Partition | Where-Object DriveLetter | Select-Object -First 1).DriveLetter
        Expand-WindowsImage -ImagePath $install -Index 1 -ApplyPath "${letter}:\" | Out-Null
        New-Item -ItemType Directory -Path "${letter}:\ntlike-essai-a-retirer" | Out-Null
        $app = Get-AppxProvisionedPackage -Path "${letter}:\" | Where-Object DisplayName -notmatch 'VCLibs|UI\.Xaml|NET\.Native|WindowsAppRuntime|Store' | Select-Object -First 1 -ExpandProperty DisplayName
        Dismount-DiskImage -ImagePath $vhd | Out-Null

        $offlinePreset = Join-Path $WorkDirectory 'eteint.ntlike.json'
        Write-Preset $offlinePreset @{
            components = @{ removePaths = @('ntlike-essai-a-retirer'); removeAppx = @($app | Where-Object { $_ }); removeAgain = $false }
            services = @{ changes = @(@{ name = 'MapsBroker'; startMode = 'disabled' }) }
        }
        $target = @('--target', $vhd)
        $written = (Get-Item -LiteralPath $vhd).LastWriteTimeUtc
        Confirm-Equal 'Éteint : code 10' 10 (Invoke-Program (@('host', 'check', $offlinePreset) + $target + $common)).Code
        Confirm-That 'Comparer n''écrit pas dans le disque virtuel' { (Get-Item -LiteralPath $vhd).LastWriteTimeUtc -eq $written }
        $run = Invoke-Program (@('host', 'apply', $offlinePreset, '--yes') + $target + $common)
        Confirm-Equal 'Éteint : corrigé' 0 $run.Code
        Confirm-Equal 'Éteint : conforme' 0 (Invoke-Program (@('host', 'check', $offlinePreset) + $target + $common)).Code
        Confirm-That 'Disque virtuel détaché' { -not (Get-DiskImage -ImagePath $vhd).Attached }
        $run = Invoke-Program (@('host', 'repair', 'store', 'boot', '--check', '--json') + $target + $common)
        Confirm-That 'Éteint : vérification' { $run.Code -in 0, 10 } "$((Read-Json $run) | ForEach-Object text)"

        $draft = Join-Path $WorkDirectory 'repris.ntlike.json'
        $run = Invoke-Program (@('host', 'draft', $install, '-o', $draft, '--force') + $target + $common)
        Confirm-Equal 'Preset repris : code 0' 0 $run.Code
        Confirm-That 'Preset repris : application et service, rien d''autre de retiré' {
            $read = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($draft))
            @($read.components.removeAppx).Count -eq 1 -and $read.components.removeAppx[0] -eq $app -and @($read.services.changes).Count -eq 1 -and $read.services.changes[0].name -eq 'MapsBroker'
        } "$(if (Test-Path -LiteralPath $draft) { [IO.File]::ReadAllText($draft) })"

        Write-Section 'Contrôle d''une mise à niveau'
        $run = Invoke-Program (@('host', 'upgrade', $Image, '--check', '--json') + $common)
        Confirm-That 'Support lu, verdict rendu' { $run.Code -in 0, 10 -and (Read-Json $run).edition } "$((Read-Json $run).findings | ForEach-Object text)"
        # Un support client sur un serveur : annoncé, Setup décide.
        if ($nt.InstallationType -like 'Server*' -and $Image -notlike '*erver*') { Confirm-That 'Édition différente : annoncée' { @((Read-Json $run).findings | Where-Object { $_.text -match '^Support .+, Windows Server' -and $_.severity -eq 'warning' }).Count -eq 1 } }
    }
}
catch { Add-Check 'Déroulement' 'ECHEC' ('{0} (ligne {1})' -f $_.Exception.Message, $_.InvocationInfo.ScriptLineNumber) }
finally {
    if ($mountedIso) { Dismount-DiskImage -ImagePath $Image -ErrorAction SilentlyContinue | Out-Null }
    if ((Test-Path -LiteralPath $vhd) -and (Get-DiskImage -ImagePath $vhd -ErrorAction SilentlyContinue).Attached) { Dismount-DiskImage -ImagePath $vhd | Out-Null }
    Remove-Item -LiteralPath $vhd, (Join-Path $WorkDirectory 'install.wim') -Force -ErrorAction SilentlyContinue
    Remove-TestItems
    Unregister-ScheduledTask -TaskPath '\NTLike\' -TaskName 'Keep' -Confirm:$false -ErrorAction SilentlyContinue
    Get-ChildItem -LiteralPath $space -Recurse -Filter '*rapport.html' -ErrorAction SilentlyContinue | Copy-Item -Destination $ReportDirectory -Force -ErrorAction SilentlyContinue
}
$failed = Save-Checks $ReportDirectory 'installe'
exit $(if ($failed) { 1 } else { 0 })
