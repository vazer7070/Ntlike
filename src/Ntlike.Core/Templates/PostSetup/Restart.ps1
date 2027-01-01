# =============================================================================
# Bibliothèque NTLike de post-installation : redémarrages intermédiaires (Windows PowerShell 4.0 et suivants).
#
# Seul mécanisme de reprise de NTLike, armé au début de chaque phase : une coupure de courant ou un redémarrage imprévu
# n'arrête donc pas la phase, et un élément peut demander un redémarrage avant les étapes suivantes
# (Invoke-NtlikeStep -RestartAfter). L'avancement est écrit dans <Script>.resume.json avant et après chaque étape :
# étapes terminées avec leur résultat, étape en cours, nombre de redémarrages, heure de début. Le même script,
# relancé avec -Resume, saute les étapes terminées et continue dans le même journal ; le nettoyage et le redémarrage
# final n'ont lieu qu'au dernier passage.
#   PostSetup.ps1 : tâche planifiée \NTLike\PostSetupResume (SYSTEM, au démarrage). Le redémarrage est différé de 30 s
#   pour que SetupComplete.cmd se termine : Windows ne permet pas de redémarrer pendant son exécution.
#   FirstLogon.ps1 : tâche planifiée \NTLike\FirstLogonResume (ouverture de session du même utilisateur, élevée), ou
#   valeur Run de cet utilisateur s'il n'est pas administrateur (RunOnce n'est pas toujours lu pour lui, et ne sert
#   qu'une fois). Cette tâche exécute aussi le premier passage (Start-NtlikeResumeTask).
#   UserFirstLogon.ps1 : toujours une valeur Run du compte, même élevé. La session où Active Setup l'a lancé peut se fermer
#   avant sa fin (redémarrage final de PostSetup.ps1), et Windows ne dit pas s'il le relancera : les deux sont admis.
#   Chaque compte a son avancement, à côté de son témoin. Cette phase ne redémarre jamais l'ordinateur elle-même.
# Une étape recommence une fois si c'est une étape de NTLike, ou si elle a été coupée par un arrêt brutal ou par un
# redémarrage venu d'ailleurs (mise à jour de Windows, client FOG). Un installateur qui a redémarré lui-même le poste n'est
# pas rejoué : son résultat vient de sa détection, sinon il est supposé acquis si un redémarrage était prévu, sinon c'est
# un échec.
#
# L'ouverture de session automatique dure jusqu'à la fin de la phase FirstLogon, quels que soient les redémarrages :
# personne n'a à ouvrir la session pour que la suite s'exécute (Protect-NtlikeAutoLogon). Les redémarrages de NTLike ne
# consomment donc pas les ouvertures choisies par l'utilisateur.
# =============================================================================

$script:NtlikeStepNumber = 0
$script:NtlikeDoneSteps = @{}
$script:NtlikeInterruptedStep = 0
$script:NtlikeInterruptedTries = 0
$script:NtlikeStepCut = $false
$script:NtlikeRestartCount = 0
# Début de l'attente de la tâche de lancement (Launch.ps1), en ticks UTC ; 0 = aucune.
$script:NtlikeWaitingSince = [long]0
$script:NtlikeRestartPending = $false
$script:NtlikeResumeArmed = $false
$script:NtlikeResumeRefused = $false

function Get-NtlikeProgressPath {
    # L'avancement des phases d'un utilisateur est à côté de leur témoin : il doit pouvoir l'écrire.
    param([string]$Name = $script:NtlikeScriptName)
    if ($Name -eq 'UserFirstLogon') { return (Join-Path (Split-Path -Parent $script:NtlikeRunMarker) 'UserFirstLogon.resume.json') }
    if ($Name -eq 'FirstLogon') { return (Join-Path (Split-Path -Parent $script:NtlikeFirstLogonMarker) 'FirstLogon.resume.json') }
    return (Join-Path $NtlikeRoot ('State\{0}.resume.json' -f $Name))
}

function Test-NtlikeResumePending {
    # Vrai si un script est interrompu par un redémarrage intermédiaire (ou reprend) ; un avancement de plus d'un jour ne compte pas.
    param([Parameter(Mandatory = $true)][string]$Name)

    $path = Get-NtlikeProgressPath -Name $Name
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $false }
    try {
        return (((Get-Date).ToUniversalTime() - (Get-Item -LiteralPath $path -Force).LastWriteTimeUtc).TotalHours -lt 24)
    }
    catch {
        return $false
    }
}

function Get-NtlikeUptime {
    # Millisecondes depuis le démarrage de Windows.
    return [Environment]::TickCount
}

