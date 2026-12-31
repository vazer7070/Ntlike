# --- Étapes de Microsoft (KB5025885) : certificats de 2023, révocation du PCA 2011, SVN. Chacune relit l'ordinateur avant et après ---
# Codes : 0 fait ou sans objet, 3010 redémarrage nécessaire, 1 refusé ou échoué. Windows garde une demande jusqu'à ce qu'elle soit faite.
# $NtlSbTouched : faux tant que rien n'a été modifié ; une erreur est alors un refus.

$NtlSbTouched = $false

$NtlSbSteps = @{
    Deploy = @{ Bits = 0x5944; Name = 'Certificats de 2023' }
    Revoke = @{ Bits = 0x80; Name = 'Révocation du PCA 2011' }
    Svn    = @{ Bits = 0x200; Name = 'SVN du gestionnaire de démarrage' }
}

function Set-NtlikeSbPending {
    param([Parameter(Mandatory = $true)][int]$Value)
    Set-ItemProperty -LiteralPath 'Registry::HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\SecureBoot' -Name 'AvailableUpdates' -Value $Value -Type DWord -ErrorAction Stop
}

function Test-NtlikeSbTrust {
    # Le certificat de cette empreinte est dans la liste.
    param($List, [Parameter(Mandatory = $true)][string]$Id)
    return @($List | Where-Object { $_.id -eq $Id }).Count -gt 0
}

function Test-NtlikeSbDone {
    param([Parameter(Mandatory = $true)]$State, [Parameter(Mandatory = $true)][string]$Action)
    switch ($Action) {
        'Deploy' {
            if (-not (Test-NtlikeSbTrust -List $State.trusted -Id '076F1FEA90AC2915')) { return $false }
            if ($State.status) { return $State.status -eq 'Updated' }
            # Un Windows plus ancien n'écrit pas l'état : KEK et gestionnaire de 2023, et rien en attente. 0x4000 reste posé une fois tout fait.
            return (Test-NtlikeSbTrust -List $State.keyExchange -Id '3CD3F0309EDAE228') -and ($State.bootManager -like '*UEFI CA 2023*') -and (($State.pending -band 0x1944) -eq 0)
        }
        'Revoke' { return Test-NtlikeSbTrust -List $State.revoked -Id 'E8E95F0733A55E8B' }
        'Svn' { return $State.svn.ContainsKey('bootmgr') -and (($State.pending -band 0x200) -eq 0) }
    }
}

function Assert-NtlikeSbReady {
    # Ce qui empêcherait l'ordinateur de démarrer après une étape irréversible.
    param([Parameter(Mandatory = $true)]$State, [Parameter(Mandatory = $true)][string]$Action)
    if (-not (Test-NtlikeSbTrust -List $State.trusted -Id '076F1FEA90AC2915')) { throw 'Windows UEFI CA 2023 n''est pas dans le micrologiciel.' }
    if ($State.bootManager -notlike '*UEFI CA 2023*') { throw 'Le gestionnaire de démarrage n''est pas celui de 2023.' }
    if (($Action -eq 'Svn') -and (-not (Test-NtlikeSbDone -State $State -Action 'Revoke'))) { throw 'Le PCA 2011 n''est pas révoqué.' }
    $success = @($State.events | Where-Object { $_.id -eq 1808 })[0]
    $blocked = @($State.events | Where-Object { ((1795, 1802) -contains $_.id) -and ((-not $success) -or ([datetime]$_.date -gt [datetime]$success.date)) })[0]
    if ($blocked) { throw ('Micrologiciel à mettre à jour d''abord (événement {0}).' -f $blocked.id) }
    if (-not (Test-NtlikeSbDone -State $State -Action 'Deploy')) { throw 'Les certificats de 2023 ne sont pas tous en place.' }
}

