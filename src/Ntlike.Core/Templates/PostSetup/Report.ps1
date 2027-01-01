# =============================================================================
# Rapport de l'ordinateur : lit Windows et les journaux de NTLike, écrit Report.json, puis l'envoie (Windows PowerShell 4.0 et suivants).
#
# Aucun réseau pour l'écrire, aucun secret lu, aucun document d'un utilisateur. $ReportOptions vient de la construction.
# =============================================================================

$script:ReportUtf8 = New-Object System.Text.UTF8Encoding($true)
$script:ReportNotes = New-Object System.Collections.ArrayList

function Write-NtlikeLog {
    # Journal du rapport ; les fonctions du nom de l'ordinateur y écrivent aussi.
    param([Parameter(Mandatory = $true, Position = 0)][AllowEmptyString()][string]$Message, [string]$Level = 'Info')
    if (-not $script:ReportLog) { return }
    try { [System.IO.File]::AppendAllText($script:ReportLog, ('{0:yyyy-MM-dd HH:mm:ss} [{1}] {2}{3}' -f (Get-Date), $Level, $Message, "`r`n"), $script:ReportUtf8) } catch { }
}

function Get-ReportValue {
    # Valeur du Registre, ou $null.
    param([Parameter(Mandatory = $true)][string]$Key, [Parameter(Mandatory = $true)][string]$Name)
    try { return (Get-ItemProperty -LiteralPath ('Registry::' + $Key) -Name $Name -ErrorAction Stop).$Name } catch { return $null }
}

function Get-ReportCim {
    # Instances d'une classe ; rien si elle est absente ou ne répond pas en quinze secondes.
    param([Parameter(Mandatory = $true)][string]$Class, [string]$Filter, [string]$Namespace = 'root/cimv2')
    $query = @{ ClassName = $Class; Namespace = $Namespace; OperationTimeoutSec = 15; ErrorAction = 'Stop' }
    if ($Filter) { $query['Filter'] = $Filter }
    try { Get-CimInstance @query } catch { Write-NtlikeLog -Message ('{0} : {1}' -f $Class, $_.Exception.Message) -Level Warning }
}

function Get-ReportText {
    # Texte d'une ligne, coupé.
    param($Value, [int]$Length = 300)
    $text = ([string]$Value -replace '[\s\x00-\x1F]+', ' ').Trim()
    if ($text.Length -gt $Length) { $text = $text.Substring(0, $Length - 1) + [char]0x2026 }
    return $text
}

function Read-ReportFile {
    # Texte d'un fichier qu'un autre script écrit peut-être.
    param([Parameter(Mandatory = $true)][string]$Path)
    try {
        $stream = New-Object System.IO.FileStream($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]'ReadWrite, Delete')
        try { return (New-Object System.IO.StreamReader($stream, [System.Text.Encoding]::UTF8)).ReadToEnd() } finally { $stream.Dispose() }
    }
    catch { return $null }
}

function Get-ReportLog {
    # Lignes d'un journal ; sur un ordinateur cloné, sans celles que la machine de référence avait écrites avant la capture.
    param([Parameter(Mandatory = $true)][string]$Name, [string]$Since)
    foreach ($line in @(([string](Read-ReportFile -Path (Join-Path $ReportLogs ($Name + '.log')))) -split "`r?`n")) {
        if ($Since -and ([string]::CompareOrdinal($line, 0, $Since, 0, 19) -le 0)) { continue }
        $line
    }
}