function Save-NtlikeProgress {
    # Enregistre l'avancement ; $Running = numéro de l'étape qui commence (0 = aucune), $Tries = nombre de fois qu'elle a commencé.
    param([int]$Running = 0, [int]$Tries = 1)

    $path = Get-NtlikeProgressPath
    $directory = Split-Path -Parent $path
    if (-not (Test-Path -LiteralPath $directory -PathType Container)) {
        $null = New-Item -ItemType Directory -Path $directory -Force
    }

    $steps = @(foreach ($number in @($script:NtlikeDoneSteps.Keys | Sort-Object)) {
            $step = $script:NtlikeDoneSteps[$number]
            [ordered]@{ Number = $number; Name = $step.Name; Status = $step.Status; Message = $step.Message; Seconds = $step.Seconds }
        })
    $document = [ordered]@{
        Build = $script:NtlikeBuildStamp
        Started = $script:NtlikeStartTime.ToUniversalTime().Ticks
        WaitingSince = [long]$script:NtlikeWaitingSince
        Restarts = $script:NtlikeRestartCount
        NetworkMissing = $script:NtlikeNetworkMissing
        Restarting = $script:NtlikeRestartPending
        Uptime = Get-NtlikeUptime
        Running = $Running
        Tries = $Tries
        Steps = $steps
    }
    # Écrit sur le disque avant d'être renommé : une coupure de courant ne laisse alors jamais un fichier vide (Restore-NtlikeProgress).
    $temporary = $path + '.new'
    [byte[]]$bytes = $script:NtlikeUtf8Bom.GetPreamble() + $script:NtlikeUtf8Bom.GetBytes((ConvertTo-Json -InputObject $document -Depth 4))
    $stream = New-Object System.IO.FileStream($temporary, [System.IO.FileMode]::Create)
    try {
        $stream.Write($bytes, 0, $bytes.Length)
        $stream.Flush($true)
    }
    finally {
        $stream.Dispose()
    }
    Move-Item -LiteralPath $temporary -Destination $path -Force
}