function Get-NtlikeSbObstacle {
    # Pourquoi Windows ne finira pas les certificats de 2023, ou $null : il réessaie à chaque démarrage, mais un refus que rien n'a suivi depuis le
    # démarrage précédent se répétera au suivant.
    param([Parameter(Mandatory = $true)]$State, [switch]$Asked)
    $reasons = @{
        1795 = 'mise à jour refusée par le micrologiciel'
        1796 = 'même erreur après un redémarrage'
        1802 = 'problème connu de ce micrologiciel'
        1803 = 'KEK non signé par le constructeur'
    }
    try {
        $filter = @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-TPM-WMI'; Id = @(1036, 1043, 1044, 1045, 1799, 1800, 1808) + @($reasons.Keys) }
        $events = @(Get-WinEvent -FilterHashtable $filter -MaxEvents 500 -ErrorAction Stop | Sort-Object -Property TimeCreated -Descending)
        $boot = (Get-CimInstance -ClassName 'Win32_OperatingSystem' -OperationTimeoutSec 15 -ErrorAction Stop).LastBootUpTime
    }
    catch { return $null }
    # Tout est fait sauf la KEK : le redémarrage n'a plus rien à terminer.
    $id = $(if ((($State.pending -band 0x1944) -eq 4) -and @($events | Where-Object { $_.Id -eq 1803 }).Count) { 1803 } else { 0 })
    # 1800 : Windows demande un redémarrage avant de poser le gestionnaire de démarrage (0x100). Ce n'est ni un refus, ni un progrès.
    $restarts = @($events | Where-Object { ($_.Id -eq 1800) -and ($_.TimeCreated -gt $boot) }).Count -and (($State.pending -band 0x100) -ne 0)
    if ((-not $id) -and (-not $Asked) -and (-not $restarts)) {
        $refusals = @()
        foreach ($entry in @($events | Where-Object { $_.Id -ne 1800 })) {
            if (-not $reasons.ContainsKey([int]$entry.Id)) { break }
            $refusals += $entry
        }
        if ($refusals.Count -and ($refusals[-1].TimeCreated -lt $boot)) { $id = [int]$refusals[0].Id }
    }
    if ($id) { return ('Windows ne finira pas, {0} (événement {1})' -f $reasons[$id], $id) }
    return $null
}

function Suspend-NtlikeSbBitLocker {
    if (Get-Command -Name 'Get-BitLockerVolume' -ErrorAction SilentlyContinue) {
        if ([string](Get-BitLockerVolume -MountPoint $env:SystemDrive -ErrorAction Stop).ProtectionStatus -eq 'On') {
            $null = Suspend-BitLocker -MountPoint $env:SystemDrive -RebootCount 2 -ErrorAction Stop
            Write-Host 'BitLocker suspendu pour deux redémarrages.'
        }
    }
}

function Test-NtlikeSbBitLockerBlocks {
    # Windows a refusé d'écrire une variable à cause de BitLocker (1032), et n'en a écrit aucune depuis.
    param([Parameter(Mandatory = $true)]$State)
    $refused = @($State.events | Where-Object { $_.id -eq 1032 })[0]
    if (-not $refused) { return $false }
    return @($State.events | Where-Object { ((1034, 1036, 1037, 1042, 1043, 1044, 1045, 1808) -contains $_.id) -and ([datetime]$_.date -gt [datetime]$refused.date) }).Count -eq 0
}

function Get-NtlikeSbTask {
    # La tâche de Windows qui fait chaque étape : sans elle, rien ne se ferait.
    $task = Get-ScheduledTask -TaskPath '\Microsoft\Windows\PI\' -TaskName 'Secure-Boot-Update' -ErrorAction SilentlyContinue
    if (-not $task) { throw 'Tâche Secure-Boot-Update absente : Windows est trop ancien.' }
    return $task
}

