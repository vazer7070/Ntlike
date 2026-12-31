# Faux Hyper-V des essais : l'état est gardé entre deux scripts, comme le vrai ; les commandes du module et de Windows sont remplacées.
$FakeFile = Join-Path $env:NTL_FAKE 'etat.xml'
$Fake = @{ Machines = @{}; Disks = @{}; Calls = @(); Switches = @('Entreprise'); Edition = 'Professional'; Feature = 'Enabled'; Memory = 8192; Service = 'Running'; Hypervisor = $true; Refused = @(); Guest = $null; Heartbeat = 'OkApplicationsHealthy'; Screens = @() }
if (Test-Path -LiteralPath $FakeFile) { $Fake = Import-Clixml -LiteralPath $FakeFile }
function Save-Fake { $Fake | Export-Clixml -LiteralPath $FakeFile -Depth 8 }
function Add-FakeCall { param([string]$Text) $Fake.Calls = @($Fake.Calls) + $Text; Save-Fake }
function Get-FakeVm { param($Vm) $name = $(if ($Vm -is [string]) { $Vm } else { $Vm.Name }); return $Fake.Machines[$name] }
function New-FakeView {
    param($Machine)
    [pscustomobject]@{ Name = $Machine.Name; Id = [guid]$Machine.Id; State = $Machine.State; Notes = $Machine.Notes; Path = $Machine.Path; Heartbeat = $Fake.Heartbeat; Uptime = [timespan]::FromSeconds(400); CPUUsage = 3; MemoryStartup = $Machine.Memory }
}