function Test-NtlikePowerLost {
    <#
    .SYNOPSIS
        Vrai si Windows a constaté un arrêt brutal (coupure, plantage) depuis cette date, ou à son dernier démarrage.
    .DESCRIPTION
        La date de l'événement 41 ne suffit pas : Windows l'écrit avant que l'horloge soit remise à l'heure (pile vide,
        machine virtuelle dont l'hôte est dans un autre fuseau). Il est donc aussi comparé au démarrage (événement 12).
    #>
    param([Parameter(Mandatory = $true)][datetime]$Since)
    try {
        $cut = Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Kernel-Power'; Id = 41 } -MaxEvents 1 -ErrorAction Stop
        if ($cut.TimeCreated -ge $Since) { return $true }
        $start = Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Kernel-General'; Id = 12 } -MaxEvents 1 -ErrorAction Stop
        # Le même démarrage écrit les deux à quelques secondes près ; leur ordre n'est pas garanti.
        return (($cut.RecordId -gt $start.RecordId) -or ([Math]::Abs(($cut.TimeCreated - $start.TimeCreated).TotalSeconds) -lt 10))
    }
    catch {
        return $false
    }
}

function Test-NtlikeOtherRestart {
    <#
    .SYNOPSIS
        Vrai si l'ordinateur a été redémarré, depuis cette date, par Windows (mise à jour installée pendant l'OOBE), par une
        personne ou par le client FOG, et non par l'étape en cours.
    .DESCRIPTION
        L'événement 1074 contient le programme qui a demandé le redémarrage, puis son commentaire. Un programme de Windows
        qu'un installateur ou un script utilise pour redémarrer ne prouve rien : l'étape est alors tenue pour responsable.
        Dans la phase de chaque utilisateur, le redémarrage d'une autre phase de NTLike ou d'un autre compte vient d'ailleurs, et la
        session a pu se fermer sans redémarrage.
    #>
    param([Parameter(Mandatory = $true)][datetime]$Since)
    $user = $script:NtlikeContext -eq 'User'
    try {
        $filter = @{ LogName = 'System'; Id = 1074; StartTime = $Since }
        $request = Get-WinEvent -FilterHashtable $filter -Oldest -ErrorAction Stop | Where-Object { $_.ProviderName -like '*User32' } | Select-Object -First 1
        if ($null -eq $request) { return $user }
        $values = @($request.Properties | ForEach-Object { [string]$_.Value })
        if ($user -and (($values[5] -like 'NTLike: *') -or ($values[6] -and ($values[6] -ne (Get-NtlikeCurrentUser))))) { return $true }
        # « C:\Windows\System32\CloudExperienceHostBroker.exe (PC-01) »
        if ($values[0] -notmatch '^(.+\\([^\\]+?)\.exe)(\s|$)') { return $false }
        $program = $Matches[1]
        $name = $Matches[2]
        Write-NtlikeLog -Message ('Redémarrage demandé par {0}.' -f $program)
        if (@($values -match '^FOG(: | PowerManagement)| needs to rename your computer$|Active Directory, restart|^Snapin requested |^TaskReboot$').Count -gt 0) { return $true }
        if (@('shutdown', 'msiexec', 'powershell', 'cmd', 'wmiprvse', 'wscript', 'cscript', 'mshta', 'rundll32', 'regsvr32', 'dllhost', 'wusa', 'dism', 'dismhost', 'pnputil', 'schtasks') -contains $name) { return $false }
        $root = $env:SystemRoot.TrimEnd('\') + '\'
        if (-not $program.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) { return $false }
        return (@('Temp', 'SystemTemp', 'Installer', 'Setup', 'ccmcache') -notcontains ($program.Substring($root.Length) -split '\\')[0])
    }
    catch {
        return $user
    }
}

function Test-NtlikeRestarting {
    # Vrai entre la programmation d'un redémarrage intermédiaire et l'arrêt de Windows : la clé volatile existe encore. La date de
    # l'enregistrement ne sert pas : l'horloge est souvent corrigée entre-temps. Après deux minutes, le redémarrage a été annulé.
    param([Parameter(Mandatory = $true)]$Progress)

    if (-not ($Progress.Restarting -and (Test-NtlikeRestartMark -Progress))) { return $false }
    $running = (Get-NtlikeUptime) - [int]$Progress.Uptime
    return (($running -ge 0) -and ($running -lt 120000))
}

function Restore-NtlikeProgress {
    <#
    .SYNOPSIS
        Reprend l'avancement laissé par un redémarrage. Renvoie $false s'il n'y a rien à faire : script lancé par la reprise
        (-Resume) sans avancement enregistré, ou relancé juste avant un redémarrage intermédiaire.
    #>
    param([switch]$Resume)

    $path = Get-NtlikeProgressPath
    # Le nouvel avancement est entier sur le disque avant de remplacer le précédent ; une coupure juste après peut annuler ce
    # remplacement, ou n'en faire que la moitié. S'il est encore là et lisible, c'est donc le plus récent.
    $latest = $path + '.new'
    if (Test-Path -LiteralPath $latest -PathType Leaf) {
        $whole = try { $null -ne (ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($latest))).Build } catch { $false }
        if ($whole -or (-not (Test-Path -LiteralPath $path -PathType Leaf))) { Move-Item -LiteralPath $latest -Destination $path -Force }
    }

    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        # Phase de chaque utilisateur : seul son témoin dit qu'elle est finie (profil itinérant repris sur un autre poste).
        if ((-not $Resume) -or ($script:NtlikeContext -eq 'User')) { return $true }
        Write-NtlikeLog -Message 'Reprise demandée, mais aucun avancement n''est enregistré : rien à faire.' -Level Warning
        Unregister-NtlikeResume
        return $false
    }

    try {
        $json = ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($path))
        if ([string]$json.Build -ne $script:NtlikeBuildStamp) { throw 'il vient d''une autre image' }
        $saved = (Get-Item -LiteralPath $path -Force).LastWriteTime
        if (Test-NtlikeRestarting -Progress $json) {
            Write-NtlikeLog -Message 'Redémarrage en cours : la suite l''attend.'
            # Ce lancement attend aussi ce redémarrage : à sa fin, les secrets des étapes restantes doivent rester (PostSetup.ps1).
            $script:NtlikeRestartPending = $true
            return $false
        }

        $steps = @{}
        foreach ($entry in @($json.Steps)) {
            if ($null -eq $entry) { continue }
            $steps[[int]$entry.Number] = New-Object psobject -Property ([ordered]@{
                    Name = [string]$entry.Name
                    Status = [string]$entry.Status
                    Message = $entry.Message
                    Seconds = [int]$entry.Seconds
                    Sensitive = $false
                })
        }

        $script:NtlikeDoneSteps = $steps
        $script:NtlikeInterruptedStep = [int]$json.Running
        $script:NtlikeInterruptedTries = [int]$json.Tries
        $script:NtlikeRestartCount = [int]$json.Restarts
        $script:NtlikeWaitingSince = [long]$json.WaitingSince
        $script:NtlikeNetworkMissing = [bool]$json.NetworkMissing
        $script:NtlikeStartTime = (New-Object System.DateTime(([long]$json.Started), ([System.DateTimeKind]::Utc))).ToLocalTime()
    }
    catch {
        Write-NtlikeLog -Message ('Avancement illisible ({0}) : la phase recommence.' -f $_.Exception.Message) -Level Warning
        $script:NtlikeDoneSteps = @{}
        return $true
    }

    # Un redémarrage que NTLike n'a pas lancé compte aussi.
    if ($script:NtlikeInterruptedStep -gt 0) {
        $script:NtlikeRestartCount++
        $script:NtlikeStepCut = (Test-NtlikePowerLost -Since $saved) -or (Test-NtlikeOtherRestart -Since $saved)
    }

    $script:NtlikeResumeArmed = $true
    # Un redémarrage dû avant l'OOBE vient peut-être d'avoir lieu : sa note s'efface ici.
    if ($script:NtlikeContext -eq 'System') { $null = Test-NtlikeRestartOwed }
    if (($script:NtlikeRestartCount -gt 0) -or ($script:NtlikeDoneSteps.Count -gt 0)) {
        Write-NtlikeLog -Message ('Reprise après redémarrage ({0} sur {1}) : {2} étape(s) déjà terminée(s).' -f $script:NtlikeRestartCount, $script:NtlikeMaximumRestarts, $script:NtlikeDoneSteps.Count)
    }

    return $true
}