function Read-ReportJson {
    param([Parameter(Mandatory = $true)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    try { return (ConvertFrom-Json -InputObject (Read-ReportFile -Path $Path)) } catch { return $null }
}

function Get-ReportDate {
    param($Value)
    if ($Value -is [datetime]) { return $Value }
    $date = [datetime]::MinValue
    if ([datetime]::TryParse([string]$Value, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::RoundtripKind, [ref]$date)) { return $date }
    return $null
}

function Get-ReportStatePath { return (Join-Path $ReportHome 'Report.state.json') }

function Get-ReportState {
    # First : premier rapport ; Reference : préparation d'une capture, dont l'image garde les journaux (Since : la même date, telle
    # qu'ils l'écrivent ; Boot : démarrage de la machine de référence) ; Stamp : ce que le dernier rapport a vu ; Sent et File : dernier
    # rapport déposé dans le dossier partagé ; Heals : une raison peut disparaître d'elle-même ; Final : plus rien à attendre ni à envoyer.
    $state = @{ First = [long]0; Reference = [long]0; Boot = [long]0; Since = ''; Stamp = ''; Sent = ''; File = ''; Expected = ''; Heals = ''; Final = '' }
    $saved = Read-ReportJson -Path (Get-ReportStatePath)
    if ($saved) {
        foreach ($name in @('First', 'Reference', 'Boot')) { if ($saved.$name) { $state[$name] = [long]$saved.$name } }
        foreach ($name in @('Since', 'Stamp', 'Sent', 'File', 'Expected', 'Heals', 'Final')) { if ($saved.$name) { $state[$name] = [string]$saved.$name } }
    }
    return $state
}

function Save-ReportState {
    param([Parameter(Mandatory = $true)][hashtable]$State)
    try { [System.IO.File]::WriteAllText((Get-ReportStatePath), (ConvertTo-Json -InputObject $State -Compress), $script:ReportUtf8) }
    catch { Write-NtlikeLog -Message ('État non écrit : {0}' -f $_.Exception.Message) -Level Warning }
}

function Get-ReportStamp {
    # Change dès qu'une phase avance, qu'une étape en attente finit, que Windows redémarre ou que le nom ou le domaine change.
    param([Parameter(Mandatory = $true)][hashtable]$State)
    $parts = @([string](Get-ReportBoot).Ticks)
    foreach ($key in @('ActiveComputerName', 'ComputerName')) { $parts += [string](Get-ReportValue -Key ('HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\ComputerName\' + $key) -Name 'ComputerName') }
    foreach ($system in @(Get-ReportCim -Class 'Win32_ComputerSystem' | Select-Object -First 1)) { $parts += '{0} {1}' -f $system.PartOfDomain, $system.Domain }
    foreach ($folder in @($ReportLogs, (Join-Path $ReportRoot 'State'), (Join-Path $ReportRoot 'State\Waiting'))) {
        foreach ($file in @(Get-ChildItem -LiteralPath $folder -File -Force -ErrorAction SilentlyContinue | Sort-Object -Property Name)) {
            if (($file.Name -like '*.result.json') -or ($folder -ne $ReportLogs)) { $parts += $file.Name + $file.LastWriteTimeUtc.Ticks }
        }
    }
    foreach ($file in @(Get-ReportUserResults -Reference $State.Reference)) { $parts += [string]$file.LastWriteTimeUtc.Ticks }
    $parts += [string](Test-Path -LiteralPath $ReportFirstLogon)
    return [string]::Join('|', $parts)
}

function Get-ReportBoot {
    if (-not $script:ReportBoot) {
        $system = Get-ReportCim -Class 'Win32_OperatingSystem' | Select-Object -First 1
        $script:ReportBoot = [datetime]::MinValue
        if ($system -and $system.LastBootUpTime) { $script:ReportBoot = [datetime]$system.LastBootUpTime }
    }
    return $script:ReportBoot
}

function Test-ReportMutex {
    param([Parameter(Mandatory = $true)][string]$Name)
    foreach ($prefix in $ReportMutexPrefixes) {
        $found = $null
        try { if ([System.Threading.Mutex]::TryOpenExisting(($prefix + $Name), [ref]$found)) { $found.Dispose(); return $true } }
        catch [System.UnauthorizedAccessException] { return $true }
        catch { }
    }
    return $false
}

function Get-ReportPhases {
    # Phases d'après leurs fichiers de résultat, dans l'ordre. Celles de la machine de référence d'une image capturée sont marquées.
    param([long]$Reference)
    $phases = @(foreach ($file in @(Get-ChildItem -LiteralPath $ReportLogs -Filter '*.result.json' -File -Force -ErrorAction SilentlyContinue)) {
            $result = Read-ReportJson -Path $file.FullName
            if (-not $result) { continue }
            $started = Get-ReportDate -Value $result.started
            $ended = Get-ReportDate -Value $result.ended
            if ((-not $started) -or (-not $ended)) { continue }
            New-Object psobject -Property @{
                Name = [string]$result.script; Started = $started; Ended = $ended; ExitCode = [int]$result.exitCode; Aborted = [bool]$result.aborted
                Restarting = [bool]$result.restartPending; Restarts = [int]$result.restarts; Steps = @($result.steps | Where-Object { $_ })
                Reference = ($file.LastWriteTimeUtc.Ticks -le $Reference)
            }
        })
    return @($phases | Sort-Object -Property Started)
}

function Get-ReportSoftware {
    # Dernier résultat de chaque logiciel : dans l'image, repris plus tard ou par un snapin. Plusieurs logiciels peuvent porter le même nom,
    # un par modèle : dans une phase, le pire résultat compte ; « ignoré » n'en remplace aucun, une reprise réussie seulement un report.
    param([object[]]$Phases)
    $ranks = @{ Failed = 3; Deferred = 2; Succeeded = 1; Skipped = 0 }
    $found = @{}
    $deferred = @{}
    $names = New-Object System.Collections.ArrayList
    foreach ($phase in $Phases) {
        $here = @{}
        foreach ($step in $phase.Steps) {
            if ([string]$step.name -notmatch '^Logiciel(?: \d+| reporté)? : (.+)$') { continue }
            $name = $Matches[1]
            if (($step.status -eq 'Deferred') -and ($phase.Name -ne 'Deferred')) { $deferred[$name] = $true }
            if (-not $found.ContainsKey($name)) { $null = $names.Add($name) }
            elseif ($step.status -eq 'Skipped') { continue }
            elseif ($here.ContainsKey($name) -and ($ranks[[string]$step.status] -le $ranks[[string]$found[$name].state])) { continue }
            elseif (($phase.Name -eq 'Deferred') -and ($found[$name].state -eq 'Failed') -and $deferred.ContainsKey($name)) { continue }
            $here[$name] = $true
            $found[$name] = [ordered]@{ name = $name; state = [string]$step.status; message = (Get-ReportText -Value $step.message); seconds = [int]$step.seconds }
        }
    }
    foreach ($name in $names) { $found[$name] }
}

function Get-ReportUserResults {
    # Fichiers de résultat de la phase faite pour chaque utilisateur, dans son profil ; ceux de la machine de référence n'en sont pas.
    param([long]$Reference)
    if ($ReportOptions.UserSoftware.Count -eq 0) { return }
    foreach ($account in @(Get-ReportCim -Class 'Win32_UserProfile' -Filter 'Special = FALSE')) {
        if (-not $account.LocalPath) { continue }
        $file = Get-Item -LiteralPath (Join-Path ([string]$account.LocalPath) 'AppData\Local\NTLike\UserFirstLogon.result.json') -Force -ErrorAction SilentlyContinue
        if (($file -is [System.IO.FileInfo]) -and ($file.Length -lt 1MB) -and ($file.LastWriteTimeUtc.Ticks -gt $Reference)) { $file }
    }
}

function Get-ReportUserSoftware {
    # Logiciels installés pour chaque utilisateur. Ces résultats appartiennent aux utilisateurs : seuls l'état et les noms que le preset
    # connaît en sont retenus.
    param([object[]]$Results)
    foreach ($name in $ReportOptions.UserSoftware) {
        $states = @(foreach ($result in $Results) {
                Get-ReportSoftware -Phases @(New-Object psobject -Property @{ Name = 'User'; Steps = @($result.steps | Where-Object { $_ }) }) | Where-Object { $_.name -eq $name } | ForEach-Object { $_.state }
            })
        $failures = @($states | Where-Object { $_ -eq 'Failed' }).Count
        $state = 'Pending'
        $message = ''
        if ($failures -gt 0) { $state = 'Failed'; $message = 'échec pour {0} utilisateur{1}' -f $failures, $(if ($failures -gt 1) { 's' }) }
        elseif ($states -contains 'Succeeded') { $state = 'Succeeded' }
        elseif ($states -contains 'Skipped') { $state = 'Skipped' }
        [ordered]@{ name = $name; state = $state; message = $message; seconds = 0 }
    }
}

function Get-ReportWaiting {
    # Étapes gardées pour un prochain démarrage (jonction, nom) : leur raison est à la fin de leur journal. Le fichier lui-même,
    # qui peut contenir un mot de passe, n'est pas lu.
    param([string]$Since)
    foreach ($step in @(@('DomainJoin', 'Jonction au domaine'), @('ComputerName', 'Nom de l''ordinateur'))) {
        if (-not (Test-Path -LiteralPath (Join-Path $ReportRoot ('State\Waiting\{0}.ps1' -f $step[0])) -PathType Leaf)) { continue }
        $reason = ''
        $pattern = 'en attente : (.+?)\.?$'
        foreach ($log in @($step[0], 'PostSetup')) {
            foreach ($line in @(Get-ReportLog -Name $log -Since $Since)) { if ($line -match $pattern) { $reason = $Matches[1] } }
            if ($reason) { break }
        }
        if ($reason) { '{0} en attente : {1}' -f $step[1], (Get-ReportText -Value $reason) } else { '{0} en attente' -f $step[1] }
    }
}

function Get-ReportDevices {
    # Périphériques que Windows ne fait pas marcher. Désactivé (22) ou absent (45) : un choix, pas un problème.
    foreach ($device in @(Get-ReportCim -Class 'Win32_PnPEntity' -Filter 'ConfigManagerErrorCode <> 0')) {
        $code = [int]$device.ConfigManagerErrorCode
        if (($code -eq 0) -or ($code -eq 22) -or ($code -eq 45)) { continue }
        $id = ''
        foreach ($hardware in @($device.HardwareID)) { if ($hardware) { $id = [string]$hardware; break } }
        if (-not $id) { $id = [string]$device.PNPDeviceID }
        $name = Get-ReportText -Value $device.Name -Length 80
        $ignored = $false
        foreach ($pattern in $ReportOptions.IgnoredDevices) { if (($id -like $pattern) -or ($name -like $pattern) -or ([string]$device.PNPDeviceID -like $pattern)) { $ignored = $true } }
        if (-not $ignored) { [ordered]@{ name = $name; id = (Get-ReportText -Value $id -Length 120); class = [string]$device.PNPClass; code = $code } }
    }
}

function Get-ReportExpectedName {
    # Nom voulu par le preset. Un nom déjà atteint reste attendu : la carte qui l'a donné peut être débranchée depuis.
    param([Parameter(Mandatory = $true)][hashtable]$State)
    if ($ReportOptions.Name) { return $ReportOptions.Name }
    if ($ReportOptions.AsksName) { return (Get-NtlikeAskedName -Root $ReportRoot).Name }
    if (-not $ReportOptions.NameRule) { return '' }
    if ($State.Expected) { return $State.Expected }
    try {
        # Deux calculs différents : le nom est tiré au sort, il ne peut pas être connu d'avance.
        $first = [string](& $ReportOptions.NameRule)
        if ($first -and ($first -eq [string](& $ReportOptions.NameRule))) { return $first }
    }
    catch { Write-NtlikeLog -Message ('Nom attendu : {0}' -f $_.Exception.Message) -Level Warning }
    return ''
}

function Get-ReportFogClient {
    # Client FOG : agent (service fog-agent) ou client historique (FOGService). Un agent sans numéro d'hôte n'est pas encore accepté.
    foreach ($name in @('fog-agent', 'FOGService')) {
        $service = Get-ReportCim -Class 'Win32_Service' -Filter ("Name = '{0}'" -f $name) | Select-Object -First 1
        if (-not $service) { continue }
        $client = [ordered]@{ client = $name; running = ([string]$service.State -eq 'Running'); version = ''; server = ''; approved = $null }
        if ([string]$service.PathName -match '^\s*"?([^"]+?\.exe)') { try { $client.version = [string][System.Diagnostics.FileVersionInfo]::GetVersionInfo($Matches[1]).ProductVersion } catch { } }
        $folder = Join-Path $env:ProgramData 'FOG\agent'
        $settings = $(if ($name -eq 'fog-agent') { Read-ReportJson -Path (Join-Path $folder 'config.json') } elseif ($service.PathName) { Read-ReportJson -Path (Join-Path (Split-Path -Parent ([string]$service.PathName).Trim('"')) 'settings.json') })
        if ($settings) {
            if ($name -eq 'fog-agent') {
                $client.server = [string]$settings.server_url
                $client.approved = ([int]$settings.host_id -gt 0) -and (Test-Path -LiteralPath (Join-Path $folder 'cert.pem') -PathType Leaf)
            }
            elseif ($settings.Server) { $client.server = [string]$settings.Server + [string]$settings.WebRoot }
        }
        return $client
    }
    return $null
}

function Get-ReportFirmware {
    # Démarrage UEFI : vrai, faux, ou rien s'il reste inconnu. PEFirmwareType manque dans certains Windows (Server 2025) ; l'état du démarrage
    # sécurisé n'existe qu'avec UEFI.
    param($SecureBoot)
    switch ([string](Get-ReportValue -Key 'HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control' -Name 'PEFirmwareType')) { '1' { return $false } '2' { return $true } }
    if ($null -ne $SecureBoot) { return $true }
    try {
        $api = Add-Type -Namespace NTLike -Name ReportFirmware -PassThru -MemberDefinition '[DllImport("kernel32.dll")] public static extern bool GetFirmwareType(ref uint type);'
        $kind = [uint32]0
        if ($api::GetFirmwareType([ref]$kind)) { switch ($kind) { 1 { return $false } 2 { return $true } } }
    }
    catch { Write-NtlikeLog -Message ('Type de démarrage : {0}' -f $_.Exception.Message) -Level Warning }
    return $null
}

function Get-ReportSecurity {
    $start = [ordered]@{ uefi = $null; secureBoot = $null; tpm = ''; bitLocker = '' }
    $secure = Get-ReportValue -Key 'HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\SecureBoot\State' -Name 'UEFISecureBootEnabled'
    if ($null -ne $secure) { $start.secureBoot = ([int]$secure -eq 1) }
    $start.uefi = Get-ReportFirmware -SecureBoot $secure
    $tpm = Get-ReportCim -Class 'Win32_Tpm' -Namespace 'root/cimv2/Security/MicrosoftTpm' | Select-Object -First 1
    if ($tpm) { $start.tpm = ([string]$tpm.SpecVersion -split ',')[0].Trim() }
    $volume = Get-ReportCim -Class 'Win32_EncryptableVolume' -Namespace 'root/cimv2/Security/MicrosoftVolumeEncryption' -Filter ("DriveLetter = '{0}'" -f $env:SystemDrive) | Select-Object -First 1
    if ($volume) { $start.bitLocker = $(switch ([int]$volume.ProtectionStatus) { 1 { 'on' } 2 { 'locked' } default { 'off' } }) }
    return $start
}

function Get-ReportSecrets {
    # Dernier contrôle des secrets de la post-installation : emplacements où il en reste, jamais leur valeur.
    param([string]$Since)
    $last = ''
    $places = @()
    foreach ($name in @('PostSetup', 'FirstLogon', 'Deferred', 'CloneSetup')) {
        $current = ''
        $found = @()
        foreach ($line in @(Get-ReportLog -Name $name -Since $Since)) {
            if ($line -notmatch '^(\S+ \S+) \[\w+\] (?:Secret encore présent : (.+)|Contrôle des secrets : aucun.*)$') { continue }
            if ($Matches[1] -ne $current) { $found = @() }
            $current = $Matches[1]
            if ($Matches[2]) { $found += (Get-ReportText -Value $Matches[2] -Length 160) }
        }
        if ($current -and ($current -ge $last)) { $last = $current; $places = $found }
    }
    return $places
}

function Get-ReportJournal {
    # Dernières lignes d'erreur et d'avertissement des journaux ; avant l'échec d'une étape, ce que son programme a écrit sur sa sortie
    # d'erreur (la post-installation n'écrit pas dans ses journaux la sortie d'un programme qui a reçu un secret).
    param([string]$Since)
    $found = New-Object System.Collections.ArrayList
    foreach ($name in @('PostSetup', 'FirstLogon', 'Deferred', 'DomainJoin', 'ComputerName', 'CloneSetup')) {
        $said = @()
        $reading = $false
        foreach ($line in @(Get-ReportLog -Name $name -Since $Since)) {
            if ($line -notmatch '^(\S+ \S+) \[(\w+)\] (.+)$') { continue }
            $date = $Matches[1]
            $level = $Matches[2]
            $text = $Matches[3]
            if ($level -eq 'INFO') {
                if (($text -like 'Exécution : *') -or ($text -like '>>> *')) { $said = @(); $reading = $false }
                elseif ($text -like 'Sortie * (fin) :') { $reading = $text -like 'Sortie d''erreur*' }
                elseif ($reading -and ($text -match '^\s+\| (.*\w.*)$')) { $said = @(@($said) + $Matches[1] | Select-Object -Last 3) }
                continue
            }
            if (@('ERREUR', 'AVERTISSEMENT', 'Error', 'Warning') -notcontains $level) { continue }
            foreach ($part in @(@($said) + $text)) { $null = $found.Add((New-Object psobject -Property @{ Date = $date; Index = $found.Count; Text = ('{0} {1} : {2}' -f $date, $name, (Get-ReportText -Value $part -Length 240)) })) }
            $said = @()
        }
    }
    return @($found | Sort-Object -Property Date, Index | Select-Object -Last 15 | ForEach-Object { $_.Text })
}

function Get-ReportDifferences {
    <#
    .SYNOPSIS
        Différences entre Windows et le preset, lues par Installed.ps1 dans son propre processus ; $null si la comparaison n'a pas eu lieu.
    #>
    param([int]$Minutes = 7)
    $script = @((Join-Path $ReportRoot 'Installed\Installed.ps1'), (Join-Path $PSScriptRoot 'Installed.ps1')) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (-not $script) { $null = $script:ReportNotes.Add('Comparaison avec le preset absente'); return $null }
    $output = Join-Path $ReportHome 'Compared.json'
    $process = New-Object System.Diagnostics.Process
    try {
        Remove-Item -LiteralPath $output -Force -ErrorAction SilentlyContinue
        $process.StartInfo.FileName = (Get-Process -Id $PID).Path
        $process.StartInfo.Arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -Action Check -Output "{1}"' -f $script, $output
        $process.StartInfo.UseShellExecute = $false
        $process.StartInfo.CreateNoWindow = $true
        # Rien de ce script ne va dans la sortie que FOG garde.
        $process.StartInfo.RedirectStandardOutput = $true
        $process.StartInfo.RedirectStandardError = $true
        $null = $process.Start()
        $errors = $process.StandardError.ReadToEndAsync()
        $null = $process.StandardOutput.ReadToEndAsync()
        if (-not $process.WaitForExit($Minutes * 60000)) {
            $process.Kill()
            throw ('plus de {0} minutes' -f $Minutes)
        }
        $read = Read-ReportJson -Path $output
        if (-not $read) { throw (Get-ReportText -Value $errors.Result -Length 160) }
        return $read
    }
    catch {
        Write-NtlikeLog -Message ('Comparaison avec le preset : {0}' -f $_.Exception.Message) -Level Warning
        $null = $script:ReportNotes.Add('Comparaison avec le preset impossible')
        return $null
    }
    finally {
        $process.Dispose()
        Remove-Item -LiteralPath $output -Force -ErrorAction SilentlyContinue
    }
}

function New-Report {
    <#
    .SYNOPSIS
        Rapport de l'ordinateur et son verdict : right (conforme), review (à vérifier) ou failed (échec).
    .DESCRIPTION
        $script:ReportRunning dit que la phase système n'est pas finie ; $script:ReportUnfinished, qu'elle ou un redémarrage est encore à
        venir ; $script:ReportSettled, que plus rien ne changera de lui-même ; $script:ReportHeals, qu'une raison peut disparaître sans
        trace (service, pilote, réseau) : le rapport est alors refait à chaque passage de sa tâche, pendant une semaine.
    #>
    param([Parameter(Mandatory = $true)][hashtable]$State, [Parameter(Mandatory = $true)][string]$Trigger)

    $failed = New-Object System.Collections.ArrayList
    $review = New-Object System.Collections.ArrayList
    $waiting = New-Object System.Collections.ArrayList
    $script:ReportRunning = $false
    $script:ReportUnfinished = $false
    $script:ReportSettled = $true
    $script:ReportHeals = $false
    $days = ([DateTime]::UtcNow.Ticks - $State.First) / [TimeSpan]::TicksPerDay

    $windows = 'HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $identity = 'HKEY_LOCAL_MACHINE\SOFTWARE\NTLike\Build'
    $system = Get-ReportCim -Class 'Win32_ComputerSystem' | Select-Object -First 1
    $bios = Get-ReportCim -Class 'Win32_BIOS' | Select-Object -First 1
    $product = Get-ReportCim -Class 'Win32_ComputerSystemProduct' | Select-Object -First 1
    $phases = @(Get-ReportPhases -Reference $State.Reference)

    # Phase système
    $stateFolder = Join-Path $ReportRoot 'State'
    # Snapin sur un ordinateur dont l'image ne vient pas de NTLike : rien du preset n'y est attendu.
    $ours = (Test-Path -LiteralPath $ReportScript -PathType Leaf) -or (Test-Path -LiteralPath $stateFolder -PathType Container) -or [bool](Get-ReportValue -Key $identity -Name 'Id')
    if (-not $ours) { $null = $review.Add('Image faite sans NTLike') }
    $done = Test-Path -LiteralPath (Join-Path $stateFolder 'PostSetup.done') -PathType Leaf
    if ($done -and (Test-Path -LiteralPath (Join-Path $stateFolder 'PostSetup.resume.json') -PathType Leaf)) { $done = $false }
    if ($ours -and (-not $done)) {
        $running = Test-ReportMutex -Name 'NTLike-PostSetup'
        if ((-not $running) -and (((Get-Date) - (Get-ReportBoot)).TotalMinutes -gt 30) -and ((Get-ReportBoot) -ne [datetime]::MinValue)) {
            $log = Get-Item -LiteralPath (Join-Path $ReportLogs 'PostSetup.log') -Force -ErrorAction SilentlyContinue
            $started = ($log -and ($log.LastWriteTimeUtc.Ticks -gt $State.Reference)) -or (Test-Path -LiteralPath (Join-Path $stateFolder 'PostSetup.resume.json') -PathType Leaf)
            $null = $failed.Add($(if ($started -or (@($phases | Where-Object { $_.Name -eq 'PostSetup' }).Count -gt 0)) { 'Post-installation interrompue' } else { 'Post-installation jamais exécutée' }))
        }
        else { $null = $waiting.Add('Post-installation en cours'); $script:ReportRunning = $true }
    }

    $restart = Get-Item -LiteralPath (Join-Path $stateFolder 'PostSetup.restart') -Force -ErrorAction SilentlyContinue
    # Daté du futur, ce redémarrage a eu lieu : l'horloge a été remise à l'heure depuis.
    $restarting = $restart -and ($restart.LastWriteTime -gt (Get-ReportBoot)) -and ([Math]::Abs(((Get-Date).ToUniversalTime() - $restart.LastWriteTimeUtc).TotalMinutes) -lt 10)
    # Clé volatile de PostSetup.ps1 : tant qu'elle existe, Windows n'a pas redémarré, quelle que soit l'horloge.
    $since = Get-ReportValue -Key 'HKLM\SOFTWARE\NTLikeFinalRestart' -Name 'Uptime'
    if ($null -ne $since) {
        # Compteur de 32 bits : négatif après 24,9 jours sans redémarrage, il repart de zéro après 49,7 jours.
        $restarting = (((([long][Environment]::TickCount - [long]$since) % 4294967296) + 4294967296) % 4294967296) -lt 600000
    }
    if ($restarting -or (Test-Path -LiteralPath (Join-Path $stateFolder 'PostSetup.restart-owed') -PathType Leaf)) { $script:ReportRunning = $true }
    $script:ReportUnfinished = $script:ReportRunning

    # Étapes en échec ; celle d'un logiciel est dite avec lui.
    foreach ($phase in $phases) {
        if ($phase.Reference -or ($phase.Name -like 'Snapin-*')) { continue }
        foreach ($step in $phase.Steps) {
            if (($step.status -eq 'Failed') -and ([string]$step.name -notmatch '^Logiciel(?: \d+| reporté)? : ')) { $null = $failed.Add(('{0} : {1}' -f (Get-ReportText -Value $step.name -Length 80), (Get-ReportText -Value $step.message)).TrimEnd(' ', ':')) }
        }
        if ($phase.ExitCode -eq 3) { $null = $failed.Add(('{0} arrêté par une erreur' -f $phase.Name)) }
    }

    # Logiciels
    $software = @(Get-ReportSoftware -Phases $phases)
    foreach ($item in $software) {
        if ($item.state -eq 'Failed') { $null = $failed.Add(('{0} : {1}' -f $item.name, $(if ($item.message) { $item.message } else { 'échec' }))) }
        elseif ($item.state -eq 'Deferred') { $null = $waiting.Add(('{0} en attente' -f $item.name)) }
        elseif (($item.state -eq 'Skipped') -and ($item.message -like '*échec bloquant*')) { $null = $failed.Add(('{0} : non installé' -f $item.name)) }
    }
    $known = @($software | ForEach-Object { $_.name })
    $firstLogonDone = Test-Path -LiteralPath $ReportFirstLogon -PathType Leaf
    foreach ($item in $ReportOptions.Software) {
        if ((-not $ours) -or ($known -contains $item)) { continue }
        $software += [ordered]@{ name = $item; state = 'Missing'; message = ''; seconds = 0 }
        if ($done) { $null = $failed.Add(('{0} : non installé' -f $item)) }
    }
    foreach ($item in $ReportOptions.LogonSoftware) {
        if ((-not $ours) -or ($known -contains $item)) { continue }
        $software += [ordered]@{ name = $item; state = $(if ($firstLogonDone) { 'Missing' } else { 'Pending' }); message = ''; seconds = 0 }
        if ($firstLogonDone) { $null = $failed.Add(('{0} : non installé' -f $item)) }
    }
    if ($ours -and (-not $firstLogonDone) -and (($ReportOptions.FirstLogon -and ($State.Reference -eq 0)) -or (@($software | Where-Object { $_.state -eq 'Pending' }).Count -gt 0))) { $null = $waiting.Add('Première session attendue') }
    if ($ours -and ($ReportOptions.UserSoftware.Count -gt 0)) {
        # Fait à la première session de chaque utilisateur : l'ordinateur n'attend personne, mais le premier résultat est dit.
        $results = @(Get-ReportUserResults -Reference $State.Reference | ForEach-Object { Read-ReportJson -Path $_.FullName } | Where-Object { $_ })
        if ($results.Count -eq 0) { $script:ReportSettled = $false }
        foreach ($item in @(Get-ReportUserSoftware -Results $results)) {
            $software += $item
            if ($item.state -eq 'Failed') { $null = $failed.Add(('{0} : {1}' -f $item.name, $item.message)) }
        }
    }

    # Nom
    $current = [string](Get-ReportValue -Key 'HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\ComputerName\ActiveComputerName' -Name 'ComputerName')
    if (-not $current) { $current = [string]$env:COMPUTERNAME }
    $next = [string](Get-ReportValue -Key 'HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName' -Name 'ComputerName')
    $expected = [string](Get-ReportExpectedName -State $State)
    $kept = @(Get-ReportWaiting -Since $State.Since)
    foreach ($line in $kept) { $null = $waiting.Add($line) }
    if ($next -and ($next -ne $current)) { $null = $waiting.Add(('Redémarrage attendu pour le nom {0}' -f $next)); $script:ReportUnfinished = $true }
    elseif ($expected -and ($expected -ne $current) -and ($kept.Count -eq 0) -and (-not $script:ReportUnfinished)) { $null = $review.Add(('Nom {0} au lieu de {1}' -f $current, $expected)) }
    if ($expected -eq $current) { $State.Expected = $expected }

    # Domaine
    $domain = [ordered]@{ joined = $false; name = ''; unit = ''; channel = $null; expected = [string]$ReportOptions.Domain; expectedUnit = [string]$ReportOptions.Unit }
    if ($system) {
        $domain.joined = [bool]$system.PartOfDomain
        $domain.name = [string]$system.Domain
    }
    if ($domain.joined) {
        $place = [string](Get-ReportValue -Key 'HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy\State\Machine' -Name 'Distinguished-Name')
        if ($place -match '^CN=[^,]+(?<!\\),(.+)$') { $domain.unit = $Matches[1] }
        if (-not $script:ReportUnfinished) { try { $domain.channel = [bool](Test-ComputerSecureChannel -ErrorAction Stop) } catch { Write-NtlikeLog -Message ('Canal sécurisé : {0}' -f $_.Exception.Message) -Level Warning } }
        if ($domain.channel -eq $false) { $script:ReportHeals = $true; $null = $review.Add(('Canal sécurisé avec {0} non établi' -f $domain.name)) }
    }
    if ($domain.expected -and (-not $script:ReportUnfinished) -and ($kept.Count -eq 0)) {
        if (-not $domain.joined) {
            # Jonction faite par le client FOG : elle vient après la post-installation.
            if ($ReportOptions.FogJoins -and ((([DateTime]::UtcNow.Ticks - $State.First) / [TimeSpan]::TicksPerHour) -lt 24)) { $null = $waiting.Add(('Jonction au domaine {0} en attente du client FOG' -f $domain.expected)) }
            else { $null = $failed.Add(('Non joint au domaine {0}' -f $domain.expected)) }
        }
        elseif (($domain.name -ne $domain.expected) -and ($domain.name -notlike ($domain.expected + '.*'))) { $null = $review.Add(('Domaine {0} au lieu de {1}' -f $domain.name, $domain.expected)) }
        elseif ($domain.expectedUnit -and $domain.unit -and ($domain.unit.Replace(', ', ',') -ne $domain.expectedUnit.Replace(', ', ','))) { $null = $review.Add(('Unité {0} au lieu de {1}' -f $domain.unit, $domain.expectedUnit)) }
        elseif ($domain.expectedUnit -and (-not $domain.unit)) { $script:ReportSettled = $false }
    }

    # Client FOG
    $fog = Get-ReportFogClient
    if ($ReportOptions.FogClient -and $done -and ($Trigger -ne 'Snapin')) {
        if (-not $fog) { $null = $failed.Add('Client FOG absent') }
        elseif (-not $fog.running) { $script:ReportHeals = $true; $null = $review.Add('Client FOG arrêté') }
        elseif ($fog.approved -eq $false) { $null = $waiting.Add('Client FOG en attente d''acceptation') }
    }
    # FOG donne le nom quand le preset n'en veut pas un : le rapport n'est définitif qu'après un jour.
    if (($ReportOptions.FogClient -or $fog) -and (-not $expected) -and ($days -lt 1)) { $script:ReportSettled = $false }

    # Pilotes
    $devices = @(Get-ReportDevices)
    if ($devices.Count -gt 0) { $script:ReportHeals = $true }
    $missing = @($devices | Where-Object { $_.code -eq 28 })
    if ($missing.Count -gt 0) { $null = $review.Add(('{0} pilote{2} manquant{2} : {1}' -f $missing.Count, (@($missing | Select-Object -First 3 | ForEach-Object { if ($_.name) { $_.name } else { $_.id } }) -join ', '), $(if ($missing.Count -gt 1) { 's' }))) }
    if ($devices.Count -gt $missing.Count) { $null = $review.Add(('{0} périphérique{2} en erreur : {1}' -f ($devices.Count - $missing.Count), (@($devices | Where-Object { $_.code -ne 28 } | Select-Object -First 3 | ForEach-Object { '{0} (code {1})' -f $(if ($_.name) { $_.name } else { $_.id }), $_.code }) -join ', '), $(if (($devices.Count - $missing.Count) -gt 1) { 's' }))) }

    # Disque et secrets
    $disk = [ordered]@{ size = [long]0; free = [long]0 }
    $drive = Get-ReportCim -Class 'Win32_LogicalDisk' -Filter ("DeviceID = '{0}'" -f $env:SystemDrive) | Select-Object -First 1
    if ($drive) {
        $disk.size = [long]$drive.Size
        $disk.free = [long]$drive.FreeSpace
        if ($disk.free -lt 5GB) { $null = $review.Add(('Espace libre : {0} Go' -f [Math]::Round($disk.free / 1GB, 1).ToString([System.Globalization.CultureInfo]::GetCultureInfo('fr-FR')))) }
    }
    foreach ($place in @(Get-ReportSecrets -Since $State.Since)) { $script:ReportHeals = $true; $null = $review.Add(('Secret encore présent : {0}' -f $place)) }

    # Windows comparé au preset, une fois que plus rien n'attend ; à la fin de la post-installation, la tâche le fera.
    $differences = @()
    $script:ReportCompareLater = $false
    if ($ReportOptions.Compare) {
        if ($script:ReportUnfinished -or ($waiting.Count -gt 0) -or ($Trigger -eq 'PostSetup')) { $script:ReportCompareLater = $true; $script:ReportSettled = $false }
        else {
            $compared = Get-ReportDifferences
            if ($compared) {
                $differences = @($compared.differences)
                foreach ($note in @($compared.notes)) { $null = $script:ReportNotes.Add([string]$note) }
                if ($compared.incomplete) { $null = $review.Add('Comparaison avec le preset incomplète') }
                if ($differences.Count -gt 0) { $null = $review.Add(('{0} différence{1} avec le preset : {2}{3}' -f $differences.Count, $(if ($differences.Count -gt 1) { 's' }), (@($differences | Select-Object -First 3 | ForEach-Object { Get-ReportText -Value $_.name -Length 60 }) -join ', '), $(if ($differences.Count -gt 3) { [string][char]0x2026 }))) }
            }
        }
    }

    $verdict = 'right'
    if ($failed.Count -gt 0) { $verdict = 'failed' }
    elseif (($review.Count -gt 0) -or ($waiting.Count -gt 0)) { $verdict = 'review' }
    if ($days -ge 7) { $script:ReportHeals = $false }
    if (($waiting.Count -gt 0) -or $script:ReportHeals) { $script:ReportSettled = $false }

    $addresses = @()
    $networks = @()
    foreach ($card in @(Get-ReportCim -Class 'Win32_NetworkAdapter' -Filter 'PhysicalAdapter = TRUE')) {
        $address = ([string]$card.MACAddress -replace '[^0-9A-Fa-f]', '').ToUpperInvariant()
        if (($address.Length -eq 12) -and ([string]$card.PNPDeviceID -notmatch '^(ROOT|SWD|BTH)\\') -and ($addresses -notcontains $address)) { $addresses += $address }
    }
    foreach ($card in @(Get-ReportCim -Class 'Win32_NetworkAdapterConfiguration' -Filter 'IPEnabled = TRUE')) {
        foreach ($address in @($card.IPAddress)) { if ($address -and ($address -notlike 'fe80:*') -and ($address -notlike '169.254.*')) { $networks += [string]$address } }
    }
    $uuid = ''
    if ($product) { $uuid = [string]$product.UUID }
    # Identifiant de l'ordinateur : celui de son firmware, sinon une adresse.
    $key = ($uuid -replace '[^0-9A-Fa-f]', '').ToUpperInvariant()
    if ($key -match '^(.)\1*$|^03000200') { $key = '' }
    if ((-not $key) -and ($addresses.Count -gt 0)) { $key = [string]$addresses[0] }

    $installed = $null
    $seconds = Get-ReportValue -Key $windows -Name 'InstallDate'
    if ($seconds) { $installed = ([datetime]'1970-01-01').AddSeconds([long]$seconds).ToString('s') + 'Z' }
    $journal = @()
    if ($verdict -ne 'right') { $journal = @(Get-ReportJournal -Since $State.Since) }
    return [ordered]@{
        format = 1
        kind = 'ntlike-computer'
        written = (Get-Date).ToString('yyyy-MM-ddTHH:mm:sszzz', [System.Globalization.CultureInfo]::InvariantCulture)
        trigger = $Trigger
        key = $key
        verdict = $verdict
        reasons = @($failed.ToArray() + $review.ToArray() | Select-Object -Unique)
        waiting = @($waiting.ToArray() | Select-Object -Unique)
        notes = $script:ReportNotes.ToArray()
        image = [ordered]@{
            id = [string](Get-ReportValue -Key $identity -Name 'Id')
            preset = $(if (Get-ReportValue -Key $identity -Name 'Preset') { [string](Get-ReportValue -Key $identity -Name 'Preset') } else { $ReportOptions.Preset })
            date = [string](Get-ReportValue -Key $identity -Name 'Date')
            tool = [string](Get-ReportValue -Key $identity -Name 'Version')
            edition = [string](Get-ReportValue -Key $windows -Name 'EditionID')
            release = [string](Get-ReportValue -Key $windows -Name 'DisplayVersion')
            version = ('10.0.{0}.{1}' -f (Get-ReportValue -Key $windows -Name 'CurrentBuildNumber'), (Get-ReportValue -Key $windows -Name 'UBR'))
            installed = $installed
        }
        computer = [ordered]@{
            manufacturer = $(if ($system) { Get-ReportText -Value $system.Manufacturer -Length 60 } else { '' })
            model = $(if ($system) { Get-ReportText -Value $system.Model -Length 80 } else { '' })
            serial = $(if ($bios) { Get-ReportText -Value $bios.SerialNumber -Length 60 } else { '' })
            addresses = @($addresses)
            networks = @($networks)
        }
        name = [ordered]@{ current = $current; next = $(if ($next -ne $current) { $next } else { '' }); expected = $expected }
        domain = $domain
        fog = $fog
        devices = @($devices)
        differences = @($differences)
        software = @($software)
        phases = @(foreach ($phase in $phases) {
                if ($phase.Name -like 'Snapin-*') { continue }
                [ordered]@{ name = $phase.Name; started = $phase.Started.ToString('yyyy-MM-ddTHH:mm:sszzz', [System.Globalization.CultureInfo]::InvariantCulture); seconds = [int]($phase.Ended - $phase.Started).TotalSeconds; exitCode = $phase.ExitCode; restarts = $phase.Restarts; reference = $phase.Reference }
            })
        start = Get-ReportSecurity
        secureBoot = $(try { Get-NtlikeSecureBoot } catch { $null })
        disk = $disk
        journal = @($journal)
    }
}

function Get-ReportCode {
    # Forme courte du rapport pour FOG, qui garde les 4096 derniers octets de la sortie : JSON compressé (GZip) puis Base64, sur une
    # ligne ASCII. Ce qui dépasse part dans l'ordre : journal, logiciels installés, phases, détails.
    param([Parameter(Mandatory = $true)]$Report, [int]$Limit = 3600)
    $short = ConvertFrom-Json -InputObject (ConvertTo-Json -InputObject $Report -Depth 6 -Compress)
    $cuts = @(
        { },
        { $short.journal = @($short.journal | Select-Object -Last 5 | ForEach-Object { Get-ReportText -Value $_ -Length 160 }) },
        { $short.journal = @(); if ($short.secureBoot) { $short.secureBoot.events = @($short.secureBoot.events | Select-Object -First 3) } },
        { $short.differences = @($short.differences | Select-Object -First 20 | ForEach-Object { $_.expected = Get-ReportText -Value $_.expected -Length 40; $_.actual = Get-ReportText -Value $_.actual -Length 40; $_ }); foreach ($item in $short.software) { if ($item.state -eq 'Succeeded') { $item.message = '' } else { $item.message = Get-ReportText -Value $item.message -Length 80 } } },
        { $short.reasons = @($short.reasons | Select-Object -First 8 | ForEach-Object { Get-ReportText -Value $_ -Length 120 }); $short.devices = @($short.devices | Select-Object -First 10) },
        { $short.software = @($short.software | Where-Object { $_.state -ne 'Succeeded' } | Select-Object -First 10); $short.phases = @(); $short.differences = @($short.differences | Select-Object -First 8) },
        { $short.software = @(); $short.devices = @(); $short.differences = @(); $short.reasons = @($short.reasons | Select-Object -First 3); $short.waiting = @($short.waiting | Select-Object -First 3) }
    )
    $step = 0
    foreach ($cut in $cuts) {
        . $cut
        if ($step -gt 0) { $short | Add-Member -NotePropertyName 'cut' -NotePropertyValue $step -Force }
        $step++
        $bytes = [System.Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $short -Depth 6 -Compress))
        $memory = New-Object System.IO.MemoryStream
        $gzip = New-Object System.IO.Compression.GZipStream($memory, [System.IO.Compression.CompressionMode]::Compress, $true)
        $gzip.Write($bytes, 0, $bytes.Length)
        $gzip.Dispose()
        $code = [Convert]::ToBase64String($memory.ToArray())
        if ($code.Length -le $Limit) { break }
    }
    return 'NTLIKE-RAPPORT:1:' + $code + ':FIN'
}

function Get-ReportLine {
    # Verdict en une ligne ASCII, lisible dans FOG.
    param([Parameter(Mandatory = $true)]$Report)
    $text = '{0} - {1}' -f $Report.name.current, $(switch ($Report.verdict) { 'right' { 'conforme' } 'failed' { 'échec' } default { 'à vérifier' } })
    $first = @(@($Report.reasons) + @($Report.waiting) | Select-Object -First 1)
    if ($first.Count -gt 0) { $text += ' - ' + $first[0] }
    $plain = New-Object System.Text.StringBuilder
    foreach ($char in (Get-ReportText -Value $text -Length 200).Normalize([System.Text.NormalizationForm]::FormD).ToCharArray()) { if (([int]$char -ge 32) -and ([int]$char -lt 127)) { [void]$plain.Append($char) } }
    return $plain.ToString()
}

function Test-ReportPort {
    # Serveur de fichiers joignable : un partage injoignable retiendrait Windows une minute.
    param([Parameter(Mandatory = $true)][string]$Server, [int]$Port = 445)
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $attempt = $client.BeginConnect($Server, $Port, $null, $null)
        if (-not $attempt.AsyncWaitHandle.WaitOne(5000, $false)) { return $false }
        $client.EndConnect($attempt)
        return $true
    }
    catch { return $false }
    finally { $client.Close() }
}

function Send-ReportToFolder {
    <#
    .SYNOPSIS
        Dépose le rapport dans le dossier partagé, avec le compte de l'ordinateur. Renvoie $false s'il est à renvoyer.
    .DESCRIPTION
        Un fichier par ordinateur, à son nom. Si ce nom appartient à un autre compte (poste réinstallé), le fichier porte en plus un
        repère du matériel : le lecteur ne garde que le plus récent. Le fichier d'un ancien nom est retiré.
    #>
    param([Parameter(Mandatory = $true)][string]$Text, [Parameter(Mandatory = $true)]$Report, [Parameter(Mandatory = $true)][hashtable]$State)

    $folder = $ReportOptions.Folder
    if ($folder -match '^\\\\([^\\]+)\\') {
        if (-not (Test-ReportPort -Server $Matches[1])) {
            Write-NtlikeLog -Message ('{0} ne répond pas : nouvel essai plus tard.' -f $Matches[1]) -Level Warning
            return $false
        }
    }

    $id = [string]$Report.key
    if ($id.Length -gt 6) { $id = $id.Substring($id.Length - 6) }
    $names = @($Report.name.current)
    if ($id) { $names += '{0}-{1}' -f $Report.name.current, $id }
    foreach ($name in $names) {
        $path = Join-Path $folder ($name + '.json')
        $temporary = Join-Path $folder ('{0}-{1}.tmp' -f $name, [Guid]::NewGuid().ToString('N').Substring(0, 8))
        try {
            # Le fichier de quelqu'un d'autre n'est pas remplacé.
            $other = Read-ReportJson -Path $path
            if ($other -and $other.key -and $Report.key -and ($other.key -ne $Report.key) -and ($names.Count -gt 1) -and ($name -eq $names[0])) { throw ('{0} vient d''un autre ordinateur' -f $path) }
            [System.IO.File]::WriteAllText($temporary, $Text, $script:ReportUtf8)
            if ([System.IO.File]::Exists($path)) { [System.IO.File]::Replace($temporary, $path, [NullString]::Value) } else { [System.IO.File]::Move($temporary, $path) }
            if ($State.File -and ($State.File -ne $path)) { Remove-Item -LiteralPath $State.File -Force -ErrorAction SilentlyContinue }
            $State.File = $path
            Write-NtlikeLog -Message ('Rapport déposé : {0}' -f $path)
            return $true
        }
        catch {
            Write-NtlikeLog -Message ('{0} : {1}' -f $path, $_.Exception.Message) -Level Warning
            Remove-Item -LiteralPath $temporary -Force -ErrorAction SilentlyContinue
        }
    }
    return $false
}

function Send-ReportToLegacyClient {
    <#
    .SYNOPSIS
        Rend le rapport à FOG à la place du client historique, qui n'envoie que le code de sortie du snapin.
    .DESCRIPTION
        Ce client donne au snapin l'adresse de FOG, le numéro de la tâche et les adresses de l'ordinateur ; FOG accepte un texte avec
        le code. La réponse que le client envoie ensuite trouve la tâche déjà close : elle ne change rien.
    #>
    param([Parameter(Mandatory = $true)][string]$Text, [Parameter(Mandatory = $true)][int]$Code)
    if ((-not $env:FOG_URL) -or (-not $env:FOG_SNAPIN_TASK_ID) -or (-not $env:FOG_MAC_ADDRESSES)) { return }
    try {
        $address = '{0}/service/snapins.checkin.php?taskid={1}&exitcode={2}&mac={3}' -f $env:FOG_URL.TrimEnd('/'), [Uri]::EscapeDataString($env:FOG_SNAPIN_TASK_ID), $Code, [Uri]::EscapeDataString($env:FOG_MAC_ADDRESSES)
        [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor [System.Net.SecurityProtocolType]::Tls12
        $request = [System.Net.WebRequest]::Create($address)
        $request.Method = 'POST'
        $request.ContentType = 'application/x-www-form-urlencoded'
        $request.Timeout = 30000
        $body = [System.Text.Encoding]::ASCII.GetBytes('exitdesc=' + $Text.Replace('%', '%25').Replace('+', '%2B').Replace('&', '%26').Replace('=', '%3D').Replace(' ', '+').Replace("`r", '').Replace("`n", '%0A'))
        $request.ContentLength = $body.Length
        $stream = $request.GetRequestStream()
        # Fermer un corps incomplet lèverait une autre erreur, qui cacherait celle-ci.
        try { $stream.Write($body, 0, $body.Length) } catch { $request.Abort(); throw }
        $stream.Close()
        $request.GetResponse().Close()
        Write-NtlikeLog -Message 'Rapport rendu à FOG par le client historique.'
    }
    catch { Write-NtlikeLog -Message ('Rapport non rendu à FOG : {0}' -f $_.Exception.Message) -Level Warning }
}

function Register-ReportTask {
    # Au démarrage, à l'ouverture d'une session, puis tous les quarts d'heure pendant un mois : jusqu'à ce que plus rien ne change.
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $action = New-ScheduledTaskAction -Execute $powershell -Argument ('-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -Trigger Task' -f $ReportScript)
    $startup = New-ScheduledTaskTrigger -AtStartup
    $startup.Delay = 'PT2M'
    $logon = New-ScheduledTaskTrigger -AtLogOn
    $logon.Delay = 'PT5M'
    $repeat = New-ScheduledTaskTrigger -Once -At ((Get-Date).AddMinutes(15)) -RepetitionInterval (New-TimeSpan -Minutes 15) -RepetitionDuration (New-TimeSpan -Days 31)
    $account = (New-Object System.Security.Principal.SecurityIdentifier('S-1-5-18')).Translate([System.Security.Principal.NTAccount]).Value
    $principal = New-ScheduledTaskPrincipal -UserId $account -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 10)
    $null = Register-ScheduledTask -TaskName 'Report' -TaskPath '\NTLike\' -Action $action -Trigger @($startup, $logon, $repeat) -Principal $principal -Settings $settings -Force
}

function Unregister-ReportTask {
    if (Get-ScheduledTask -TaskName 'Report' -TaskPath '\NTLike\' -ErrorAction SilentlyContinue) { Unregister-ScheduledTask -TaskName 'Report' -TaskPath '\NTLike\' -Confirm:$false -ErrorAction SilentlyContinue }
}

function Invoke-Report {
    # Écrit puis envoie le rapport ; renvoie le code de sortie. Tout texte destiné à FOG va sur la sortie.
    param([Parameter(Mandatory = $true)][string]$Trigger)

    $null = New-Item -ItemType Directory -Path $ReportLogs -Force
    $null = New-Item -ItemType Directory -Path $ReportHome -Force
    $script:ReportLog = Join-Path $ReportLogs 'Report.log'
    $log = Get-Item -LiteralPath $script:ReportLog -Force -ErrorAction SilentlyContinue
    if ($log -and ($log.Length -gt 200KB)) { Remove-Item -LiteralPath $script:ReportLog -Force -ErrorAction SilentlyContinue }

    if ($Trigger -eq 'Register') { Register-ReportTask; return 0 }
    if ($Trigger -eq 'Prepare') {
        # Machine de référence : ses rapports ne partent pas dans l'image, ses journaux sont ceux d'un autre ordinateur.
        foreach ($path in @((Get-ReportStatePath), (Join-Path $ReportLogs 'Report.json'), $script:ReportLog)) { Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue }
        $script:ReportLog = $null
        $state = Get-ReportState
        $state.Reference = [DateTime]::UtcNow.Ticks
        $state.Since = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
        $state.Boot = (Get-ReportBoot).Ticks
        Save-ReportState -State $state
        Register-ReportTask
        return 0
    }

    $state = Get-ReportState
    if ($state.First -le 0) {
        # La machine de référence, préparée, n'a pas encore été arrêtée : le premier rapport est celui de l'ordinateur cloné.
        if (($Trigger -eq 'Task') -and $state.Boot -and ([Math]::Abs((Get-ReportBoot).Ticks - $state.Boot) -lt (2 * [TimeSpan]::TicksPerMinute))) { return 0 }
        $state.First = [DateTime]::UtcNow.Ticks
        if ($state.Reference) {
            # Sa tâche date de la capture : le mois d'essais commence maintenant.
            Save-ReportState -State $state
            try { Register-ReportTask } catch { Write-NtlikeLog -Message ('Tâche du rapport : {0}' -f $_.Exception.Message) -Level Warning }
        }
    }
    $stamp = Get-ReportStamp -State $state
    $age = ([DateTime]::UtcNow.Ticks - $state.First) / [TimeSpan]::TicksPerDay
    $file = Join-Path $ReportLogs 'Report.json'
    $written = Get-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue
    # Rien n'a bougé depuis le dernier rapport, déjà remis : il est refait toutes les six heures au plus tôt.
    if (($Trigger -eq 'Task') -and $written -and (-not $state.Heals) -and ($stamp -eq $state.Stamp) -and (((Get-Date).ToUniversalTime() - $written.LastWriteTimeUtc).TotalHours -lt 6) -and ((-not $ReportOptions.Folder) -or ($state.Sent -eq $stamp))) {
        if ($state.Final) { Unregister-ReportTask }
        return 0
    }

    $report = New-Report -State $state -Trigger $Trigger
    $text = ConvertTo-Json -InputObject $report -Depth 6
    [System.IO.File]::WriteAllText($file + '.new', $text, $script:ReportUtf8)
    Move-Item -LiteralPath ($file + '.new') -Destination $file -Force
    $state.Stamp = $(if ($script:ReportCompareLater) { '' } else { $stamp })
    Write-NtlikeLog -Message ('Rapport écrit ({0}) : {1}' -f $Trigger, (Get-ReportLine -Report $report))

    $delivered = $true
    if ($ReportOptions.Folder) {
        $delivered = [bool](Send-ReportToFolder -Text $text -Report $report -State $state)
        if ($delivered) { $state.Sent = $stamp }
    }
    $state.Heals = $(if ($script:ReportHeals) { '1' } else { '' })
    $state.Final = $(if ($delivered -and $script:ReportSettled -and (-not $script:ReportUnfinished) -and (-not $ReportOptions.EveryStartup)) { $stamp } else { '' })
    Save-ReportState -State $state

    if ($Trigger -eq 'Snapin') {
        # 1618 : FOG garde la sortie et relance le snapin à son prochain passage ; d'ici là, il retient les autres snapins de l'ordinateur.
        $code = 0
        if ($script:ReportRunning -and ($age -lt 0.25)) { $code = 1618 }
        $output = (Get-ReportLine -Report $report) + "`n" + (Get-ReportCode -Report $report)
        Send-ReportToLegacyClient -Text $output -Code $code
        [Console]::Out.WriteLine($output)
        return $code
    }

    if ($Trigger -eq 'Task') {
        if ($state.Final -or (($age -gt 31) -and (-not $ReportOptions.EveryStartup))) { Unregister-ReportTask }
    }
    if ($Trigger -eq 'Request') { [Console]::Out.WriteLine((Get-ReportLine -Report $report)) }
    return 0
}

function Start-Report {
    # Un seul rapport à la fois.
    param([Parameter(Mandatory = $true)][string]$Trigger)
    $mutex = $null
    $owned = $false
    try {
        try {
            $mutex = New-Object System.Threading.Mutex($false, ($ReportMutexPrefixes[0] + 'NTLike-Report'))
            $owned = $mutex.WaitOne(120000)
        }
        catch [System.Threading.AbandonedMutexException] { $owned = $true }
        catch { $mutex = $null }
        return (Invoke-Report -Trigger $Trigger)
    }
    catch {
        Write-NtlikeLog -Message ('Rapport impossible : {0}' -f $_.Exception.Message) -Level Error
        [Console]::Error.WriteLine(('Rapport impossible : {0}' -f $_.Exception.Message))
        return 1
    }
    finally {
        if ($owned -and $mutex) { try { $mutex.ReleaseMutex() } catch { } }
        if ($mutex) { $mutex.Dispose() }
    }
}