function Invoke-NtlikeSbUpdate {
    # Lance la tâche de Windows et attend l'étape ; la tâche reprend d'elle-même au démarrage suivant.
    param([Parameter(Mandatory = $true)][string]$Action)
    $path = '\Microsoft\Windows\PI\'
    $task = Get-NtlikeSbTask
    if ([string]$task.State -eq 'Disabled') { $null = Enable-ScheduledTask -TaskPath $path -TaskName 'Secure-Boot-Update' -ErrorAction Stop }
    Start-ScheduledTask -TaskPath $path -TaskName 'Secure-Boot-Update' -ErrorAction Stop
    for ($i = 0; $i -lt 24; $i++) {
        Start-Sleep -Seconds 5
        $state = Get-NtlikeSecureBoot
        if (Test-NtlikeSbDone -State $state -Action $Action) { break }
        if (([string](Get-ScheduledTask -TaskPath $path -TaskName 'Secure-Boot-Update').State -ne 'Running') -and ($i -ge 5)) { break }
    }
    return $state
}

function Invoke-NtlikeSbPrepare {
    # -Last : dernier passage, une étape encore incomplète est un échec.
    param([Parameter(Mandatory = $true)][ValidateSet('Deploy', 'Revoke', 'Svn', 'Stop')][string]$Action, [switch]$Last)
    if ($Action -eq 'Stop') {
        # Le Registre suffit : Secure Boot peut être désactivé, ou ses variables illisibles.
        $pending = [int](Get-NtlikeSbValue -Key '' -Name 'AvailableUpdates')
        $asked = $pending -band 0x1BC4
        if ($asked) { Set-NtlikeSbPending -Value ($pending -band (-bnot 0x5BC4)) }
        Write-Host $(if ($asked) { 'Étapes en attente annulées. Ce qui est déjà dans le micrologiciel y reste.' } else { 'Aucune étape en attente.' })
        return 0
    }

    $state = Get-NtlikeSecureBoot
    if ((-not $state) -or ($state.enabled -ne $true) -or $state.setupMode) {
        Write-Host 'Secure Boot n''est pas actif : rien à faire.'
        return 0
    }
    if (-not $state.read) { throw 'Variables de Secure Boot illisibles.' }

    $step = $NtlSbSteps[$Action]
    if (Test-NtlikeSbDone -State $state -Action $Action) {
        if (($Action -ne 'Svn') -or $Last) {
            Write-Host ('{0} : en place.' -f $step.Name)
            return 0
        }
    }
    if ($Action -ne 'Deploy') { Assert-NtlikeSbReady -State $state -Action $Action }
    # Avant de suspendre BitLocker et d'écrire la demande : laissée là, elle serait faite le jour où une mise à jour apporte la tâche.
    $null = Get-NtlikeSbTask
    $script:NtlSbTouched = $true
    if (($Action -ne 'Deploy') -or (Test-NtlikeSbBitLockerBlocks -State $state)) { Suspend-NtlikeSbBitLocker }
    $ask = $false
    if (($state.pending -band $step.Bits) -ne $step.Bits) {
        # Un passage suivant n'ajoute rien à une demande que Windows a commencée.
        $ask = $(if ($Action -eq 'Deploy') { (($state.pending -band 0x1944) -eq 0) -or ($state.status -eq 'NotStarted') } else { -not $Last })
        if ($ask) { Set-NtlikeSbPending -Value ($state.pending -bor $step.Bits) }
    }

    $state = Invoke-NtlikeSbUpdate -Action $Action
    if (Test-NtlikeSbDone -State $state -Action $Action) {
        Write-Host ('{0} : en place.' -f $step.Name)
        return 0
    }
    if (($Action -eq 'Deploy') -and ($obstacle = Get-NtlikeSbObstacle -State $state -Asked:$ask)) { throw ('{0} : {1}.' -f $step.Name, $obstacle) }
    $reason = ''
    if ($state.events.Count -gt 0) { $reason = ' (dernier événement : {0})' -f $state.events[0].id }
    if ($Last) { throw ('{0} : pas terminé{1}. Windows continue aux démarrages suivants.' -f $step.Name, $reason) }
    Write-Host ('{0} : redémarrage nécessaire{1}.' -f $step.Name, $reason)
    return 3010
}