function Get-NtlikeResumeTaskName { return ($script:NtlikeScriptName + 'Resume') }

function Test-NtlikeRunResume {
    # Vrai si la reprise est une valeur Run du compte, et non une tâche planifiée.
    return (($script:NtlikeContext -eq 'User') -or (($script:NtlikeContext -ne 'System') -and (-not (Test-NtlikeElevated))))
}

function Set-NtlikeRunValue {
    # Valeur Run du compte qui relance ce script ; sans texte, elle est supprimée.
    param([string]$Value)

    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    $name = 'NTLike{0}Resume' -f $script:NtlikeScriptName
    if (-not $Value) {
        Remove-ItemProperty -LiteralPath $key -Name $name -ErrorAction SilentlyContinue
        return
    }

    if (-not (Test-Path -LiteralPath $key)) { $null = New-Item -Path $key -Force }
    $null = New-ItemProperty -LiteralPath $key -Name $name -Value $Value -PropertyType String -Force
}

function Register-NtlikeResume {
    # Prépare la relance de ce script au prochain démarrage (SYSTEM) ou à la prochaine ouverture de session (utilisateur).
    $scriptPath = Join-Path $NtlikeRoot ('Scripts\{0}.ps1' -f $script:NtlikeScriptName)
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -Resume' -f $scriptPath
    if (Test-NtlikeRunResume) {
        Set-NtlikeRunValue -Value ('"{0}" {1}' -f $powershell, $arguments)
        return
    }

    $action = New-ScheduledTaskAction -Execute $powershell -Argument $arguments
    if ($script:NtlikeContext -eq 'System') {
        $trigger = New-ScheduledTaskTrigger -AtStartup
        $principal = New-ScheduledTaskPrincipal -UserId (Get-NtlikeSystemAccountName) -LogonType ServiceAccount -RunLevel Highest
    }
    else {
        $user = Get-NtlikeCurrentUser
        $trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
        $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
    }

    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero)
    $null = Register-ScheduledTask -TaskName (Get-NtlikeResumeTaskName) -TaskPath '\NTLike\' -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force
}

function Start-NtlikeResumeTask {
    <#
    .SYNOPSIS
        Fait exécuter la phase par sa tâche de reprise. Renvoie $false si la tâche n'a pas pris le relais.
    .DESCRIPTION
        Windows lance l'une après l'autre les commandes RunOnce de l'ordinateur, celles du fichier de réponses comprises
        (FirstLogonCommands) : une phase exécutée dans l'une d'elles retiendrait les suivantes, que son redémarrage ferait
        perdre. Le verrou de la phase doit être libre. La tâche se relance sans fenêtre (Window.ps1) : deux démarrages de PowerShell
        se suivent avant que le verrou soit pris, et une seconde demande ne trouve plus la première ; le verrou les départage.
    #>
    try {
        for ($try = 1; $try -le 3; $try++) {
            Start-ScheduledTask -TaskName (Get-NtlikeResumeTaskName) -TaskPath '\NTLike\' -ErrorAction Stop
            for ($i = 0; $i -le 120; $i++) {
                if ($i -gt 0) { Start-Sleep -Milliseconds 250 }
                # Une phase courte peut libérer son verrou entre deux contrôles. Son témoin reste en place.
                if ((Test-NtlikeMutexInUse -Name ('NTLike-' + $script:NtlikeScriptName)) -or
                    [System.IO.File]::Exists($script:NtlikeRunMarker)) { return $true }
            }
        }

        Write-NtlikeLog -Message 'La tâche planifiée n''a pas démarré : la phase continue sans elle.' -Level Warning
    }
    catch {
        # La tâche peut aussi avoir terminé et s'être supprimée juste avant une nouvelle tentative.
        if ([System.IO.File]::Exists($script:NtlikeRunMarker)) { return $true }
        Write-NtlikeLog -Message ('Tâche planifiée non démarrée ({0}) : la phase continue sans elle.' -f $_.Exception.Message) -Level Warning
    }

    return $false
}