function Get-CimInstance {
    param($ClassName, $Namespace, $Filter)
    switch ($ClassName) {
        'Win32_OperatingSystem' { [pscustomobject]@{ Caption = 'Microsoft Windows 11 Professionnel'; FreePhysicalMemory = 8000000; LastBootUpTime = (Get-Date).AddMinutes(-5) } }
        'Win32_ComputerSystem' { [pscustomobject]@{ HypervisorPresent = $Fake.Hypervisor; UserName = 'PC\admin' } }
        'Win32_Processor' { [pscustomobject]@{ VirtualizationFirmwareEnabled = $Fake.Hypervisor } }
        'Msvm_ComputerSystem' { [pscustomobject]@{ Name = $Filter } }
    }
}
function Get-CimAssociatedInstance {
    param($InputObject, $ResultClassName)
    if ($ResultClassName -eq 'Msvm_Keyboard') { return [pscustomobject]@{ Keyboard = $true } }
    $items = foreach ($pair in @(@('OSName', 'Windows 11 Pro'), @('OSVersion', '10.0.26200'), @('FullyQualifiedDomainName', 'PC-ESSAI.exemple.lan'))) { '<INSTANCE CLASSNAME="Msvm_KvpExchangeDataItem"><PROPERTY NAME="Name"><VALUE>{0}</VALUE></PROPERTY><PROPERTY NAME="Data"><VALUE>{1}</VALUE></PROPERTY></INSTANCE>' -f $pair }
    [pscustomobject]@{ GuestIntrinsicExchangeItems = @($items) }
}
# Écrans successifs : « message » (une ligne en haut), « noir », « logo » (au milieu) ; le dernier reste.
function Get-WmiObject {
    param($Namespace, $Class, $Filter)
    return [pscustomobject]@{ Class = $Class } | Add-Member -PassThru ScriptMethod GetVirtualSystemThumbnailImage {
        param($system, $width, $height)
        if (-not @($Fake.Screens).Count) { throw 'Pas d''écran.' }
        $data = New-Object byte[] ($width * $height * 2)
        switch (@($Fake.Screens)[0]) { 'message' { $data[$width * 2 * 4 + 20] = 255 } 'logo' { $data[$width * $height] = 255 } }
        if (@($Fake.Screens).Count -gt 1) { $Fake.Screens = @($Fake.Screens | Select-Object -Skip 1); Save-Fake }
        return [pscustomobject]@{ ImageData = $data }
    }
}
function Invoke-CimMethod { param($InputObject, $MethodName, $Arguments) Add-FakeCall ('touche ' + $Arguments.keyCode) }
function Get-ItemProperty { param($LiteralPath) [pscustomobject]@{ EditionID = $Fake.Edition } }
function New-Object {
    param([Parameter(Position = 0)][string]$TypeName, [Parameter(Position = 1)][object[]]$ArgumentList, [string]$ComObject)
    if ($ComObject) {
        $root = [pscustomobject]@{ Folder = '' } | Add-Member -PassThru ScriptMethod AddTree { param($folder, $withRoot) $this.Folder = $folder }
        return [pscustomobject]@{ FileSystemsToCreate = 0; VolumeName = ''; Root = $root } | Add-Member -PassThru ScriptMethod CreateResultImage { [pscustomobject]@{ ImageStream = $this.Root.Folder; BlockSize = 1; TotalBlocks = 1 } }
    }
    if ($TypeName -like '*WindowsPrincipal') { return [pscustomobject]@{} | Add-Member -PassThru ScriptMethod IsInRole { param($role) $true } }
    if ($ArgumentList) { return Microsoft.PowerShell.Utility\New-Object -TypeName $TypeName -ArgumentList $ArgumentList }
    return Microsoft.PowerShell.Utility\New-Object -TypeName $TypeName
}
Add-Type -TypeDefinition 'using System.IO; public static class NtlikeTrialDisc { public static void Save(object source, string path, int blockSize, int blocks) { File.WriteAllText(path, string.Join("\n", Directory.GetFiles((string)source))); } }'
function Start-Sleep { param($Seconds, $Milliseconds) }
function Get-Service { param($Name) if ($Fake.Service) { [pscustomobject]@{ Name = 'vmms'; Status = $Fake.Service } } }
function Start-Service { param($Name) $Fake.Service = 'Running'; Add-FakeCall 'service démarré' }
function Get-WindowsOptionalFeature { param([switch]$Online, $FeatureName) [pscustomobject]@{ State = $Fake.Feature } }
function Enable-WindowsOptionalFeature { param([switch]$Online, $FeatureName, [switch]$All, [switch]$NoRestart) $Fake.Feature = 'EnablePending'; Add-FakeCall "activer $FeatureName redémarrage=$(-not $NoRestart)"; [pscustomobject]@{ RestartNeeded = $true } }

