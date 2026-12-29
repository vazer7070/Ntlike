# --- Étapes de Microsoft (KB5025885) : certificats de 2023, révocation du PCA 2011, SVN. Chacune relit l'ordinateur avant et après ---
# Codes : 0 fait ou sans objet, 3010 redémarrage nécessaire, 1 refusé ou échoué. Windows garde une demande jusqu'à ce qu'elle soit faite.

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
            # 0x4000 reste posé une fois tout fait.
            if (-not (Test-NtlikeSbTrust -List $State.trusted -Id '076F1FEA90AC2915')) { return $false }
            return ($State.status -eq 'Updated') -or (($State.bootManager -like '*UEFI CA 2023*') -and (($State.pending -band 0x1944) -eq 0))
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
    if (Get-Command -Name 'Get-BitLockerVolume' -ErrorAction SilentlyContinue) {
        if ([string](Get-BitLockerVolume -MountPoint $env:SystemDrive -ErrorAction Stop).ProtectionStatus -eq 'On') {
            $null = Suspend-BitLocker -MountPoint $env:SystemDrive -RebootCount 2 -ErrorAction Stop
            Write-Host 'BitLocker suspendu pour deux redémarrages.'
        }
    }
}

function Invoke-NtlikeSbUpdate {
    # Lance la tâche de Windows et attend l'étape ; la tâche reprend d'elle-même au démarrage suivant.
    param([Parameter(Mandatory = $true)][string]$Action)
    $path = '\Microsoft\Windows\PI\'
    $task = Get-ScheduledTask -TaskPath $path -TaskName 'Secure-Boot-Update' -ErrorAction SilentlyContinue
    if (-not $task) { throw 'Tâche Secure-Boot-Update absente : Windows est trop ancien.' }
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
    $state = Get-NtlikeSecureBoot
    if ((-not $state) -or ($state.enabled -ne $true) -or $state.setupMode) {
        Write-Host 'Secure Boot n''est pas actif : rien à faire.'
        return 0
    }
    if (-not $state.read) { throw 'Variables de Secure Boot illisibles.' }
    if ($Action -eq 'Stop') {
        $asked = $state.pending -band 0x1BC4
        if ($asked) { Set-NtlikeSbPending -Value 0 }
        Write-Host $(if ($asked) { 'Étapes en attente annulées. Ce qui est déjà dans le micrologiciel y reste.' } else { 'Aucune étape en attente.' })
        return 0
    }

    $step = $NtlSbSteps[$Action]
    if (Test-NtlikeSbDone -State $state -Action $Action) {
        if (($Action -ne 'Svn') -or $Last) {
            Write-Host ('{0} : en place.' -f $step.Name)
            return 0
        }
    }
    if ($Action -ne 'Deploy') { Assert-NtlikeSbReady -State $state -Action $Action }
    if (($state.pending -band $step.Bits) -ne $step.Bits) {
        # Un passage suivant n'ajoute rien à une demande que Windows a commencée.
        if ((-not $Last) -and (($Action -ne 'Deploy') -or ($state.status -ne 'InProgress'))) { Set-NtlikeSbPending -Value ($state.pending -bor $step.Bits) }
    }

    $state = Invoke-NtlikeSbUpdate -Action $Action
    if (Test-NtlikeSbDone -State $state -Action $Action) {
        Write-Host ('{0} : en place.' -f $step.Name)
        return 0
    }
    $reason = ''
    if ($state.events.Count -gt 0) { $reason = ' (dernier événement : {0})' -f $state.events[0].id }
    if ($Last) { throw ('{0} : pas terminé{1}. Windows continue aux démarrages suivants.' -f $step.Name, $reason) }
    Write-Host ('{0} : redémarrage nécessaire{1}.' -f $step.Name, $reason)
    return 3010
}