function Unregister-NtlikeResume {
    if (Test-NtlikeRunResume) {
        Set-NtlikeRunValue
        return
    }

    try {
        Unregister-ScheduledTask -TaskName (Get-NtlikeResumeTaskName) -TaskPath '\NTLike\' -Confirm:$false -ErrorAction Stop
    }
    catch {
        Write-NtlikeLog -Message ('Suppression de la tâche de reprise impossible : {0}' -f $_.Exception.Message) -Level Warning
    }
}

function Enable-NtlikeResume {
    # Arme la reprise ; renvoie $false si aucun redémarrage n'est possible. -Certain : au début de la phase, le nombre
    # maximal ne compte pas.
    param([switch]$Certain)
    if ((-not $Certain) -and ($script:NtlikeRestartCount -ge $script:NtlikeMaximumRestarts)) {
        if (-not $script:NtlikeResumeRefused) {
            Write-NtlikeLog -Message ('Nombre maximal de redémarrages atteint ({0}) : la suite continue sans redémarrer.' -f $script:NtlikeMaximumRestarts) -Level Warning
            $script:NtlikeResumeRefused = $true
        }

        return $false
    }

    if ($script:NtlikeResumeArmed) { return $true }
    if ($script:NtlikeResumeRefused) { return $false }
    try {
        Save-NtlikeProgress
        Register-NtlikeResume
        $script:NtlikeResumeArmed = $true
        Write-NtlikeLog -Message 'Reprise après redémarrage préparée.'
        return $true
    }
    catch {
        $script:NtlikeResumeRefused = $true
        Remove-Item -LiteralPath (Get-NtlikeProgressPath) -Force -ErrorAction SilentlyContinue
        Write-NtlikeLog -Message ('Reprise impossible à préparer ({0}) : la suite continue sans redémarrer.' -f $_.Exception.Message) -Level Warning
        return $false
    }
}

function Clear-NtlikeProgress {
    # Fin de la phase : plus rien à reprendre. -Force : même si ce script n'a rien armé (valeur Run restée après une coupure).
    param([switch]$Force)
    if ($script:NtlikeScriptName -eq 'PostSetup') {
        Set-NtlikePostSetupDone
        Unregister-NtlikeLaunch -KeepTask:($script:NtlikeLaunch -eq 'BeforeOobe')
    }

    if (-not ($script:NtlikeResumeArmed -or $Force)) { return }
    # Dans cet ordre : après une coupure, une tâche sans avancement s'efface au démarrage suivant, un avancement sans tâche resterait.
    Remove-Item -LiteralPath (Get-NtlikeProgressPath) -Force -ErrorAction SilentlyContinue
    Unregister-NtlikeResume
    $script:NtlikeResumeArmed = $false
}

function Suspend-NtlikePhase {
    # Interrompt la phase : les étapes suivantes attendent le redémarrage, lancé par Complete-NtlikeSession.
    param([string]$Reason)

    $script:NtlikeRestartCount++
    $script:NtlikeRestartPending = $true
    try { Set-NtlikeRestartMark -Progress }
    catch { Write-NtlikeLog -Message ('Redémarrage non noté dans le registre : {0}' -f $_.Exception.Message) -Level Warning }
    Save-NtlikeProgress
    $script:NtlikeRebootRequested = $false
    $script:NtlikeRebootReasons.Clear()
    Write-NtlikeLog -Message ('Redémarrage intermédiaire {0} sur {1} après « {2} ».' -f $script:NtlikeRestartCount, $script:NtlikeMaximumRestarts, $Reason)
}

# Réglage de l'ouverture automatique. Winlogon retire 1 à AutoLogonCount à chaque ouverture ; à 0, il l'arrête.
$script:NtlikeWinlogonKey = 'HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'

function Get-NtlikeLogonValue {
    param([Parameter(Mandatory = $true)][string]$Name)
    try {
        $found = Get-NtlikeRegistryValue -Key $script:NtlikeWinlogonKey -Name $Name
        if ($found -and $found.Exists) { return $found.Data }
    }
    catch { }
    return $null
}

