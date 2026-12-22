<#
.SYNOPSIS
  Démarre un contrôleur de domaine jetable (Samba AD sur Ubuntu 24.04) dans une machine virtuelle Hyper-V.
.DESCRIPTION
  Domaine essai.ntlike.test (ESSAI), unité d'organisation « Postes », compte de jonction « jonction » auquel seule la gestion des
  ordinateurs de cette unité est déléguée, groupe « Support » (membre : technicien, même mot de passe que « jonction »).
  Mot de passe de ces comptes : variable d'environnement NTLIKE_ESSAI_MOTDEPASSE_DOMAINE.
  La machine s'installe seule (quelques minutes, accès à Internet nécessaire) ; Wait-DomainController l'attend.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $WorkDirectory,
    [int] $MemoryMegabytes = 1024
)
. (Join-Path $PSScriptRoot '..\Common.ps1')
$name = 'ntlike-domaine'
$image = 'https://cloud-images.ubuntu.com/noble/current/noble-server-cloudimg-amd64.img'
if (-not $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE) { throw 'Variable NTLIKE_ESSAI_MOTDEPASSE_DOMAINE absente.' }

Write-Section 'Contrôleur de domaine : image du système'
New-Item -ItemType Directory -Force -Path $WorkDirectory | Out-Null
$download = Join-Path $WorkDirectory 'ubuntu.qcow2'
Save-Download $image $download
$raw = Join-Path $WorkDirectory 'systeme.vhd'
$disk = Join-Path $WorkDirectory 'systeme.vhdx'
& (Join-Path $PSScriptRoot 'ConvertFrom-Qcow2.ps1') -Path $download -Destination $raw | Write-Host
if (Test-Path -LiteralPath $disk) { Remove-Item -LiteralPath $disk -Force }
Convert-VHD -Path $raw -DestinationPath $disk -VHDType Dynamic
Remove-Item -LiteralPath $raw -Force
Resize-VHD -Path $disk -SizeBytes 12GB

# Disque « CIDATA » : source NoCloud de cloud-init, lue au premier démarrage.
$seed = Join-Path $WorkDirectory 'configuration.vhdx'
if (Test-Path -LiteralPath $seed) { Remove-Item -LiteralPath $seed -Force }
New-VHD -Path $seed -SizeBytes 100MB -Dynamic | Out-Null
$volume = Mount-VHD -Path $seed -Passthru | Initialize-Disk -PartitionStyle MBR -PassThru |
    New-Partition -UseMaximumSize -AssignDriveLetter | Format-Volume -FileSystem FAT32 -NewFileSystemLabel CIDATA -Confirm:$false
try {
    $values = @{
        ADRESSE = $script:DomainControllerAddress; PASSERELLE = $script:NetworkGateway; DNS = '1.1.1.1'
        ADMINISTRATEUR = 'Admin-' + [Guid]::NewGuid().ToString('N').Substring(0, 14) + '-7'; JONCTION = $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE
    }
    foreach ($file in 'user-data', 'network-config', 'meta-data') {
        $template = Join-Path $PSScriptRoot "$file.yaml"
        $text = if (Test-Path -LiteralPath $template) { [IO.File]::ReadAllText($template) } else { "instance-id: ntlike-dc1`nlocal-hostname: dc1`n" }
        foreach ($key in $values.Keys) { $text = $text.Replace("@@$key@@", $values[$key]) }
        [IO.File]::WriteAllText(('{0}:\{1}' -f $volume.DriveLetter, $file), $text.Replace("`r`n", "`n"), (New-Object System.Text.UTF8Encoding $false))
    }
}
finally { Dismount-VHD -Path $seed }

Write-Section 'Contrôleur de domaine : machine virtuelle'
Initialize-TestNetwork -DnsServer $script:DomainControllerAddress
New-VM -Name $name -Generation 2 -MemoryStartupBytes ($MemoryMegabytes * 1MB) -VHDPath $disk -SwitchName $script:NetworkName -Path $WorkDirectory | Out-Null
Set-VM -Name $name -ProcessorCount ([Math]::Max(1, [Environment]::ProcessorCount - 1)) -DynamicMemory -MemoryMinimumBytes 512MB -MemoryMaximumBytes ($MemoryMegabytes * 1MB) -AutomaticCheckpointsEnabled $false -CheckpointType Disabled
Set-VMFirmware -VMName $name -EnableSecureBoot Off
Add-VMHardDiskDrive -VMName $name -Path $seed
Start-VM -Name $name
Write-Host "Machine $name démarrée : le domaine $script:DomainName se crée en arrière-plan."