function Get-VMHost { [pscustomobject]@{} }
function Get-VMSwitch { foreach ($name in $Fake.Switches) { [pscustomobject]@{ Name = $name; SwitchType = 'External' } } }
function Get-VM {
    param([string]$Name, $Id)
    foreach ($machine in @($Fake.Machines.Values)) { if (($Id -and ($machine.Id -eq [string]$Id)) -or ($Name -and ($machine.Name -like $Name))) { New-FakeView $machine } }
}
function New-VM {
    param($Name, $Generation, $MemoryStartupBytes, [switch]$NoVHD, $Path, $SwitchName)
    if ($env:NTL_FAKE_FAIL -eq 'New-VM') { throw 'La machine virtuelle est refusée.' }
    $Fake.Machines[$Name] = @{ Name = $Name; Id = [guid]::NewGuid().ToString(); State = 'Off'; Notes = ''; Path = (Join-Path $Path $Name); Memory = $MemoryStartupBytes; Drives = @(); Dvds = @(); Boot = @() }
    Add-FakeCall "créer génération $Generation mémoire $($MemoryStartupBytes / 1MB) commutateur $SwitchName"
    New-FakeView $Fake.Machines[$Name]
}
function Set-VM {
    param($VM, $Notes, $ProcessorCount, [switch]$StaticMemory, $CheckpointType, $AutomaticStartAction, $AutomaticStopAction, $AutomaticCheckpointsEnabled, $MemoryStartupBytes)
    $machine = Get-FakeVm $VM
    if ($PSBoundParameters.ContainsKey('Notes')) { if ($env:NTL_FAKE_FAIL -eq 'Mark') { throw 'Notes refusées.' }; $machine.Notes = $Notes }
    if ($MemoryStartupBytes) { $machine.Memory = $MemoryStartupBytes }
    if ($ProcessorCount) { Add-FakeCall "processeurs $ProcessorCount points de contrôle $CheckpointType $AutomaticCheckpointsEnabled" } else { Save-Fake }
}
function Add-VMHardDiskDrive { param($VM, $Path) (Get-FakeVm $VM).Drives += $Path; Save-Fake }
function Get-VMHardDiskDrive { param($VM) foreach ($path in (Get-FakeVm $VM).Drives) { [pscustomobject]@{ Path = $path; Kind = 'disque' } } }
function Add-VMDvdDrive { param($VM, $Path) (Get-FakeVm $VM).Dvds += $Path; Save-Fake }
function Get-VMDvdDrive { param($VM) foreach ($path in (Get-FakeVm $VM).Dvds) { [pscustomobject]@{ Path = $path; Kind = 'lecteur'; Machine = (Get-FakeVm $VM).Name } } }
function Remove-VMDvdDrive { param([Parameter(ValueFromPipeline = $true)]$Drive) process { $machine = $Fake.Machines[$Drive.Machine]; $machine.Dvds = @($machine.Dvds | Where-Object { $_ -ne $Drive.Path }); Add-FakeCall ('lecteur retiré ' + (Split-Path -Leaf $Drive.Path)) } }
function Get-VMNetworkAdapter { param($VM) [pscustomobject]@{ Path = 'carte'; Kind = 'carte'; MacAddress = '00155D010203' } }
function Set-VMFirmware { param($VM, $BootOrder, $EnableSecureBoot, $SecureBootTemplate, $FirstBootDevice) if ($FirstBootDevice) { Add-FakeCall ('démarrer sur ' + (Split-Path -Leaf $FirstBootDevice.Path)) } else { Add-FakeCall ("Secure Boot $EnableSecureBoot $SecureBootTemplate, ordre " + (@($BootOrder | ForEach-Object { Split-Path -Leaf $_.Path }) -join ', ')) } }
function Set-VMKeyProtector { param($VM, [switch]$NewLocalKeyProtector) if ($env:NTL_FAKE_FAIL -eq 'TPM') { throw 'Pas de gardien local.' } }
function Enable-VMTPM { param($VM) Add-FakeCall 'TPM' }
function Start-VM {
    param($VM)
    $machine = Get-FakeVm $VM
    if (($machine.Memory / 1MB) -gt $Fake.Memory) { throw 'Mémoire insuffisante (0x8007000E).' }
    $machine.State = 'Running'
    Add-FakeCall 'démarrée'
}
function Stop-VM { param($VM, [switch]$Force, [switch]$TurnOff) (Get-FakeVm $VM).State = 'Off'; Add-FakeCall $(if ($TurnOff) { 'coupée' } else { 'éteinte' }) }
function Remove-VM { param($VM, [switch]$Force) if ($env:NTL_FAKE_FAIL -eq 'Remove-VM') { throw 'La machine est occupée.' }; $Fake.Machines.Remove($VM.Name); Add-FakeCall ('effacée ' + $VM.Name) }

