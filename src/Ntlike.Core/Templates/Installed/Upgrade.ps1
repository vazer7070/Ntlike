# =============================================================================
# Mise à niveau sur place d'un Windows démarré : applications et fichiers gardés (Windows PowerShell 5.1).
#
# $NtlMedia : support d'installation (dossier, partage, .iso). $NtlArguments : ligne de commande de Setup. $NtlBypass : matériel non pris
# en charge accepté. $NtlApply : script du preset à lancer après la mise à niveau. $NtlForce : même si la version est déjà là.
# =============================================================================

# Gardé par Setup, contrairement au dossier de Windows, remplacé.
$NtlUpgradeHome = Join-Path $env:ProgramData 'NTLike\Upgrade'
$script:NtlFindings = New-Object System.Collections.ArrayList
$script:NtlTarget = $null
$script:NtlSetup = Join-Path $env:SystemDrive '$WINDOWS.~BT\Sources'

function Write-NtlLine { param([string]$Text) [Console]::Out.WriteLine($Text) }

function Add-NtlFinding { param([string]$Severity, [string]$Text, [string]$Detail = '') [void]$script:NtlFindings.Add([ordered]@{ severity = $Severity; text = $Text; detail = $Detail }) }

function Get-NtlValue { param([string]$Key, [string]$Name) try { return (Get-ItemProperty -LiteralPath $Key -Name $Name -ErrorAction Stop).$Name } catch { return $null } }

function Format-NtlCode { param([long]$Code) return '0x{0:X8}' -f ($Code -band 0xFFFFFFFFL) }

# ----- Ce Windows et le support ----------------------------------------------

