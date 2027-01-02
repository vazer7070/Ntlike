# =============================================================================
# Réparations d'un Windows installé (Windows PowerShell 4.0 et suivants), une par exécution.
#
# $NtlRepair : store, files, update, apps, recovery, boot ou wmi. $NtlFix : répare ; sinon ne fait que regarder.
# $NtlIfNeeded : Windows Update et démarrage laissés tels quels si leur vérification est saine.
# $NtlOnline, $NtlRoot (« C:\ »), $NtlBuild, $NtlEdition : ce Windows. $NtlSource, $NtlLimit : image d'origine, sans Windows Update.
# $NtlDamaged : une mise à jour a déjà dit que le magasin est endommagé ; il est réparé sans analyse.
# État rendu : healthy (rien à réparer), damaged, repaired, failed ou skipped.
# =============================================================================

$script:NtlDetails = New-Object System.Collections.ArrayList
$script:NtlRestart = $false
$script:NtlWindows = Join-Path $NtlRoot 'Windows'
$script:NtlSystem32 = Join-Path $env:SystemRoot 'System32'

function Add-NtlDetail { param([string]$Text) if ($Text -and $script:NtlDetails.Count -lt 40) { [void]$script:NtlDetails.Add(($Text -replace '\s+', ' ').Trim()) } }

function New-NtlState { param([string]$State, [string]$Text) return @{ state = $State; text = $Text } }

function Get-NtlMessage { param($ErrorRecord) return (($ErrorRecord.Exception.GetBaseException().Message) -replace '\s+', ' ').Trim() }

function Invoke-NtlProgram {
    # Lance un programme de Windows : code et dernières lignes. SFC écrit en UTF-16.
    param([string]$File, [string[]]$Arguments, [switch]$Unicode, [int]$Minutes = 120)
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo.FileName = Join-Path $script:NtlSystem32 $File
    $process.StartInfo.Arguments = $Arguments -join ' '
    $process.StartInfo.UseShellExecute = $false
    $process.StartInfo.CreateNoWindow = $true
    $process.StartInfo.RedirectStandardOutput = $true
    $process.StartInfo.RedirectStandardError = $true
    if ($Unicode) { $process.StartInfo.StandardOutputEncoding = [System.Text.Encoding]::Unicode }
    try {
        $null = $process.Start()
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($Minutes * 60000)) { $process.Kill(); throw ('{0} : plus de {1} minutes.' -f $File, $Minutes) }
        $lines = @(($output.Result + "`n" + $errors.Result) -split '[\r\n]+' | ForEach-Object { $_.Trim() } | Where-Object { $_ -and $_ -notmatch '^\[?[=\s]*\d+[.,]\d+\s?%' })
        if ($process.ExitCode -in @(3010, 1641)) { $script:NtlRestart = $true }
        return @{ code = $process.ExitCode; lines = $lines; last = [string](@($lines | Select-Object -Last 2) -join ' ') }
    }
    finally { $process.Dispose() }
}

function Assert-NtlOnline { if (-not $NtlOnline) { throw 'hors ligne' } }

# ----- Image d'origine -------------------------------------------------------

function Use-NtlSource {
    <#
    .SYNOPSIS
        Donne à $Work l'image d'origine du même Windows : fichier .wim ou .esd et numéro de l'édition. L'ISO est attachée le temps voulu.
    #>
    param([scriptblock]$Work)
    $file = $NtlSource
    $iso = $null
    try {
        if ($file -match '\.iso$') {
            if (-not (Get-DiskImage -ImagePath $file).Attached) { $null = Mount-DiskImage -ImagePath $file -Access ReadOnly; $iso = $file }
            $letter = $null
            for ($try = 0; $try -lt 40 -and -not $letter; $try++) {
                $letter = (Get-DiskImage -ImagePath $file | Get-Volume).DriveLetter
                if (-not $letter) { Start-Sleep -Milliseconds 250 }
            }
            if (-not $letter) { throw 'ISO sans lettre de lecteur.' }
            $file = [string]$letter + ':\'
        }
        if (Test-Path -LiteralPath $file -PathType Container) {
            $file = @('sources\install.wim', 'sources\install.esd', 'install.wim', 'install.esd') | ForEach-Object { Join-Path $file $_ } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        }
        if (-not $file -or -not (Test-Path -LiteralPath $file -PathType Leaf)) { throw ('Image d''origine introuvable : ' + $NtlSource) }
        $best = $null
        foreach ($image in @(Get-WindowsImage -ImagePath $file)) {
            $info = Get-WindowsImage -ImagePath $file -Index $image.ImageIndex
            $version = [version]$info.Version
            $score = 0
            if ($version.Build -eq $NtlBuild) { $score += 2 }
            if ([string]$info.EditionId -eq $NtlEdition) { $score += 1 }
            if (-not $best -or $score -gt $best.score) { $best = @{ index = [int]$image.ImageIndex; score = $score; build = $version.Build; edition = [string]$info.EditionId } }
        }
        if (-not $best) { throw ('Aucune image dans ' + $file) }
        # 24H2 et 25H2 ont le même magasin : seule la version de base compte.
        if ($best.build -ne $NtlBuild -and @($best.build, $NtlBuild | Where-Object { $_ -notin @(26100, 26200) }).Count -gt 0) { Add-NtlDetail ('Image d''origine : ' + $best.build + ' pour Windows ' + $NtlBuild) }
        if ($best.edition -ne $NtlEdition) { Add-NtlDetail ('Image d''origine : édition ' + $best.edition + ' pour ' + $NtlEdition) }
        & $Work $file $best.index
    }
    finally { if ($iso) { $null = Dismount-DiskImage -ImagePath $iso } }
}