function New-VHD { param($Path, $SizeBytes, [switch]$Dynamic, $ParentPath, [switch]$Differencing) Set-Content -LiteralPath $Path -Value 'disque'; Add-FakeCall ("disque $(Split-Path -Leaf $Path) " + $(if ($ParentPath) { 'enfant de ' + (Split-Path -Leaf $ParentPath) } else { "$($SizeBytes / 1GB) Go" })) }
function Convert-VHD { param($Path, $DestinationPath, $VHDType) Set-Content -LiteralPath $DestinationPath -Value 'copie'; Add-FakeCall "copie de $(Split-Path -Leaf $Path)" }
function Get-FakeVolume { param($Path) $folder = Join-Path $env:NTL_FAKE ('volume-' + (Split-Path -Leaf $Path)); if (-not (Test-Path -LiteralPath $folder)) { $null = New-Item -ItemType Directory -Path $folder }; return $folder }
function Mount-DiskImage { param($ImagePath, $Access) $Fake.Disks[$ImagePath] = $true; Add-FakeCall "attacher $(Split-Path -Leaf $ImagePath) $Access"; $global:FakeMounted = $ImagePath; $global:FakeOffline = [bool]$Fake.Offline; $global:FakeReadOnly = [bool]$Fake.Offline }
function Dismount-DiskImage { param($ImagePath) $null = $Fake.Disks.Remove($ImagePath); Add-FakeCall "détacher $(Split-Path -Leaf $ImagePath)" }
function Get-DiskImage { param($ImagePath) [pscustomobject]@{ Number = 5; Attached = $Fake.Disks.ContainsKey($ImagePath) } }
# Windows laisse en lecture seule un disque resté hors connexion : « san », dans la référence de diskpart.
function Initialize-Disk { param($Number, $PartitionStyle) if ($global:FakeReadOnly) { throw 'Le support est protégé en écriture.' } }
function New-Partition { param($DiskNumber, [switch]$UseMaximumSize) [pscustomobject]@{ Offset = 16777216; Size = 1000 } }
function Format-Volume { param([Parameter(ValueFromPipeline = $true)]$Partition, $FileSystem, $NewFileSystemLabel, $Confirm) process { [pscustomobject]@{ Path = (Get-FakeVolume $global:FakeMounted) } } }
function Get-Disk { param($Number) [pscustomobject]@{ PartitionStyle = 'GPT'; Guid = '{1}'; IsOffline = [bool]$global:FakeOffline; IsReadOnly = [bool]$global:FakeReadOnly } }
function Set-Disk { param($Number, $IsOffline, $IsReadOnly) if ($env:NTL_FAKE_FAIL -eq 'Set-Disk') { throw 'Le support est protégé en écriture.' }; if ($null -ne $IsReadOnly) { $global:FakeReadOnly = $IsReadOnly; Add-FakeCall 'inscriptible' } else { $global:FakeOffline = $IsOffline; Add-FakeCall 'en ligne' } }
function Get-Partition { param($DiskNumber) if ($global:FakeOffline) { return }; [pscustomobject]@{ Offset = 16777216; Size = 1000 } }
function Get-Volume { param([Parameter(ValueFromPipeline = $true)]$Partition) process { [pscustomobject]@{ Path = (Get-FakeVolume $global:FakeMounted) } } }

function New-PSSession {
    param($VMId, $Credential)
    $text = $Credential.UserName + ':' + $Credential.GetNetworkCredential().Password
    if ($Fake.Refused -contains $text) { throw 'The credential is invalid.' }
    if ($Fake.Refused -contains '*') { throw 'An error has occurred which Windows PowerShell cannot handle.' }
    Add-FakeCall ('session ' + $Credential.UserName)
    return [pscustomobject]@{ User = $Credential.UserName }
}
function Remove-PSSession { param($Session) }
function Invoke-Command { param($Session, [scriptblock]$ScriptBlock, [object[]]$ArgumentList) & $ScriptBlock @ArgumentList }
function Copy-Item { param($LiteralPath, $Destination, $ToSession, [switch]$Force) Add-FakeCall "copier $(Split-Path -Leaf $LiteralPath)"; [System.IO.File]::Copy($LiteralPath, [System.IO.Path]::Combine($Destination, (Split-Path -Leaf $LiteralPath)), $true) }