function Get-NtlCurrent {
    $version = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $language = [string](Get-NtlValue 'HKLM:\SYSTEM\CurrentControlSet\Control\Nls\Language' 'InstallLanguage')
    $name = ''
    try { $name = [System.Globalization.CultureInfo]::GetCultureInfo([Convert]::ToInt32($language, 16)).Name } catch { $name = '' }
    return @{
        build = [int](Get-NtlValue $version 'CurrentBuildNumber'); revision = [int](Get-NtlValue $version 'UBR'); edition = [string](Get-NtlValue $version 'EditionID')
        language = $name; installed = [long](Get-NtlValue $version 'InstallDate')
        architecture = switch ([string](Get-NtlValue 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment' 'PROCESSOR_ARCHITECTURE')) { 'ARM64' { 'arm64' } 'x86' { 'x86' } default { 'x64' } }
    }
}

function Open-NtlMedia {
    # Setup lit le support jusqu'au redémarrage : l'ISO reste montée.
    $path = [string]$NtlMedia
    if ($path -match '\.iso$') {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw ('Support introuvable : ' + $path) }
        $disk = Get-DiskImage -ImagePath $path
        if (-not $disk.Attached) { $null = Mount-DiskImage -ImagePath $path -StorageType ISO -Access ReadOnly }
        $letter = $null
        for ($try = 0; $try -lt 40 -and -not $letter; $try++) {
            $letter = (Get-DiskImage -ImagePath $path | Get-Volume).DriveLetter
            if (-not $letter) { Start-Sleep -Milliseconds 250 }
        }
        if (-not $letter) { throw 'ISO sans lettre de lecteur.' }
        $path = [string]$letter + ':\'
    }
    $setup = Join-Path $path 'setup.exe'
    if (-not (Test-Path -LiteralPath $setup -PathType Leaf)) { throw ('Pas de setup.exe dans ' + $path) }
    $sources = Join-Path $path 'sources'
    $file = @('install.wim', 'install.esd', 'install.swm') | ForEach-Object { Join-Path $sources $_ } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (-not $file) { throw ('Aucune image Windows dans ' + $sources) }
    $images = foreach ($image in @(Get-WindowsImage -ImagePath $file)) {
        $info = Get-WindowsImage -ImagePath $file -Index $image.ImageIndex
        $version = [version]$info.Version
        @{
            index = [int]$image.ImageIndex; name = [string]$info.ImageName; edition = [string]$info.EditionId; build = $version.Build; revision = [math]::Max(0, $version.Revision)
            languages = @($info.Languages | ForEach-Object { ([string]$_ -split '[ (]')[0] } | Where-Object { $_ })
            architecture = switch ([string]$info.Architecture) { '0' { 'x86' } '12' { 'arm64' } 'ARM64' { 'arm64' } 'x86' { 'x86' } default { 'x64' } }
        }
    }
    return @{ setup = $setup; images = @($images) }
}

function Select-NtlTarget {
    # L'édition de l'ordinateur, sinon la première : Setup garde les applications seulement dans la même famille d'éditions.
    $media = Open-NtlMedia
    $image = $media.images | Where-Object { $_.edition -eq $script:NtlCurrent.edition } | Sort-Object -Property @{ Expression = { $_.build } }, @{ Expression = { $_.revision } } -Descending | Select-Object -First 1
    $found = [bool]$image
    if (-not $image) { $image = $media.images | Select-Object -First 1 }
    $script:NtlTarget = @{ setup = $media.setup; image = $image; count = $media.images.Count; matches = $found; editions = @($media.images | ForEach-Object { $_.edition } | Select-Object -Unique) }
}

# ----- Vérifications ---------------------------------------------------------

function Get-NtlFreeSpace { try { return [math]::Floor((New-Object System.IO.DriveInfo($env:SystemDrive)).AvailableFreeSpace / 1GB) } catch { return -1 } }

function Test-NtlUpgrade {
    $now = $script:NtlCurrent
    Select-NtlTarget
    $image = $script:NtlTarget.image
    if ($image.architecture -ne $now.architecture) { Add-NtlFinding 'error' ('Support ' + $image.architecture + ', Windows ' + $now.architecture) }
    if (-not $script:NtlTarget.matches) { Add-NtlFinding 'error' ('Édition ' + $now.edition + ' absente du support') ('Le support contient : ' + ($script:NtlTarget.editions -join ', ')) }
    if ($now.language -and $image.languages.Count -gt 0 -and $image.languages -notcontains $now.language) {
        Add-NtlFinding 'error' ('Support ' + ($image.languages -join ', ') + ', Windows ' + $now.language) 'Depuis Windows 11 22H2, Setup ne garde les applications que dans la même langue.'
    }
    if ($image.build -lt $now.build) { Add-NtlFinding 'error' ('Support plus ancien que Windows (' + $image.build + ' avant ' + $now.build + ')') }
    elseif ($image.build -eq $now.build -and $image.revision -lt $now.revision) {
        Add-NtlFinding 'warning' 'Mises à jour du support plus anciennes que celles de Windows' ('Support : ' + $image.build + '.' + $image.revision + ' ; Windows : ' + $now.build + '.' + $now.revision + '. Windows Update les remettra.')
    }
    $free = Get-NtlFreeSpace
    if ($free -ge 0 -and $free -lt 20) { Add-NtlFinding 'warning' ([string]$free + ' Go libres, Setup en demande environ 20') }
    if ((Test-Path -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or (Test-Path -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired')) {
        Add-NtlFinding 'warning' 'Un redémarrage est attendu : Setup peut refuser de commencer'
    }
    try {
        $volume = Get-CimInstance -Namespace 'root\CIMV2\Security\MicrosoftVolumeEncryption' -ClassName 'Win32_EncryptableVolume' -Filter ('DriveLetter="' + $env:SystemDrive + '"') -ErrorAction Stop
        if ($volume -and [int]$volume.ProtectionStatus -eq 1) {
            $kept = $NtlArguments -match '/BitLocker ForceKeepActive'
            Add-NtlFinding 'info' $(if ($kept) { 'BitLocker actif, gardé pendant la mise à niveau' } else { 'BitLocker actif : Setup peut le suspendre' }) 'Gardez la clé de récupération à portée de main.'
        }
    }
    catch { $null = $_ }
}

function Get-NtlUpgradeCheck {
    $image = $script:NtlTarget.image
    return [ordered]@{
        setup = [string]$script:NtlTarget.setup; index = [int]$image.index; edition = [string]$image.edition; version = ([string]$image.build + '.' + $image.revision)
        languages = @($image.languages); architecture = [string]$image.architecture; from = ([string]$script:NtlCurrent.build + '.' + $script:NtlCurrent.revision); findings = @($script:NtlFindings)
    }
}

# ----- Codes de Setup --------------------------------------------------------

function Get-NtlSetupMeaning {
    param([string]$Code)
    switch -Regex ($Code) {
        '0xC1900210' { return @('Aucun obstacle trouvé par Setup', '') }
        '0xC1900208' { return @('Une application ou un pilote bloque la mise à niveau', 'Désinstallez ce que le détail nomme, puis recommencez.') }
        '0xC1900209' { return @('Applications incompatibles', 'Désinstallez ce que le détail nomme, puis recommencez.') }
        '0xC1900204' { return @('Setup ne peut pas garder les applications', 'Langue, édition et architecture du support doivent être celles de Windows.') }
        '0xC1900200' { return @('Ordinateur hors des exigences de ce Windows', 'Acceptez le matériel non pris en charge, ou ajoutez TPM 2.0 et Secure Boot.') }
        '0xC190020[1-3]' { return @('Ordinateur hors des exigences de ce Windows', 'Voyez CompatData et setupact.log.') }
        '0xC190020E' { return @('Pas assez de place sur le disque de Windows', 'Libérez au moins 20 Go.') }
        '0xC1900215' { return @('Plusieurs éditions du support conviennent', 'Gardez une seule édition dans le support.') }
        '0xC190010E' { return @('Licence non acceptée', '') }
        '0xC1900107' { return @('Une mise à niveau précédente attend son nettoyage', 'Redémarrez, puis recommencez.') }
        '0xC1900101' { return @('Retour arrière causé par un pilote', 'Mettez à jour les pilotes, débranchez les périphériques inutiles, retirez l''antivirus tiers.') }
        '0x80070070' { return @('Disque plein pendant la mise à niveau', 'Libérez au moins 20 Go.') }
        '0x80070020' { return @('Un fichier était ouvert par un autre programme', 'Arrêtez l''antivirus tiers et les programmes ouverts, puis recommencez.') }
        '0x80070002|0x80070003' { return @('Fichier du support manquant', 'Refaites ou recopiez le support.') }
        '0x8007042B|0x8007001F' { return @('Migration arrêtée', 'Voyez setuperr.log : profil, pilote ou fonctionnalité en cause.') }
        '0x800F0922|0x800F081F|0x80073712' { return @('Magasin de composants endommagé', 'Réparez Windows d''abord.') }
        default { return @('Setup a échoué', 'Voyez setuperr.log.') }
    }
}

function Get-NtlSetupPhase {
    # « 0x4000D » : phase 4, opération 0D.
    param([string]$Extend)
    if ($Extend -notmatch '^0x([0-9A-F])[0-9A-F]{2}([0-9A-F]{2})$') { return '' }
    $phase = @{ '1' = 'avant le redémarrage'; '2' = 'système minimal (SafeOS)'; '3' = 'premier démarrage'; '4' = 'second démarrage'; '5' = 'désinstallation' }[$Matches[1]]
    $operation = @{
        '01' = 'copie des fichiers'; '02' = 'téléchargement des mises à jour'; '03' = 'ajout des mises à jour'; '04' = 'environnement de récupération'; '05' = 'image de récupération'
        '06' = 'fonctionnalités'; '07' = 'pilotes'; '08' = 'préparation de SafeOS'; '09' = 'préparation du retour arrière'; '0A' = 'préparation du premier démarrage'; '0B' = 'préparation de l''OOBE'
        '0C' = 'application de l''image'; '0D' = 'migration des données'; '0E' = 'clé de produit'; '0F' = 'fichier de réponses'; '10' = 'ajout d''un pilote'; '11' = 'activation d''une fonctionnalité'
        '12' = 'désactivation d''une fonctionnalité'; '15' = 'création d''un fichier'; '16' = 'création du registre'; '17' = 'démarrage'; '18' = 'sysprep'; '19' = 'OOBE'; '1A' = 'début du premier démarrage'
        '1B' = 'fin du premier démarrage'; '1C' = 'début de l''OOBE'; '1D' = 'fin de l''OOBE'; '1E' = 'avant l''OOBE'; '1F' = 'après l''OOBE'; '20' = 'paquet de provisionnement'
    }[$Matches[2]]
    return (@($phase, $operation) | Where-Object { $_ }) -join ', '
}

function Get-NtlBlockers {
    # Ce que CompatData*.xml nomme : applications, périphériques et pilotes qui bloquent.
    param([DateTime]$Since)
    $folders = @((Join-Path $script:NtlSetup 'Panther'), (Join-Path $env:SystemRoot 'Panther'))
    $file = Get-ChildItem -Path $folders -Filter 'CompatData*.xml' -Force -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $Since } | Sort-Object -Property LastWriteTime -Descending | Select-Object -First 1
    if (-not $file) { return }
    $document = New-Object System.Xml.XmlDocument
    $document.XmlResolver = $null
    try { $document.Load($file.FullName) } catch { return }
    foreach ($node in $document.SelectNodes('//*[local-name()="CompatibilityInfo"][@BlockingType="Hard"]')) {
        $owner = $node.ParentNode
        $name = @('Name', 'HardwareType', 'Model', 'Class') | ForEach-Object { $owner.GetAttribute($_) } | Where-Object { $_ } | Select-Object -First 1
        $why = @($node.GetAttribute('Message'), $node.GetAttribute('StatusDetail')) | Where-Object { $_ } | Select-Object -First 1
        if ($why.Length -gt 160) { $why = $why.Substring(0, 157) + '...' }
        ((@($(if ($name) { $name } else { $owner.LocalName }), $why) | Where-Object { $_ }) -join ' : ')
    }
    foreach ($node in $document.SelectNodes('//*[local-name()="DriverPackage"][@BlockMigration="True"]')) { 'Pilote non repris : ' + $node.GetAttribute('Inf') }
}

# ----- Setup -----------------------------------------------------------------

function Get-NtlSetupArguments {
    param([switch]$Scan)
    $list = @($NtlArguments)
    # Depuis Windows 11 seulement ; un Setup plus ancien refuse un argument inconnu.
    if ($script:NtlTarget.image.build -ge 22000) { $list += '/EULA accept' }
    if ($script:NtlTarget.count -gt 1) { $list += '/ImageIndex ' + $script:NtlTarget.image.index }
    if ($Scan) { return ($list + '/Compat ScanOnly') -join ' ' }
    $list += '/NoReboot'
    if (Test-Path -LiteralPath (Join-Path $NtlUpgradeHome 'setupcomplete.cmd')) { $list += '/PostOOBE "' + (Join-Path $NtlUpgradeHome 'setupcomplete.cmd') + '"' }
    return $list -join ' '
}

function Start-NtlSetup {
    # Setup, avec la progression qu'il écrit dans le registre.
    param([string]$Arguments)
    Write-NtlLine ('setup.exe ' + $Arguments)
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo.FileName = $script:NtlTarget.setup
    $process.StartInfo.Arguments = $Arguments
    $process.StartInfo.UseShellExecute = $false
    $null = $process.Start()
    $shown = 0
    while (-not $process.WaitForExit(5000)) {
        $done = [int](Get-NtlValue 'HKLM:\SYSTEM\Setup\MoSetup\Volatile' 'SetupProgress')
        if ($done -ge $shown + 10 -and $done -le 100) { $shown = $done; Write-NtlLine ('Setup : ' + $done + ' %') }
    }
    $process.WaitForExit()
    return $process.ExitCode
}

function Protect-NtlFolder {
    # Un script lancé par SYSTEM ne doit pas pouvoir être changé par un compte ordinaire, même s'il a créé le dossier avant.
    param([string]$Path)
    $icacls = Join-Path $env:SystemRoot 'System32\icacls.exe'
    $folders = @((Split-Path -Path $Path -Parent), $Path)
    foreach ($folder in $folders) {
        if (-not (Test-Path -LiteralPath $folder)) { $null = New-Item -ItemType Directory -Path $folder; $mine = $true } else { $mine = $false }
        if (-not (Test-Path -LiteralPath $icacls)) { continue }
        if (([System.IO.File]::GetAttributes($folder) -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) { throw ('Lien refusé : ' + $folder) }
        $owner = (Get-Acl -LiteralPath $folder).GetOwner([System.Security.Principal.SecurityIdentifier]).Value
        $trusted = $owner -eq 'S-1-5-18' -or $owner -eq 'S-1-5-32-544' -or $owner -like 'S-1-5-80-*' -or $mine
        if ($trusted -and $folder -ne $Path) { continue }
        $null = & $icacls $folder '/setowner' '*S-1-5-32-544' '/T' '/C' '/Q'
        $null = & $icacls $folder '/inheritance:r' '/grant:r' '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' '/Q'
        if ($LASTEXITCODE -ne 0) { throw ('Dossier non protégé : ' + $folder) }
        $null = & $icacls (Join-Path $folder '*') '/reset' '/T' '/C' '/Q'
    }
}

function Set-NtlBypass {
    # MoSetup : TPM 1.2 et processeur, valeur de Microsoft. HwReqChk : réponses que Setup lit au lieu de mesurer l'ordinateur.
    $null = New-Item -Path 'HKLM:\SYSTEM\Setup\MoSetup' -Force -ErrorAction SilentlyContinue
    Set-ItemProperty -LiteralPath 'HKLM:\SYSTEM\Setup\MoSetup' -Name 'AllowUpgradesWithUnsupportedTPMOrCPU' -Value 1 -Type DWord
    $flags = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\AppCompatFlags'
    foreach ($name in @('CompatMarkers', 'Shared', 'TargetVersionUpgradeExperienceIndicators')) { Remove-Item -LiteralPath (Join-Path $flags $name) -Recurse -Force -ErrorAction SilentlyContinue }
    if (-not (Test-Path -LiteralPath ($flags + '\HwReqChk'))) { $null = New-Item -Path ($flags + '\HwReqChk') -Force }
    Set-ItemProperty -LiteralPath ($flags + '\HwReqChk') -Name 'HwReqChkVars' -Type MultiString -Value ([string[]]@('SQ_SecureBootCapable=TRUE', 'SQ_SecureBootEnabled=TRUE', 'SQ_TpmVersion=2', 'SQ_RamMB=8192'))
}

function Save-NtlUpgradeState {
    param([string]$Code)
    $now = $script:NtlCurrent
    $state = [ordered]@{ started = $script:NtlStarted.ToString('o'); from = ([string]$now.build + '.' + $now.revision); target = ([string]$script:NtlTarget.image.build + '.' + $script:NtlTarget.image.revision); code = $Code }
    [System.IO.File]::WriteAllText((Join-Path $NtlUpgradeHome 'state.json'), (ConvertTo-Json -InputObject $state -Compress), (New-Object System.Text.UTF8Encoding($false)))
}

function Invoke-NtlScan {
    $since = (Get-Date).AddMinutes(-1)
    if ($NtlBypass) { Set-NtlBypass }
    $code = Format-NtlCode (Start-NtlSetup (Get-NtlSetupArguments -Scan))
    $meaning = Get-NtlSetupMeaning $code
    if ($code -eq '0xC1900210') { Add-NtlFinding 'info' $meaning[0]; return }
    $names = @(Get-NtlBlockers -Since $since | Select-Object -Unique -First 10)
    Add-NtlFinding 'error' ($meaning[0] + ' (' + $code + ')') ((@($names) + @($meaning[1]) | Where-Object { $_ }) -join "`n")
}

function Invoke-NtlUpgrade {
    # Code de sortie : 0 rien à faire, 3010 mise à niveau prête (redémarrage), 7 échec.
    $image = $script:NtlTarget.image
    $now = $script:NtlCurrent
    $last = Get-NtlUpgradeResult
    if ($last.state -eq 'pending') { return @(3010, 'Mise à niveau déjà prête : elle attend le redémarrage') }
    if (-not $NtlForce -and $image.build -eq $now.build -and $image.revision -le $now.revision) { return @(0, ('Windows est déjà en ' + $now.build + '.' + $now.revision)) }
    if (-not $NtlForce -and $last.state -eq 'succeeded' -and $image.build -eq $now.build) { return @(0, 'Mise à niveau déjà faite') }
    if ($last.state -eq 'failed') { Write-NtlLine ('Dernier essai : ' + $last.text) }
    $script:NtlStarted = [DateTime]::Now
    Protect-NtlFolder $NtlUpgradeHome
    foreach ($name in @('setupcomplete.cmd', 'Installed.ps1', 'state.json')) { Remove-Item -LiteralPath (Join-Path $NtlUpgradeHome $name) -Force -ErrorAction SilentlyContinue }
    # Tâches et journaux de NTLike sont dans le dossier de Windows, que Setup met dans Windows.old.
    $cmd = @()
    if (Test-Path -LiteralPath (Join-Path $env:SystemRoot 'Setup\NTLike')) { $cmd += '"%SystemRoot%\System32\robocopy.exe" "%SystemDrive%\Windows.old\Windows\Setup\NTLike" "%SystemRoot%\Setup\NTLike" /E /XC /XN /XO /R:1 /W:1' }
    if ($NtlApply) {
        Copy-Item -LiteralPath $NtlApply -Destination (Join-Path $NtlUpgradeHome 'Installed.ps1')
        $cmd += '"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%ProgramData%\NTLike\Upgrade\Installed.ps1" -Action Apply -Users'
    }
    if ($cmd.Count -gt 0) { [System.IO.File]::WriteAllText((Join-Path $NtlUpgradeHome 'setupcomplete.cmd'), ((@('@echo off') + $cmd + @('exit /b 0', '')) -join "`r`n"), [System.Text.Encoding]::ASCII) }
    if ($NtlBypass) { Set-NtlBypass }
    Save-NtlUpgradeState ''
    $exit = Start-NtlSetup (Get-NtlSetupArguments)
    $code = Format-NtlCode $exit
    if (@(0, 3010, 1641) -contains $exit) { Save-NtlUpgradeState '0x00000000'; return @(3010, ('Mise à niveau vers ' + $image.build + '.' + $image.revision + ' prête : redémarrez')) }
    Save-NtlUpgradeState $code
    $meaning = Get-NtlSetupMeaning $code
    foreach ($line in @(Get-NtlBlockers -Since $script:NtlStarted.AddMinutes(-1) | Select-Object -Unique -First 10)) { Add-NtlFinding 'error' $line }
    return @(7, ($meaning[0] + ' (' + $code + ')'), $meaning[1])
}

# ----- Résultat de la dernière mise à niveau ---------------------------------

function Get-NtlUpgradeResult {
    $result = [ordered]@{ state = 'none'; code = ''; extend = ''; text = 'Aucune mise à niveau lancée par NTLike'; advice = ''; from = ''; target = ''; details = @(); logs = '' }
    $file = Join-Path $NtlUpgradeHome 'state.json'
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return $result }
    $state = ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($file))
    $started = [DateTime]$state.started
    $result.from = [string]$state.from
    $result.target = [string]$state.target
    # InstallDate change à chaque mise à niveau, même vers la même version.
    $installed = [DateTimeOffset]::FromUnixTimeSeconds($script:NtlCurrent.installed).LocalDateTime
    if ($installed -gt $started) {
        $result.state = 'succeeded'
        $result.text = 'Windows est passé de ' + $state.from + ' à ' + $script:NtlCurrent.build + '.' + $script:NtlCurrent.revision
        return $result
    }
    $boot = [DateTime]::MinValue
    try { $boot = (Get-CimInstance -ClassName 'Win32_OperatingSystem' -ErrorAction Stop).LastBootUpTime } catch { $null = $_ }
    if ([string]$state.code -eq '0x00000000' -and $boot -lt $started) { $result.state = 'pending'; $result.text = 'Mise à niveau prête : elle attend le redémarrage'; return $result }
    if (-not $state.code -and (Get-Process -Name 'SetupHost', 'SetupPrep' -ErrorAction SilentlyContinue)) { $result.state = 'pending'; $result.text = 'Setup travaille encore'; return $result }
    $result.state = 'failed'
    $code = $(if ([string]$state.code -ne '0x00000000') { [string]$state.code })
    # SetupDiag, que Setup lance lui-même après un échec, puis les journaux de Setup.
    $diagnosis = Join-Path $env:SystemRoot 'Logs\SetupDiag\SetupDiagResults.xml'
    $details = @()
    if ((Test-Path -LiteralPath $diagnosis) -and (Get-Item -LiteralPath $diagnosis).LastWriteTime -ge $started) {
        try {
            $document = New-Object System.Xml.XmlDocument
            $document.XmlResolver = $null
            $document.Load($diagnosis)
            $details = @($document.SelectNodes('//*[local-name()="ProfileName" or local-name()="FailureData" or local-name()="Remediation"]') | ForEach-Object { ($_.InnerText -replace '\s+', ' ').Trim() } | Where-Object { $_ -and $_ -notmatch '^Refer to' })
        }
        catch { $null = $_ }
    }
    foreach ($folder in @((Join-Path $script:NtlSetup 'Rollback'), (Join-Path $script:NtlSetup 'Panther'), (Join-Path $env:SystemRoot 'Panther\NewOS\Rollback'), (Join-Path $env:SystemRoot 'Panther\NewOS'), (Join-Path $env:SystemRoot 'Panther'))) {
        $log = Get-Item -LiteralPath (Join-Path $folder 'setuperr.log') -Force -ErrorAction SilentlyContinue
        if ($log -and $log.LastWriteTime -ge $started -and $log.Length -gt 0) {
            $result.logs = $folder
            $lines = @(Get-Content -LiteralPath $log.FullName -Tail 400 | Where-Object { $_ -match ', Error ' } | ForEach-Object { ($_ -replace '^[^,]*, Error\s+', '' -replace '\s+', ' ').Trim() })
            $details += @($lines | Select-Object -Last 5)
            break
        }
    }
    foreach ($line in $details) {
        if ($line -match '(0x[0-9A-Fa-f]{8})\s*[-,]?\s*(?:0x|extend code\s*(?:=|:)?\s*0x)([0-9A-Fa-f]{5})\b') { if (-not $code) { $code = $Matches[1] }; $result.extend = '0x' + $Matches[2].ToUpperInvariant(); break }
    }
    if (-not $code) {
        $kept = Get-NtlValue 'HKLM:\SYSTEM\Setup\MoSetup\Volatile' 'SetupHostResult'
        if ($kept) { $code = Format-NtlCode $kept }
    }
    if (-not $code) { foreach ($line in $details) { if ($line -match '0x[8C][0-9A-Fa-f]{7}\b') { $code = $Matches[0]; break } } }
    $code = $(if ($code) { '0x' + $code.Substring(2).ToUpperInvariant() } else { '' })
    $meaning = Get-NtlSetupMeaning $code
    $phase = Get-NtlSetupPhase $result.extend
    $result.code = $code
    $result.text = $meaning[0] + $(if ($code) { ' (' + $code + $(if ($result.extend) { ' - ' + $result.extend }) + ')' }) + $(if ($phase) { ' : ' + $phase })
    $result.advice = $meaning[1]
    $result.details = @($details | Select-Object -Unique -First 8 | ForEach-Object { if ($_.Length -gt 300) { $_.Substring(0, 297) + '...' } else { $_ } })
    return $result
}

$script:NtlCurrent = Get-NtlCurrent
$script:NtlStarted = [DateTime]::Now