# ----- Magasin de composants -------------------------------------------------

function Get-NtlHealth {
    param([switch]$Scan)
    $target = @{}
    if ($NtlOnline) { $target['Online'] = $true } else { $target['Path'] = $NtlRoot }
    $result = if ($Scan) { Repair-WindowsImage @target -ScanHealth } else { Repair-WindowsImage @target -CheckHealth }
    return [string]$result.ImageHealthState
}

function Repair-NtlStore {
    $health = if ($NtlDamaged) { 'Repairable' } else { Get-NtlHealth -Scan }
    if ($health -eq 'Healthy') { return (New-NtlState 'healthy' 'Magasin de composants sain') }
    if ($health -eq 'NonRepairable') { return (New-NtlState 'failed' 'Magasin irréparable : mise à niveau sur place nécessaire') }
    if (-not $NtlFix) { return (New-NtlState 'damaged' 'Magasin de composants endommagé, réparable') }
    # « E: » seul est le dossier courant d'un disque ; après un dossier, un « \ » final fermerait mal les guillemets.
    $target = if ($NtlOnline) { '/Online' } elseif ($NtlRoot -match '^[A-Za-z]:\\$') { '/Image:' + $NtlRoot } else { '/Image:"' + $NtlRoot.TrimEnd('\') + '"' }
    $arguments = @('/English', $target, '/Cleanup-Image', '/RestoreHealth')
    if ($NtlOnline) { $arguments += '/NoRestart' }
    if ($NtlSource) {
        # Le résultat d'un bloc rejoint celui de la fonction : il est gardé à part.
        $run = @{}
        Use-NtlSource -Work {
            param($file, $index)
            $kind = if ($file -match '\.esd$') { 'esd' } else { 'wim' }
            $more = @('/Source:"' + $kind + ':' + $file + ':' + $index + '"')
            if ($NtlLimit) { $more += '/LimitAccess' }
            $run.result = Invoke-NtlProgram 'Dism.exe' ($arguments + $more) -Minutes 240
        }
        $run = $run.result
    }
    else {
        if ($NtlLimit) { $arguments += '/LimitAccess' }
        $run = Invoke-NtlProgram 'Dism.exe' $arguments -Minutes 240
    }
    $health = Get-NtlHealth
    if ($health -eq 'Healthy' -and (-not $NtlDamaged -or $run.code -in @(0, 3010))) { return (New-NtlState 'repaired' 'Magasin de composants réparé') }
    Add-NtlDetail $run.last
    $text = 'Magasin non réparé (code 0x{0:X8})' -f $run.code
    if ($run.code -in @(-2146498529, -2146498283)) { $text = 'Magasin non réparé : fichiers absents de la source' } # 0x800F081F, 0x800F0915
    return (New-NtlState 'failed' $text)
}

# ----- Fichiers système ------------------------------------------------------

function Repair-NtlFiles {
    $log = Join-Path $script:NtlWindows 'Logs\CBS\CBS.log'
    $start = (Get-Date).AddSeconds(-2)
    $offline = @()
    if (-not $NtlOnline) {
        $log = Join-Path $NtlScratch 'sfc.log'
        $offline = @(('/offbootdir=' + $NtlRoot), ('/offwindir=' + $script:NtlWindows), ('/offlogfile="' + $log + '"'))
    }
    $run = Invoke-NtlProgram 'sfc.exe' (@($(if ($NtlFix) { '/scannow' } else { '/verifyonly' })) + $offline) -Unicode -Minutes 240
    # La phrase de SFC dépend de la langue ; ses lignes [SR] du journal, non.
    $lines = @()
    if (Test-Path -LiteralPath $log -PathType Leaf) {
        $stream = New-Object System.IO.FileStream($log, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]'ReadWrite, Delete')
        try {
            $reader = New-Object System.IO.StreamReader($stream)
            while ($null -ne ($line = $reader.ReadLine())) {
                if ($line -notmatch '\[SR\]') { continue }
                $date = [datetime]::MinValue
                if ($line.Length -gt 19 -and [datetime]::TryParseExact($line.Substring(0, 19), 'yyyy-MM-dd HH:mm:ss', [System.Globalization.CultureInfo]::InvariantCulture, 'None', [ref]$date) -and $date -lt $start) { continue }
                $lines += $line
            }
        }
        finally { $stream.Dispose() }
    }
    # Le nom est entre guillemets, entre apostrophes ou au bout d'un chemin, selon la version de Windows.
    $names = {
        param($pattern)
        @($lines | Where-Object { $_ -match $pattern } | ForEach-Object {
                if ($_ -match '["'']([^"'']+)["''] of ([^,]+)') { $Matches[1] + ' (' + $Matches[2] + ')' }
                elseif ($_ -match '["'']([^"'']+)["''][^"'']*$') { $Matches[1] }
                else { $_ -replace '^.*\[SR\]\s*', '' -replace '^.*file (\S.*\\)?(\S.*?) from.*$', '$2' }
            } | Select-Object -Unique)
    }
    $refused = & $names 'Cannot repair member file'
    $fixed = & $names 'Repaired file|Repairing (corrupted )?file'
    foreach ($name in $refused) { Add-NtlDetail ('Non réparé : ' + $name) }
    if ($lines.Count -eq 0) {
        Add-NtlDetail $run.last
        return (New-NtlState 'failed' ('SFC n''a rien vérifié (code ' + $run.code + ')'))
    }
    if ($refused.Count -gt 0) { return (New-NtlState $(if ($NtlFix) { 'failed' } else { 'damaged' }) ('{0} fichier(s) système abîmé(s)' -f $refused.Count)) }
    if ($fixed.Count -gt 0) {
        foreach ($name in $fixed) { Add-NtlDetail $name }
        return (New-NtlState $(if ($NtlFix) { 'repaired' } else { 'damaged' }) ('{0} fichier(s) système {1}' -f $fixed.Count, $(if ($NtlFix) { 'réparé(s)' } else { 'abîmé(s)' })))
    }
    return (New-NtlState 'healthy' 'Fichiers système intacts')
}

# ----- Windows Update --------------------------------------------------------

function Repair-NtlUpdate {
    $cache = Join-Path $script:NtlWindows 'SoftwareDistribution'
    $catalogs = Join-Path $script:NtlWindows 'System32\catroot2'
    if ($NtlOnline) {
        # Type de démarrage d'origine des services dont Windows Update a besoin.
        $services = [ordered]@{ wuauserv = 'Manual'; bits = 'Manual'; cryptsvc = 'Automatic'; msiserver = 'Manual'; trustedinstaller = 'Manual' }
        $disabled = @($services.Keys | Where-Object { [string](Get-CimInstance -ClassName 'Win32_Service' -Filter ("Name = '" + $_ + "'")).StartMode -eq 'Disabled' })
        $absent = @($services.Keys | Where-Object { -not (Get-CimInstance -ClassName 'Win32_Service' -Filter ("Name = '" + $_ + "'")) })
        foreach ($name in $absent) { Add-NtlDetail ('Service ' + $name + ' absent') }
        foreach ($name in $disabled) { Add-NtlDetail ('Service ' + $name + ' désactivé') }
        $policies = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate' -ErrorAction SilentlyContinue
        if ($policies -and $policies.DisableWindowsUpdateAccess -eq 1) { Add-NtlDetail 'Stratégie : accès à Windows Update interdit' }
        if ($policies -and $policies.WUServer) { Add-NtlDetail ('Stratégie : serveur ' + $policies.WUServer) }
        $failures = @(Get-NtlFailedUpdates)
        foreach ($failure in ($failures | Select-Object -First 5)) { Add-NtlDetail $failure }
        if (-not $NtlFix) {
            if ($absent.Count + $disabled.Count + $failures.Count -gt 0) { return (New-NtlState 'damaged' 'Windows Update a des échecs ou des services arrêtés') }
            if ($script:NtlSilent) { return (New-NtlState 'damaged' 'L''agent Windows Update ne répond pas') }
            return (New-NtlState 'healthy' 'Windows Update : aucun échec récent')
        }
        foreach ($name in $disabled) { Set-Service -Name $name -StartupType $services[$name] }
        foreach ($name in @('usosvc', 'dosvc', 'wuauserv', 'bits', 'cryptsvc', 'msiserver')) { Stop-Service -Name $name -Force -ErrorAction SilentlyContinue }
    }
    elseif (-not $NtlFix) { return (New-NtlState 'skipped' 'Windows Update : à vérifier sur Windows démarré') }
    try {
        foreach ($folder in @($cache, $catalogs)) {
            $old = $folder + '.ntlike'
            if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Recurse -Force }
            if (-not (Test-Path -LiteralPath $folder)) { continue }
            # Un service relancé entre-temps tient encore le dossier.
            for ($try = 1; ; $try++) {
                try { Move-Item -LiteralPath $folder -Destination $old -Force -ErrorAction Stop; break }
                catch {
                    if ($try -ge 5) { throw }
                    if ($NtlOnline) { foreach ($name in @('wuauserv', 'bits', 'cryptsvc')) { Stop-Service -Name $name -Force -ErrorAction SilentlyContinue } }
                    Start-Sleep -Seconds 3
                }
            }
            Remove-Item -LiteralPath $old -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    finally { if ($NtlOnline) { foreach ($name in @('cryptsvc', 'bits', 'wuauserv')) { Start-Service -Name $name -ErrorAction SilentlyContinue } } }
    return (New-NtlState 'repaired' 'Windows Update remis à neuf')
}

# L'agent ne répond pas, par exemple quand son service est désactivé : c'est ce qu'il faut réparer, pas une raison de s'arrêter.
$script:NtlSilent = $false

function Get-NtlFailedUpdates {
    # Échecs des trente derniers jours que rien n'a réparés depuis.
    $entries = @()
    try {
        $searcher = (New-Object -ComObject 'Microsoft.Update.Session').CreateUpdateSearcher()
        $count = [Math]::Min(100, $searcher.GetTotalHistoryCount())
        if ($count -gt 0) { $entries = @($searcher.QueryHistory(0, $count) | ForEach-Object { $_ }) }
    }
    catch { $script:NtlSilent = $true; Add-NtlDetail ('Agent Windows Update : ' + (Get-NtlMessage $_)) }
    $done = @{}
    foreach ($entry in $entries) {
        if (-not $entry.Title -or $entry.Date -lt (Get-Date).AddDays(-30)) { continue }
        if ($entry.ResultCode -in @(2, 3)) { $done[[string]$entry.Title] = $true }
        elseif ($entry.ResultCode -eq 4 -and -not $done.ContainsKey([string]$entry.Title)) { $done[[string]$entry.Title] = $true; '{0} (0x{1:X8})' -f $entry.Title, $entry.HResult }
    }
}

# ----- Applications ----------------------------------------------------------

function Repair-NtlApps {
    Assert-NtlOnline
    $bad = @(Get-AppxPackage -AllUsers | Where-Object { [string]$_.Status -ne 'Ok' })
    foreach ($package in $bad) { Add-NtlDetail ($package.Name + ' : ' + $package.Status) }
    if (-not $NtlFix) {
        if ($bad.Count -gt 0) { return (New-NtlState 'damaged' ('{0} application(s) en erreur' -f $bad.Count)) }
        return (New-NtlState 'healthy' 'Applications en ordre')
    }
    # Celles de ce compte et celles de Windows : une application retirée ne revient pas.
    $packages = @(Get-AppxPackage) + @(Get-AppxPackage -AllUsers | Where-Object { [string]$_.SignatureKind -eq 'System' })
    $done = 0
    $failed = 0
    foreach ($package in @($packages | Where-Object { $_.InstallLocation -and -not $_.IsResourcePackage } | Sort-Object -Property PackageFullName -Unique)) {
        $manifest = Join-Path $package.InstallLocation 'AppxManifest.xml'
        if (-not (Test-Path -LiteralPath $manifest -PathType Leaf)) { continue }
        try { Add-AppxPackage -DisableDevelopmentMode -Register $manifest -ErrorAction Stop; $done++ }
        catch {
            # 0x80073D02 : ouverte ; 0x80073CFB, 0x80073D06 : déjà là, ou plus récente.
            if ($_.Exception.Message -match '0x80073D02|0x80073CFB|0x80073D06') { $done++; continue }
            $failed++
            Add-NtlDetail ('Non enregistrée : ' + $package.Name + ' : ' + (Get-NtlMessage $_))
        }
    }
    if ($failed -gt 0) { return (New-NtlState 'failed' ('{0} application(s) non enregistrée(s) sur {1}' -f $failed, ($done + $failed))) }
    return (New-NtlState $(if ($bad.Count -gt 0) { 'repaired' } else { 'healthy' }) ('{0} application(s) enregistrée(s)' -f $done))
}

# ----- Environnement de récupération -----------------------------------------

function Test-NtlRecovery {
    # ReAgent.xml, écrit par reagentc : le texte de « reagentc /info » dépend de la langue.
    $path = Join-Path $script:NtlWindows 'System32\Recovery\ReAgent.xml'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $false }
    try { $xml = [xml][System.IO.File]::ReadAllText($path) } catch { return $false }
    return ([string]$xml.WindowsRE.InstallState.state -eq '1')
}

function Repair-NtlRecovery {
    Assert-NtlOnline
    if (Test-NtlRecovery) { return (New-NtlState 'healthy' 'Récupération activée') }
    $winre = Join-Path $script:NtlWindows 'System32\Recovery\Winre.wim'
    $present = Test-Path -LiteralPath $winre -PathType Leaf
    if (-not $present) { Add-NtlDetail 'Winre.wim absent de Windows' }
    if (-not $NtlFix) { return (New-NtlState 'damaged' 'Récupération désactivée') }
    if (-not $present) {
        if (-not $NtlSource) { return (New-NtlState 'failed' 'Winre.wim absent : donnez l''image d''origine') }
        Use-NtlSource -Work {
            param($file, $index)
            $mount = Join-Path $NtlScratch 'Winre'
            $null = New-Item -ItemType Directory -Path $mount -Force
            $null = Mount-WindowsImage -ImagePath $file -Index $index -Path $mount -ReadOnly
            try { Copy-Item -LiteralPath (Join-Path $mount 'Windows\System32\Recovery\Winre.wim') -Destination $winre -Force }
            finally { $null = Dismount-WindowsImage -Path $mount -Discard; Remove-Item -LiteralPath $mount -Force -ErrorAction SilentlyContinue }
        }
    }
    $run = Invoke-NtlProgram 'ReAgentc.exe' @('/enable') -Minutes 15
    if (-not (Test-NtlRecovery)) { Add-NtlDetail $run.last; return (New-NtlState 'failed' ('Récupération refusée par Windows (code ' + $run.code + ')')) }
    return (New-NtlState 'repaired' 'Récupération activée')
}

# ----- Démarrage -------------------------------------------------------------

# Une lettre donnée à l'instant n'est pas encore un lecteur de PowerShell : .NET la voit.
function Test-NtlFile { param([string]$Path) return [System.IO.File]::Exists($Path) }

function Repair-NtlBoot {
    <# Fichiers de démarrage de la partition système : celle qui a démarré ce Windows ; éteint, celle de son disque. #>
    $system = $null
    if ($NtlOnline) { $system = Get-Partition | Where-Object { $_.IsSystem } | Select-Object -First 1 }
    if (-not $system) {
        $partition = Get-Partition -DriveLetter $NtlRoot.Substring(0, 1)
        $all = @(Get-Partition -DiskNumber $partition.DiskNumber)
        $system = $all | Where-Object { [string]$_.GptType -eq '{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}' } | Select-Object -First 1
        if (-not $system) { $system = $all | Where-Object { $_.IsActive } | Select-Object -First 1 }
    }
    $firmware = $(if ($system -and [string]$system.GptType) { 'UEFI' } else { 'BIOS' })
    if (-not $system) { return (New-NtlState 'failed' 'Partition de démarrage introuvable') }
    $letter = [string]$system.DriveLetter
    $given = $false
    if (-not $letter -or [int][char]$letter[0] -eq 0) {
        $null = $system | Add-PartitionAccessPath -AssignDriveLetter
        # Windows ne la montre parfois qu'un instant après l'avoir donnée.
        for ($try = 0; $try -lt 20 -and -not $given; $try++) {
            if ($try -gt 0) { Start-Sleep -Milliseconds 500 }
            $system = Get-Partition -DiskNumber $system.DiskNumber -PartitionNumber $system.PartitionNumber
            $letter = [string]$system.DriveLetter
            $given = $letter -and [int][char]$letter[0] -ne 0
        }
        if (-not $given) { return (New-NtlState 'failed' 'Partition de démarrage sans lettre de lecteur') }
    }
    try {
        $volume = $letter + ':\'
        $files = if ($firmware -eq 'UEFI') { @('EFI\Microsoft\Boot\bootmgfw.efi', 'EFI\Microsoft\Boot\BCD') } else { @('bootmgr', 'Boot\BCD') }
        $missing = @($files | Where-Object { -not (Test-NtlFile ($volume + $_)) })
        foreach ($file in $missing) { Add-NtlDetail ('Absent : ' + $file) }
        if (-not $NtlFix) {
            if ($missing.Count -gt 0) { return (New-NtlState 'damaged' 'Fichiers de démarrage absents') }
            return (New-NtlState 'healthy' ('Fichiers de démarrage présents (' + $firmware + ')'))
        }
        $run = Invoke-NtlProgram 'bcdboot.exe' @(('"' + $script:NtlWindows + '"'), '/s', ($letter + ':'), '/f', $firmware) -Minutes 15
        $missing = @($files | Where-Object { -not (Test-NtlFile ($volume + $_)) })
        if ($run.code -ne 0 -or $missing.Count -gt 0) { Add-NtlDetail $run.last; return (New-NtlState 'failed' ('Démarrage non réécrit (code ' + $run.code + ')')) }
        return (New-NtlState 'repaired' ('Fichiers de démarrage réécrits (' + $firmware + ')'))
    }
    finally { if ($given) { $system | Remove-PartitionAccessPath -AccessPath ($letter + ':\') } }
}

# ----- WMI -------------------------------------------------------------------

function Repair-NtlWmi {
    Assert-NtlOnline
    $run = Invoke-NtlProgram 'wbem\WinMgmt.exe' @('/verifyrepository') -Minutes 15
    if ($run.code -eq 0) { return (New-NtlState 'healthy' 'Référentiel WMI cohérent') }
    if (-not $NtlFix) { return (New-NtlState 'damaged' 'Référentiel WMI incohérent') }
    $null = Invoke-NtlProgram 'wbem\WinMgmt.exe' @('/salvagerepository') -Minutes 30
    $run = Invoke-NtlProgram 'wbem\WinMgmt.exe' @('/verifyrepository') -Minutes 15
    if ($run.code -eq 0) { return (New-NtlState 'repaired' 'Référentiel WMI reconstruit') }
    Add-NtlDetail $run.last
    return (New-NtlState 'failed' 'Référentiel WMI toujours incohérent')
}

# ----- Exécution -------------------------------------------------------------

function Select-NtlRepair {
    switch ($NtlRepair) {
        'store' { Repair-NtlStore }
        'files' { Repair-NtlFiles }
        'update' { Repair-NtlUpdate }
        'apps' { Repair-NtlApps }
        'recovery' { Repair-NtlRecovery }
        'boot' { Repair-NtlBoot }
        'wmi' { Repair-NtlWmi }
        default { throw ('Réparation inconnue : ' + $NtlRepair) }
    }
}

function Test-NtlHealthy { $NtlFix = $false; $seen = Select-NtlRepair; if ($seen.state -eq 'healthy') { return $seen } }

function Invoke-NtlRepair {
    try {
        $result = $null
        if ($NtlFix -and $NtlIfNeeded -and $NtlRepair -in @('update', 'boot')) {
            $result = Test-NtlHealthy
            if (-not $result) { $script:NtlDetails.Clear() }
        }
        if (-not $result) { $result = Select-NtlRepair }
    }
    catch {
        if ($_.Exception.Message -eq 'hors ligne') { $result = New-NtlState 'skipped' 'Seulement sur un Windows démarré' }
        else { $result = New-NtlState 'failed' (Get-NtlMessage $_) }
    }
    return [ordered]@{ kind = $NtlRepair; state = $result.state; text = $result.text; details = @($script:NtlDetails); restart = $script:NtlRestart }
}