function Set-NtlikeLogonValue {
    # Un entier donne une valeur DWORD, un texte une valeur REG_SZ ; $null supprime la valeur.
    param([Parameter(Mandatory = $true)][string]$Name, $Value)

    $key = $null
    try {
        # Sans applet de commande : une stratégie peut faire écrire ses paramètres dans un journal (4103), mot de passe compris.
        $key = Open-NtlikeRegistryKey -Key $script:NtlikeWinlogonKey -Writable
        if ($null -eq $Value) { $key.DeleteValue($Name, $false) }
        elseif ($Value -is [int]) { $key.SetValue($Name, [int]$Value, [Microsoft.Win32.RegistryValueKind]::DWord) }
        else { $key.SetValue($Name, [string]$Value, [Microsoft.Win32.RegistryValueKind]::String) }
    }
    catch {
        if ($null -ne $Value) { throw }
    }
    finally {
        if ($null -ne $key) { $key.Close() }
    }
}

function Get-NtlikeAutoLogon {
    # Ouverture automatique en place, mot de passe compris (jamais journalisé), ou $null. Domaine « . » : compte de ce poste.
    # Pendant l'OOBE, Windows ouvre la session d'un compte à lui (defaultuser0) : elle n'est pas concernée.
    $logon = @{}
    foreach ($name in @('AutoAdminLogon', 'AutoLogonCount', 'DefaultUserName', 'DefaultDomainName', 'DefaultPassword')) {
        $logon[$name] = Get-NtlikeLogonValue -Name $name
    }

    if (([string]$logon.AutoAdminLogon -ne '1') -or (-not $logon.DefaultUserName) -or ($logon.DefaultUserName -like 'defaultuser*')) { return $null }
    if ((-not $logon.DefaultDomainName) -or ($logon.DefaultDomainName -eq $env:COMPUTERNAME)) { $logon.DefaultDomainName = '.' }
    return $logon
}

function Restore-NtlikeAutoLogon {
    # Windows peut arrêter l'ouverture automatique quand le poste rejoint un domaine : elle est remise telle qu'elle était.
    param($Previous)

    if ($null -eq $Previous) { return }
    $current = Get-NtlikeAutoLogon
    if (($null -ne $current) -and ($current.DefaultUserName -eq $Previous.DefaultUserName) -and ($current.DefaultDomainName -eq $Previous.DefaultDomainName) -and
        (($null -eq $Previous.DefaultPassword) -or ($null -ne $current.DefaultPassword))) { return }

    try {
        foreach ($name in @('DefaultUserName', 'DefaultDomainName', 'DefaultPassword', 'AutoAdminLogon')) {
            if ($null -ne $Previous[$name]) { Set-NtlikeLogonValue -Name $name -Value ([string]$Previous[$name]) }
        }

        if (($null -ne $Previous.AutoLogonCount) -and ($null -eq (Get-NtlikeLogonValue -Name 'AutoLogonCount'))) {
            Set-NtlikeLogonValue -Name 'AutoLogonCount' -Value ([int]$Previous.AutoLogonCount)
        }

        Write-NtlikeLog -Message 'Ouverture de session automatique remise en place.'
    }
    catch {
        Write-NtlikeLog -Message ('Ouverture de session automatique perdue : {0}' -f $_.Exception.Message) -Level Warning
    }
}

function Test-NtlikeAutoLogonUser {
    # Vrai si ce compte (DOMAINE\compte) est celui de l'ouverture automatique ; « Administrator » désigne le compte intégré dans toutes les langues.
    param([string]$Account, [Parameter(Mandatory = $true)][string]$Expected)

    if (-not $Account) { return $false }
    if (($Account -split '\\')[-1] -eq ($Expected -split '\\')[-1]) { return $true }
    if ($Expected -ne 'Administrator') { return $false }
    try {
        $sid = (New-Object System.Security.Principal.NTAccount($Account)).Translate([System.Security.Principal.SecurityIdentifier]).Value
        return ($sid -like 'S-1-5-21-*-500')
    }
    catch {
        return $false
    }
}

function Get-NtlikeConsoleUser {
    # Compte de la session ouverte sur l'ordinateur (DOMAINE\compte), ou $null.
    try { return (Get-CimInstance -ClassName Win32_ComputerSystem -ErrorAction Stop).UserName }
    catch { return $null }
}

