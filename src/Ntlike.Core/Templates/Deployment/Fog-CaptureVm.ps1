# @@HEADER@@
#requires -Version 5.1
# Machine Hyper-V jetable de la capture FOG : Windows n'y démarre jamais, seul FOS lit le disque.
param([Parameter(Mandatory = $true)][ValidateSet('Check', 'Create', 'Start', 'State', 'Remove')][string]$Action)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$NtlName = @@NAME@@
$NtlDisk = @@DISK@@
$NtlSwitch = @@SWITCH@@
$NtlMemoryMb = @@MEMORY@@
$NtlNote = 'NTLike : capture FOG'

function Get-NtlikeMachine { @(Get-VM -ErrorAction Stop | Where-Object { $_.Name -eq $NtlName }) | Select-Object -First 1 }

function Remove-NtlikeMachine {
    $vm = Get-NtlikeMachine
    if (-not $vm) { return }
    if ($vm.Notes -ne $NtlNote) { throw "Une autre machine virtuelle s'appelle déjà « $NtlName » : renommez-la ou changez deployment.fog.capture.hostName." }
    if ($vm.State -ne 'Off') { Stop-VM -VM $vm -TurnOff -Force }
    Remove-VM -VM $vm -Force
}

function Get-NtlikeSwitch {
    if ($NtlSwitch) {
        $found = @(Get-VMSwitch -ErrorAction Stop | Where-Object { $_.Name -eq $NtlSwitch }) | Select-Object -First 1
        if (-not $found) { throw "Commutateur virtuel « $NtlSwitch » introuvable." }
        if ($found.SwitchType -ne 'External') { Write-Warning "« $NtlSwitch » n'est pas externe : la machine n'atteindra le serveur FOG que s'il est sur ce commutateur." }
        return $found.Name
    }
    $found = @(Get-VMSwitch -ErrorAction Stop | Where-Object { $_.SwitchType -eq 'External' }) | Select-Object -First 1
    if (-not $found) { throw 'Aucun commutateur virtuel externe : créez-en un, relié au réseau du serveur FOG (New-VMSwitch -Name FOG -NetAdapterName <carte>).' }
    return $found.Name
}

function Get-NtlikeMac {
    # Même adresse à chaque capture depuis cet ordinateur : l'hôte FOG d'une capture interrompue est retrouvé.
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $hash = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes([Environment]::MachineName + '|' + $NtlName)) }
    finally { $sha.Dispose() }
    return '00155D{0:X2}{1:X2}{2:X2}' -f $hash[0], $hash[1], $hash[2]
}

switch ($Action) {
    'Check' {
        if (-not (Get-Command -Name 'Get-VM' -ErrorAction SilentlyContinue)) {
            throw 'Hyper-V est absent. Windows 10/11 : Enable-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V-All ; Windows Server : Install-WindowsFeature Hyper-V -IncludeManagementTools.'
        }
        $service = Get-Service -Name 'vmms' -ErrorAction SilentlyContinue
        if (-not $service -or $service.Status -ne 'Running') { throw 'Le service Hyper-V (vmms) est arrêté : redémarrez l''ordinateur après l''installation d''Hyper-V.' }
        Write-Host ('Commutateur : {0}' -f (Get-NtlikeSwitch))
        Remove-NtlikeMachine
    }
    'Create' {
        Remove-NtlikeMachine
        $vm = New-VM -Name $NtlName -Generation 2 -MemoryStartupBytes ([long]$NtlMemoryMb * 1MB) -VHDPath $NtlDisk -SwitchName (Get-NtlikeSwitch) -Path (Split-Path -Parent $NtlDisk)
        Set-VM -VM $vm -Notes $NtlNote -StaticMemory -ProcessorCount ([math]::Max(1, [math]::Min(4, [Environment]::ProcessorCount))) -CheckpointType Disabled -AutomaticStartAction Nothing -AutomaticStopAction TurnOff
        $adapter = Get-VMNetworkAdapter -VM $vm
        Set-VMNetworkAdapter -VMNetworkAdapter $adapter -StaticMacAddress (Get-NtlikeMac)
        # Démarrage par le réseau seulement : sans tâche FOG, la machine n'atteint jamais Windows. iPXE et FOS démarrent
        # sans Secure Boot, qui ne change rien à la capture.
        Set-VMFirmware -VM $vm -EnableSecureBoot Off -BootOrder $adapter
        Write-Host "Machine virtuelle créée : $NtlName"
    }
    'Start' { Start-VM -VM (Get-NtlikeMachine) }
    'State' {
        $vm = Get-NtlikeMachine
        if ($vm) { Write-Output ('{0} {1}' -f (Get-VMNetworkAdapter -VM $vm).MacAddress, $vm.State) }
    }
    'Remove' { Remove-NtlikeMachine }
}
