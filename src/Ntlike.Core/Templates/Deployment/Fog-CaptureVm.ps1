# @@HEADER@@
#requires -Version 5.1
# Machine Hyper-V jetable de la capture FOG : Windows n'y démarre jamais, seul FOS lit le disque.
param([Parameter(Mandatory = $true)][ValidateSet('Probe', 'Check', 'Create', 'Start', 'State', 'Remove')][string]$Action)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$NtlName = @@NAME@@
$NtlDisk = @@DISK@@
$NtlSwitch = @@SWITCH@@
$NtlMemoryMb = @@MEMORY@@
$NtlNote = 'NTLike : capture FOG'

function Get-NtlikeMachine {
    $found = @(Get-VM -ErrorAction Stop | Where-Object { $_.Name -eq $NtlName })
    if ($found.Count -gt 1) { throw "Plusieurs machines virtuelles portent le nom « $NtlName »." }
    if ($found.Count -eq 1) { return $found[0] }
}

function Assert-NtlikeMachine {
    param($Vm)
    if ($Vm -and $Vm.Notes -ne $NtlNote) { throw "Une autre machine virtuelle s'appelle déjà « $NtlName » : changez le nom de la machine de capture." }
}

function Remove-NtlikeMachine {
    $vm = Get-NtlikeMachine
    if (-not $vm) { return }
    Assert-NtlikeMachine $vm
    if ($vm.State -ne 'Off') { Stop-VM -VM $vm -TurnOff -Force }
    Remove-VM -VM $vm -Force
}

function Get-NtlikeSwitch {
    if ($NtlSwitch) {
        $found = @(Get-VMSwitch -ErrorAction Stop | Where-Object { $_.Name -eq $NtlSwitch }) | Select-Object -First 1
        if (-not $found) { throw "Commutateur virtuel « $NtlSwitch » introuvable." }
        if ($found.SwitchType -ne 'External') { Write-Warning "« $NtlSwitch » n'est pas externe : la machine n'atteindra que ce qui est sur ce commutateur." }
        return $found.Name
    }
    $found = @(Get-VMSwitch -ErrorAction Stop | Where-Object { $_.SwitchType -eq 'External' }) | Select-Object -First 1
    if (-not $found) { throw 'Aucun commutateur virtuel externe : créez-en un, relié au réseau du serveur FOG.' }
    return $found.Name
}

function Get-NtlikeMac {
    # Même adresse à chaque capture depuis cet ordinateur : l'hôte FOG d'une capture interrompue est retrouvé.
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $hash = $sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes([Environment]::MachineName + '|' + $NtlName)) }
    finally { $sha.Dispose() }
    return '00155D{0:X2}{1:X2}{2:X2}' -f $hash[0], $hash[1], $hash[2]
}

function Test-NtlikeHyperV {
    if (-not (Get-Command -Name 'Get-VM' -ErrorAction SilentlyContinue)) { throw 'Hyper-V est absent : activez-le dans les fonctionnalités de Windows.' }
    $service = Get-Service -Name 'vmms' -ErrorAction SilentlyContinue
    if (-not $service -or $service.Status -ne 'Running') { throw 'Le service Hyper-V (vmms) est arrêté : redémarrez l''ordinateur après son installation.' }
    Write-Host ('Commutateur : {0}' -f (Get-NtlikeSwitch))
    Assert-NtlikeMachine (Get-NtlikeMachine)
}

& {
    switch ($Action) {
        'Probe' {
            # L'adresse de la future machine permet de contrôler son hôte FOG avant la construction.
            Write-Host ('MAC : {0}' -f (Get-NtlikeMac))
            # Message seul : PowerShell couperait une erreur à la largeur de la console.
            try { Test-NtlikeHyperV }
            catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
        }
        'Check' {
            Test-NtlikeHyperV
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
        'Start' {
            $vm = Get-NtlikeMachine
            Assert-NtlikeMachine $vm
            if (-not $vm) { throw "Machine virtuelle de capture introuvable." }
            Start-VM -VM $vm
        }
        'State' {
            $vm = Get-NtlikeMachine
            Assert-NtlikeMachine $vm
            if ($vm) {
                $adapters = @(Get-VMNetworkAdapter -VM $vm -ErrorAction Stop)
                if ($adapters.Count -ne 1) { throw "La machine de capture doit avoir une seule carte réseau." }
                Write-Output ('{0} {1}' -f $adapters[0].MacAddress, $vm.State)
            }
        }
        'Remove' { Remove-NtlikeMachine }
    }
} @@WARNINGS@@