function Protect-NtlikeAutoLogon {
    <#
    .SYNOPSIS
        Garde l'ouverture de session automatique jusqu'à la fin de la phase FirstLogon.
    .DESCRIPTION
        Appelée au début de chaque passage de PostSetup.ps1 et de FirstLogon.ps1, et avant chaque redémarrage de NTLike
        (-BeforeRestart). Le nombre d'ouvertures à rendre à la fin de la phase est mis de côté (valeur NTLikeAutoLogonCount) :
        celui du preset, moins la première, ou à défaut celui qui reste au premier passage de FirstLogon.ps1. AutoLogonCount
        garde ensuite trois unités d'avance : une session peut s'ouvrir juste avant un redémarrage, puis juste après.
        Sans élévation, FirstLogon.ps1 ne peut rien changer : PostSetup.ps1 rend seulement l'ouverture que consomme son
        redémarrage.
    #>
    param([switch]$BeforeRestart)

    try {
        $system = $script:NtlikeContext -eq 'System'
        if ((-not $system) -and (-not (Test-NtlikeElevated))) { return }
        $logon = Get-NtlikeAutoLogon
        if ($null -eq $logon) { return }
        if ($BeforeRestart -and ($logon.DefaultDomainName -eq '.')) {
            # Compte de ce poste : le poste a pu être renommé ou rejoindre un domaine.
            $computer = Get-NtlikeRegistryValue -Key 'HKLM\SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName' -Name 'ComputerName'
            if ($computer -and $computer.Data) { Set-NtlikeLogonValue -Name 'DefaultDomainName' -Value ([string]$computer.Data) }
        }

        # Sans nombre, l'ouverture automatique ne s'arrête jamais.
        if ($null -eq $logon.AutoLogonCount) { return }
        $kept = Get-NtlikeLogonValue -Name 'NTLikeAutoLogonCount'
        if ($null -eq $kept) {
            $user = Get-NtlikeCurrentUser
            if ($system) {
                if (-not (Test-Path -LiteralPath (Join-Path $NtlikeRoot 'Scripts\FirstLogon.ps1') -PathType Leaf)) { return }
                if (Test-Path -LiteralPath $script:NtlikeFirstLogonMarker -PathType Leaf) { return }
                $user = Get-NtlikeConsoleUser
            }

            if ($script:NtlikeAutoLogonUser) {
                if (-not (Test-NtlikeAutoLogonUser -Account $logon.DefaultUserName -Expected $script:NtlikeAutoLogonUser)) { return }
                if ((-not $system) -and (-not (Test-NtlikeAutoLogonUser -Account $user -Expected $logon.DefaultUserName))) { return }
                $kept = $script:NtlikeAutoLogonCount - 1
            }
            else {
                if (-not (Test-NtlikeAutoLogonUser -Account $user -Expected $logon.DefaultUserName)) { return }
                if ($system) {
                    if ($BeforeRestart) { Set-NtlikeLogonValue -Name 'AutoLogonCount' -Value ([int]$logon.AutoLogonCount + 1) }
                    return
                }

                $kept = $logon.AutoLogonCount
            }

            Set-NtlikeLogonValue -Name 'NTLikeAutoLogonCount' -Value ([int]$kept)
            Write-NtlikeLog -Message 'Ouverture de session automatique gardée jusqu''à la fin de la première session.'
        }

        Set-NtlikeLogonValue -Name 'AutoLogonCount' -Value ([int]$kept + 3)
    }
    catch {
        Write-NtlikeLog -Message ('Ouverture de session automatique : {0}' -f $_.Exception.Message) -Level Warning
    }
}

function Unprotect-NtlikeAutoLogon {
    # Fin de la phase FirstLogon : rend le nombre d'ouvertures mis de côté ; à 0, le mot de passe quitte aussitôt le registre.
    try {
        $kept = Get-NtlikeLogonValue -Name 'NTLikeAutoLogonCount'
        if ($null -eq $kept) { return }
        if (-not (Test-NtlikeElevated)) {
            Write-NtlikeLog -Message 'Sans élévation, l''ouverture de session automatique reste active pour quelques redémarrages.' -Level Warning
            return
        }

        # Un script a pu choisir entre-temps une ouverture automatique sans fin (sans nombre), ou pour un autre compte.
        if ($null -ne (Get-NtlikeLogonValue -Name 'AutoLogonCount')) {
            $logon = Get-NtlikeAutoLogon
            $user = $script:NtlikeAutoLogonUser
            if (-not $user) { $user = Get-NtlikeCurrentUser }
            Set-NtlikeLogonValue -Name 'AutoLogonCount' -Value ([int]$kept)
            if (([int]$kept -eq 0) -and ($null -ne $logon) -and (Test-NtlikeAutoLogonUser -Account $logon.DefaultUserName -Expected $user)) {
                Set-NtlikeLogonValue -Name 'AutoAdminLogon' -Value '0'
                Remove-NtlikeLogonPassword
            }
        }

        Set-NtlikeLogonValue -Name 'NTLikeAutoLogonCount' -Value $null
        Write-NtlikeLog -Message ('Ouvertures de session automatiques restantes : {0}.' -f [int]$kept)
    }
    catch {
        Write-NtlikeLog -Message ('Ouverture de session automatique : {0}' -f $_.Exception.Message) -Level Warning
    }
}

function Get-NtlikeFinalRestartPath { return (Join-Path $NtlikeRoot 'State\PostSetup.restart') }

function Test-NtlikeFinalRestartPending {
    # Vrai entre la programmation du redémarrage final de PostSetup.ps1 (délai de 30 s) et l'arrêt de Windows : la clé volatile existe encore.
    # Comme pour un redémarrage intermédiaire, l'horloge ne compte pas et, après deux minutes, le redémarrage a été annulé.
    try { $since = Get-NtlikeFinalRestartUptime } catch { return $false }
    if ($null -eq $since) { return $false }
    $running = (Get-NtlikeUptime) - [int]$since
    return (($running -ge 0) -and ($running -lt 120000))
}

function Test-NtlikePostSetupPending {
    # Vrai tant que la phase SetupComplete n'est pas terminée. PostSetup.ps1 efface son avancement avant de programmer le
    # redémarrage final, et ne rend son verrou qu'après. Un autre déclencheur que SetupComplete.cmd peut encore l'attendre.
    if ((Test-NtlikeResumePending -Name 'PostSetup') -or (Test-NtlikeMutexInUse -Name 'NTLike-PostSetup')) { return $true }
    if (Test-NtlikeRestartOwed) { return $true }
    if (-not (Test-Path -LiteralPath (Join-Path $NtlikeRoot 'Scripts\PostSetup.ps1') -PathType Leaf)) { return $false }
    # Un utilisateur standard ne voit pas la tâche de SYSTEM : seul le déclencheur choisi dit si la phase doit encore avoir lieu.
    if ($script:NtlikeContext -eq 'User') { return ((-not (Test-NtlikePostSetupDone)) -and ($script:NtlikeLaunch -ne 'SetupComplete')) }
    return ((-not (Test-NtlikePostSetupDone)) -and (Test-NtlikeLaunchRegistered))
}

function Wait-NtlikePostSetup {
    # La première ouverture de session peut avoir lieu pendant la phase SetupComplete, ou pendant le délai de son dernier
    # redémarrage : attend sa fin, ou l'arrêt de Windows ; la phase reprend à l'ouverture de session suivante.
    # -IdleMinutes : durée admise sans que la phase s'exécute.
    param([int]$TimeoutMinutes = 240, [int]$IdleMinutes = 15)

    if (Test-NtlikePostSetupPending) {
        Write-NtlikeLog -Message 'La phase SetupComplete n''est pas terminée : attente.'
        # Durées comptées en tours de dix secondes : l'horloge est souvent remise à l'heure à l'arrivée du réseau.
        $turns = 0
        $idle = 0
        while (Test-NtlikePostSetupPending) {
            # Arrêtée sans redémarrage, elle ne reprend qu'au prochain démarrage.
            if (Test-NtlikeMutexInUse -Name 'NTLike-PostSetup') { $idle = 0 } else { $idle++ }
            if ($idle -gt (6 * $IdleMinutes)) {
                Write-NtlikeLog -Message 'La phase SetupComplete est arrêtée ; elle reprendra au prochain démarrage. La suite commence.' -Level Warning
                return
            }

            if ($turns -ge (6 * $TimeoutMinutes)) {
                Write-NtlikeLog -Message ('La phase SetupComplete n''est toujours pas terminée après {0} min : la suite commence.' -f $TimeoutMinutes) -Level Warning
                return
            }

            $turns++
            Start-Sleep -Seconds 10
        }

        Write-NtlikeLog -Message 'La phase SetupComplete est terminée.'
    }

    if (Test-NtlikeFinalRestartPending) {
        Write-NtlikeLog -Message 'Redémarrage final programmé : la suite l''attend.'
        while (Test-NtlikeFinalRestartPending) { Start-Sleep -Seconds 5 }
    }
}

function Invoke-NtlikeShutdown {
    # Redémarrage différé de 30 s : le script (et SetupComplete.cmd) se termine avant.
    param([Parameter(Mandatory = $true)][string]$Comment)

    Protect-NtlikeAutoLogon -BeforeRestart
    $shutdown = Join-Path $env:SystemRoot 'System32\shutdown.exe'
    $null = Invoke-NtlikeProcess -FilePath $shutdown -ArgumentList ('/r /t 30 /c "{0}"' -f $Comment) -SuccessExitCodes @(0, 1190) -RetryExitCodes @() -TimeoutMinutes 5
    Write-NtlikeLog -Message 'Redémarrage programmé dans 30 secondes.'
}
