# --- Machines d'essai de NTLike dans Hyper-V (Windows PowerShell 5.1) ---
# Seule une machine au nom d'essai et marquée par NTLike est lue, arrêtée ou effacée. Rien d'autre n'est créé sur cet ordinateur : une
# machine isolée a une carte réseau débranchée, sans commutateur.

$NtlPrefix = 'NTLike-Essai-'
$NtlMarkText = '##ntlike-trial '

function Get-NtlText {
    param($ErrorRecord)
    return ((([string]$ErrorRecord.Exception.GetBaseException().Message) -replace '\s+', ' ').Trim())
}

# ----- Hyper-V de cet ordinateur ---------------------------------------------

function Get-NtlStatus {
    $status = [ordered]@{ state = 'unavailable'; edition = ''; freeMemoryMb = 0; processors = [Environment]::ProcessorCount; switches = @(); detail = '' }
    $os = Get-CimInstance -ClassName Win32_OperatingSystem
    $status.edition = ([string]$os.Caption).Trim()
    $status.freeMemoryMb = [int]([long]$os.FreePhysicalMemory / 1024)
    $id = [string](Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').EditionID
    if ($id -like 'Core*') { $status.state = 'notSupported'; return $status }
    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    $elevated = (New-Object System.Security.Principal.WindowsPrincipal($identity)).IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $elevated) { $status.state = 'notElevated'; return $status }
    $service = Get-Service -Name 'vmms' -ErrorAction SilentlyContinue
    if ($service -and (Get-Command -Name 'New-VM' -ErrorAction SilentlyContinue)) {
        try {
            if ([string]$service.Status -ne 'Running') { Start-Service -Name 'vmms' -ErrorAction Stop }
            $null = Get-VMHost -ErrorAction Stop
            $status.switches = @(Get-VMSwitch -ErrorAction Stop | ForEach-Object { [ordered]@{ name = [string]$_.Name; type = [string]$_.SwitchType } })
            if ((Get-CimInstance -ClassName Win32_ComputerSystem).HypervisorPresent) { $status.state = 'ready' } else { $status.state = Get-NtlVirtualization -Default 'restartRequired' }
        }
        catch { $status.detail = Get-NtlText $_ }
        return $status
    }
    $feature = Get-WindowsOptionalFeature -Online -FeatureName 'Microsoft-Hyper-V' -ErrorAction SilentlyContinue
    if (-not $feature) { $status.state = 'notSupported' }
    elseif ([string]$feature.State -eq 'EnablePending') { $status.state = 'restartRequired' }
    else { $status.state = Get-NtlVirtualization -Default 'notEnabled' }
    return $status
}

function Get-NtlVirtualization {
    param([string]$Default)
    if ((Get-CimInstance -ClassName Win32_ComputerSystem).HypervisorPresent) { return $Default }
    foreach ($processor in @(Get-CimInstance -ClassName Win32_Processor)) { if ($processor.VirtualizationFirmwareEnabled) { return $Default } }
    return 'noVirtualization'
}

function Enable-NtlHyperV {
    # L'ordinateur n'est jamais redémarré d'ici.
    $restart = $false
    foreach ($name in @('Microsoft-Hyper-V-All', 'Microsoft-Hyper-V', 'Microsoft-Hyper-V-Management-PowerShell')) {
        $feature = Get-WindowsOptionalFeature -Online -FeatureName $name -ErrorAction SilentlyContinue
        if ((-not $feature) -or ([string]$feature.State -like 'Enable*')) { continue }
        Write-Host ('Activation : ' + $name)
        $result = Enable-WindowsOptionalFeature -Online -FeatureName $name -All -NoRestart -WarningAction SilentlyContinue -ErrorAction Stop
        if ($result.RestartNeeded) { $restart = $true }
    }
    return $restart
}

# ----- Machines marquées -----------------------------------------------------

function Get-NtlMark {
    param($Vm)
    foreach ($line in ([string]$Vm.Notes -split "`r?`n")) {
        if ($line.StartsWith($NtlMarkText, [System.StringComparison]::Ordinal)) { return $line.Substring($NtlMarkText.Length) }
    }
    # Essai coupé entre la création de la machine et sa marque : son dossier la porte déjà.
    if (-not [string]$Vm.Path) { return $null }
    $file = Join-Path (Split-Path -Parent ([string]$Vm.Path)) 'essai.json'
    if (Test-Path -LiteralPath $file -PathType Leaf) {
        $text = [System.IO.File]::ReadAllText($file)
        if ($text.Contains('"' + [string]$Vm.Name + '"')) { return $text }
    }
    return $null
}

function Get-NtlMachine {
    param([string]$Name, [switch]$Optional)
    $vm = @(Get-VM -Name $Name -ErrorAction SilentlyContinue | Where-Object { [string]$_.Name -eq $Name }) | Select-Object -First 1
    if (-not $vm) {
        if ($Optional) { return $null }
        throw ('La machine ' + $Name + ' n''existe plus.')
    }
    if ((-not $Name.StartsWith($NtlPrefix, [System.StringComparison]::Ordinal)) -or (-not (Get-NtlMark $vm))) { throw ('La machine ' + $Name + ' n''est pas une machine d''essai de NTLike.') }
    return $vm
}

function Get-NtlMachines {
    return @(foreach ($vm in @(Get-VM -Name ($NtlPrefix + '*') -ErrorAction SilentlyContinue)) {
            $mark = Get-NtlMark $vm
            if ($mark) { [ordered]@{ name = [string]$vm.Name; machineId = [string]$vm.Id; mark = [string]$mark } }
        })
}

function Set-NtlMark {
    param($Vm, [string]$Mark)
    Set-VM -VM $Vm -Notes ('Machine d''essai de NTLike : effacée avec son essai.' + "`r`n" + $NtlMarkText + $Mark)
}

# ----- Disques ---------------------------------------------------------------

function Use-NtlDisk {
    # Attache un disque le temps d'un travail et rend ce que le travail rend.
    param([string]$Path, [scriptblock]$Block, [switch]$Write)
    $access = 'ReadOnly'
    if ($Write) { $access = 'ReadWrite' }
    $null = Mount-DiskImage -ImagePath $Path -Access $access -ErrorAction Stop
    try {
        $number = $null
        for ($try = 0; ($try -lt 40) -and ($null -eq $number); $try++) {
            $number = (Get-DiskImage -ImagePath $Path -ErrorAction Stop).Number
            if ($null -eq $number) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $number) { throw 'Le disque virtuel n''apparaît pas dans Windows.' }
        $disk = Get-Disk -Number $number
        if ($disk.IsOffline) {
            try { Set-Disk -Number $number -IsOffline $false -ErrorAction Stop }
            catch { throw ('Windows garde ce disque virtuel hors connexion : ' + $_.Exception.Message) }
            # Un disque neuf n'a pas de partition ; les autres paraissent un instant après.
            for ($try = 0; ($try -lt 20) -and ([string]$disk.PartitionStyle -ne 'RAW') -and (-not (Get-Partition -DiskNumber $number -ErrorAction SilentlyContinue)); $try++) { Start-Sleep -Milliseconds 500 }
        }
        # Windows met aussi en lecture seule un disque qu'il laisse hors connexion.
        if ($Write -and (Get-Disk -Number $number).IsReadOnly) { Set-Disk -Number $number -IsReadOnly $false -ErrorAction Stop }
        return (& $Block $number)
    }
    finally { $null = Dismount-DiskImage -ImagePath $Path -ErrorAction SilentlyContinue }
}

function New-NtlDataDisk {
    $null = New-VHD -Path $NtlDataDisk -SizeBytes ($NtlDataGb * 1GB) -Dynamic -ErrorAction Stop
    Use-NtlDisk -Path $NtlDataDisk -Write -Block {
        param($number)
        $null = Initialize-Disk -Number $number -PartitionStyle GPT -ErrorAction Stop
        $volume = New-Partition -DiskNumber $number -UseMaximumSize -ErrorAction Stop | Format-Volume -FileSystem NTFS -NewFileSystemLabel 'Donnees' -Confirm:$false -ErrorAction Stop
        $bytes = New-Object byte[] (16MB)
        (New-Object System.Random 7).NextBytes($bytes)
        [System.IO.File]::WriteAllBytes([System.IO.Path]::Combine([string]$volume.Path, 'temoin.bin'), $bytes)
    }
}

function Get-NtlFingerprint {
    # Ce qu'un effacement changerait : partitions et contenu des fichiers.
    return (Use-NtlDisk -Path $NtlDataDisk -Block {
            param($number)
            $disk = Get-Disk -Number $number
            $lines = @('style ' + [string]$disk.PartitionStyle + ', identifiant ' + [string]$disk.Guid)
            foreach ($partition in @(Get-Partition -DiskNumber $number -ErrorAction SilentlyContinue | Sort-Object -Property Offset)) {
                $lines += 'partition à ' + [string]$partition.Offset + ', ' + [string]$partition.Size + ' octets'
                $volume = $partition | Get-Volume -ErrorAction SilentlyContinue
                if (-not $volume) { continue }
                foreach ($file in [System.IO.Directory]::GetFiles([string]$volume.Path)) {
                    $stream = [System.IO.File]::OpenRead($file)
                    $sha = [System.Security.Cryptography.SHA256]::Create()
                    try { $lines += [System.IO.Path]::GetFileName($file) + ' ' + [System.BitConverter]::ToString($sha.ComputeHash($stream)) } finally { $sha.Dispose(); $stream.Dispose() }
                }
            }
            $lines -join "`n"
        })
}

function New-NtlAnswerDisc {
    # Petit disque optique, écrit par Windows (IMAPI) : l'installation cherche autounattend.xml sur tous les lecteurs.
    if (-not ('NtlikeTrialDisc' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices.ComTypes;
public static class NtlikeTrialDisc
{
    public static void Save(object source, string path, int blockSize, int blocks)
    {
        IStream stream = (IStream)source;
        byte[] buffer = new byte[blockSize];
        using (FileStream output = File.Create(path))
        {
            for (int i = 0; i < blocks; i++) { stream.Read(buffer, blockSize, IntPtr.Zero); output.Write(buffer, 0, blockSize); }
        }
    }
}
'@
    }
    $image = New-Object -ComObject 'IMAPI2FS.MsftFileSystemImage'
    $image.FileSystemsToCreate = 3
    $image.VolumeName = 'REPONSES'
    $image.Root.AddTree((Split-Path -Parent $NtlAnswerFile), $false)
    $result = $image.CreateResultImage()
    [NtlikeTrialDisc]::Save($result.ImageStream, $NtlAnswerDisc, $result.BlockSize, $result.TotalBlocks)
}

function Add-NtlAnswerFile {
    # Disque déjà installé : les réponses vont dans la copie de la machine.
    $placed = Use-NtlDisk -Path $NtlSystemDisk -Write -Block {
        param($number)
        foreach ($partition in @(Get-Partition -DiskNumber $number)) {
            $volume = $partition | Get-Volume -ErrorAction SilentlyContinue
            if (-not $volume) { continue }
            $windows = [System.IO.Path]::Combine([string]$volume.Path, 'Windows')
            if (-not [System.IO.Directory]::Exists([System.IO.Path]::Combine($windows, 'System32'))) { continue }
            $panther = [System.IO.Path]::Combine($windows, 'Panther')
            $null = [System.IO.Directory]::CreateDirectory($panther)
            [System.IO.File]::Copy($NtlAnswerFile, [System.IO.Path]::Combine($panther, 'unattend.xml'), $true)
            return $true
        }
    }
    if (-not $placed) { throw 'Aucun Windows sur ce disque virtuel.' }
}

# ----- Création --------------------------------------------------------------

function New-NtlMachine {
    $notes = New-Object System.Collections.ArrayList
    switch ($NtlMedia) {
        'iso' { $null = New-VHD -Path $NtlSystemDisk -SizeBytes ($NtlDiskGb * 1GB) -Dynamic -ErrorAction Stop }
        'network' { $null = New-VHD -Path $NtlSystemDisk -SizeBytes ($NtlDiskGb * 1GB) -Dynamic -ErrorAction Stop }
        'disk' {
            # Le disque d'origine n'est jamais modifié : la machine écrit dans un disque enfant, ou dans une copie quand le système est lu éteint.
            if ($NtlCopyDisk -or ([System.IO.Path]::GetExtension($NtlMediaPath) -ne '.vhdx')) { Convert-VHD -Path $NtlMediaPath -DestinationPath $NtlSystemDisk -VHDType Dynamic -ErrorAction Stop }
            else { $null = New-VHD -Path $NtlSystemDisk -ParentPath $NtlMediaPath -Differencing -ErrorAction Stop }
        }
    }
    if ($NtlDataDisk) { New-NtlDataDisk }
    if ($NtlAnswerFile) { if ($NtlMedia -eq 'iso') { New-NtlAnswerDisc } else { Add-NtlAnswerFile } }

    $network = @{}
    if ($NtlSwitch) { $network.SwitchName = $NtlSwitch }
    $vm = New-VM -Name $NtlName -Generation 2 -MemoryStartupBytes ($NtlMemoryMb * 1MB) -NoVHD -Path $NtlFolder @network -ErrorAction Stop
    try {
        Set-NtlMark -Vm $vm -Mark $NtlMark
        $settings = @{ ProcessorCount = [Math]::Min($NtlProcessors, [Environment]::ProcessorCount); StaticMemory = $true; CheckpointType = 'Disabled'; AutomaticStartAction = 'Nothing'; AutomaticStopAction = 'TurnOff' }
        if ((Get-Command -Name 'Set-VM').Parameters.ContainsKey('AutomaticCheckpointsEnabled')) { $settings.AutomaticCheckpointsEnabled = $false }
        Set-VM -VM $vm @settings -ErrorAction Stop
        if ($settings.ProcessorCount -lt $NtlProcessors) { $null = $notes.Add(('{0} processeurs au lieu de {1}' -f $settings.ProcessorCount, $NtlProcessors)) }

        $disks = @($NtlSystemDisk)
        if ($NtlDataDisk) { if ($NtlDataFirst) { $disks = @($NtlDataDisk, $NtlSystemDisk) } else { $disks = @($NtlSystemDisk, $NtlDataDisk) } }
        foreach ($disk in $disks) { Add-VMHardDiskDrive -VM $vm -Path $disk -ErrorAction Stop }
        $system = Get-VMHardDiskDrive -VM $vm | Where-Object { [string]$_.Path -eq $NtlSystemDisk } | Select-Object -First 1
        $order = @($system)
        if ($NtlMedia -eq 'iso') {
            Add-VMDvdDrive -VM $vm -Path $NtlMediaPath -ErrorAction Stop
            $order = @((Get-VMDvdDrive -VM $vm | Select-Object -First 1), $system)
        }
        elseif ($NtlMedia -eq 'network') { $order = @((Get-VMNetworkAdapter -VM $vm | Select-Object -First 1), $system) }
        if ($NtlAnswerFile -and ($NtlMedia -eq 'iso')) { Add-VMDvdDrive -VM $vm -Path $NtlAnswerDisc -ErrorAction Stop }
        if ($NtlExtraIso) { Add-VMDvdDrive -VM $vm -Path $NtlExtraIso -ErrorAction Stop }

        if ($NtlSecureBoot) { Set-VMFirmware -VM $vm -BootOrder $order -EnableSecureBoot On -SecureBootTemplate $NtlSecureBoot -ErrorAction Stop }
        else { Set-VMFirmware -VM $vm -BootOrder $order -EnableSecureBoot Off -ErrorAction Stop }
        if ($NtlTpm) {
            try {
                Set-VMKeyProtector -VM $vm -NewLocalKeyProtector -ErrorAction Stop
                Enable-VMTPM -VM $vm -ErrorAction Stop
            }
            catch { $null = $notes.Add('Sans puce TPM : ' + (Get-NtlText $_)) }
        }
    }
    catch {
        # Une machine à moitié faite ne reste pas.
        Remove-VM -VM $vm -Force -ErrorAction SilentlyContinue
        throw
    }
    return @($notes)
}

# ----- Marche et arrêt -------------------------------------------------------

function Test-NtlPrompt {
    # Le message est la seule chose à l'écran : une ligne en haut, le reste noir.
    param($Vm)
    try { $data = Get-NtlPixels -Vm $Vm -Width 1024 -Height 768 } catch { return $false }
    if (-not $data) { return $false }
    $band = [Math]::Min($data.Length, 1024 * 2 * 192)
    $text = [System.Text.Encoding]::GetEncoding(28591)
    $black = [char]0
    return (($text.GetString($data, 0, $band).Trim($black).Length -gt 0) -and ($text.GetString($data, $band, $data.Length - $band).Trim($black).Length -eq 0))
}

function Send-NtlKeys {
    # « Appuyez sur une touche » : la touche Espace est envoyée tant que le message peut paraître, et plus dès qu'il a disparu ;
    # une touche de trop arriverait dans l'installation de Windows, où elle ouvre un lien.
    param($Vm)
    $computer = Get-CimInstance -Namespace 'root\virtualization\v2' -ClassName 'Msvm_ComputerSystem' -Filter ("Name='{0}'" -f ([string]$Vm.Id).ToUpperInvariant())
    $keyboard = Get-CimAssociatedInstance -InputObject $computer -ResultClassName 'Msvm_Keyboard'
    $seen = $false
    for ($i = 0; $i -lt 15; $i++) {
        $asked = Test-NtlPrompt -Vm $Vm
        if ($seen -and (-not $asked)) { break }
        $seen = $asked
        $null = Invoke-CimMethod -InputObject $keyboard -MethodName 'TypeKey' -Arguments @{ keyCode = [uint32]32 } -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 700
    }
}

function Start-NtlMachine {
    $vm = Get-NtlMachine -Name $NtlName
    if ([string]$vm.State -eq 'Running') { return '' }
    if ($NtlFromMedia) {
        $first = Get-VMDvdDrive -VM $vm | Select-Object -First 1
        if ($first) { Set-VMFirmware -VM $vm -FirstBootDevice $first -ErrorAction Stop }
    }
    $wanted = [int]([long]$vm.MemoryStartup / 1MB)
    $memory = $wanted
    while ($true) {
        try { Start-VM -VM $vm -ErrorAction Stop; break }
        catch {
            # Mémoire de l'ordinateur insuffisante (0x8007000E) : un peu moins pour la machine, tant que l'installation l'accepte.
            if (($_.Exception.Message -notmatch '0x8007000E|0x800705AA') -or ($memory - 256 -lt $NtlLeastMb)) { throw }
            $memory -= 256
            Set-VM -VM $vm -MemoryStartupBytes ($memory * 1MB) -ErrorAction Stop
        }
    }
    if ($NtlKeys -and $NtlFromMedia) { Send-NtlKeys -Vm $vm }
    if ($memory -ne $wanted) { return ('{0} Mo de mémoire au lieu de {1}' -f $memory, $wanted) }
    return ''
}

function Stop-NtlMachine {
    param([string]$Name, [bool]$Cut, [switch]$Optional)
    $vm = Get-NtlMachine -Name $Name -Optional:$Optional
    if ((-not $vm) -or ([string]$vm.State -eq 'Off')) { return }
    if (-not $Cut) {
        try { Stop-VM -VM $vm -Force -ErrorAction Stop }
        catch { Write-Host ('Arrêt refusé par le système : ' + (Get-NtlText $_)) }
        for ($i = 0; ($i -lt 60) -and ([string](Get-VM -Id $vm.Id).State -ne 'Off'); $i++) { Start-Sleep -Seconds 2 }
    }
    if ([string](Get-VM -Id $vm.Id).State -ne 'Off') { Stop-VM -VM $vm -TurnOff -Force -ErrorAction Stop }
}

function Remove-NtlMachine {
    param([string]$Name)
    $vm = Get-NtlMachine -Name $Name -Optional
    if (-not $vm) { return }
    Stop-NtlMachine -Name $Name -Cut $true
    Remove-VM -VM $vm -Force -ErrorAction Stop
}

function Dismount-NtlDisks {
    # Un essai coupé a pu laisser un disque attaché.
    param([string]$Folder)
    foreach ($file in @(Get-ChildItem -LiteralPath $Folder -Recurse -File -Filter '*.vhdx' -ErrorAction SilentlyContinue)) {
        $image = Get-DiskImage -ImagePath $file.FullName -ErrorAction SilentlyContinue
        if ($image -and $image.Attached) { $null = Dismount-DiskImage -ImagePath $file.FullName -ErrorAction SilentlyContinue }
    }
}

# ----- Dans la machine (PowerShell Direct) -----------------------------------

function Get-NtlCredentials {
    # Mots de passe donnés par l'environnement de ce seul processus, jamais en paramètre d'une commande.
    for ($i = 0; ; $i++) {
        $user = [Environment]::GetEnvironmentVariable('NTL_TRIAL_USER_' + $i)
        if (-not $user) { break }
        $secure = [System.Net.NetworkCredential]::new('', [Environment]::GetEnvironmentVariable('NTL_TRIAL_PASSWORD_' + $i)).SecurePassword
        if ($user -notmatch '[\\@]') { [System.Management.Automation.PSCredential]::new('.\' + $user, $secure) }
        [System.Management.Automation.PSCredential]::new($user, $secure)
    }
}

function Open-NtlSession {
    # Session avec le premier compte accepté ; $script:NtlAnswer dit pourquoi il n'y en a pas.
    param($Vm)
    $script:NtlAnswer = 'noAccount'
    $script:NtlAnswerDetail = ''
    foreach ($credential in @(Get-NtlCredentials)) {
        try {
            $session = New-PSSession -VMId $Vm.Id -Credential $credential -ErrorAction Stop
            $script:NtlAnswer = 'ok'
            return $session
        }
        catch {
            $script:NtlAnswerDetail = Get-NtlText $_
            if ($script:NtlAnswerDetail -match 'credential|identification') { $script:NtlAnswer = 'refused'; continue }
            $script:NtlAnswer = 'unreachable'
            return $null
        }
    }
    return $null
}

$NtlGuestState = {
    param($logs)
    $logs = [Environment]::ExpandEnvironmentVariables($logs)
    $ProgressPreference = 'SilentlyContinue'
    function Get-Value([string]$Key, [string]$Name) { [Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\' + $Key, $Name, $null) }
    $root = Join-Path $env:SystemRoot 'Setup\NTLike'
    $started = Test-Path -LiteralPath (Join-Path $root 'State\PostSetup.resume.json')
    $done = (Test-Path -LiteralPath (Join-Path $root 'State\PostSetup.done')) -and (-not $started)
    $owed = Test-Path -LiteralPath (Join-Path $root 'State\PostSetup.restart-owed')
    $logon = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
    $boot = (Get-CimInstance -ClassName Win32_OperatingSystem).LastBootUpTime
    # Clé volatile de PostSetup.ps1 : tant qu'elle existe, Windows n'a pas redémarré, quelle que soit l'horloge ; après dix minutes, le
    # redémarrage a été annulé. Sans elle, un témoin daté de plus de dix minutes, avant ou après, est celui d'un redémarrage passé.
    $since = Get-Value 'SOFTWARE\NTLikeFinalRestart' 'Uptime'
    if ($null -ne $since) { $running = [Environment]::TickCount - [int]$since; $restarting = ($running -ge 0) -and ($running -lt 600000) }
    else {
        $restart = Get-Item -LiteralPath (Join-Path $root 'State\PostSetup.restart') -Force -ErrorAction SilentlyContinue
        $restarting = [bool]$restart -and ($restart.LastWriteTime -gt $boot) -and ([Math]::Abs(((Get-Date) - $restart.LastWriteTime).TotalMinutes) -lt 10)
    }
    $first = $null
    $result = Join-Path $logs 'FirstLogon.result.json'
    if (Test-Path -LiteralPath $result) { try { $first = [System.IO.File]::ReadAllText($result) | ConvertFrom-Json } catch { $first = $null } }
    $log = Test-Path -LiteralPath (Join-Path $logs 'PostSetup.log')
    [pscustomobject]@{
        name = [string]$env:COMPUTERNAME
        user = [string](Get-CimInstance -ClassName Win32_ComputerSystem).UserName
        uptime = [int]((Get-Date) - $boot).TotalSeconds
        setup = [bool](Get-Value 'SYSTEM\Setup' 'OOBEInProgress') -or [bool](Get-Value 'SYSTEM\Setup' 'SystemSetupInProgress')
        postSetup = (Test-Path -LiteralPath (Join-Path $root 'Scripts\PostSetup.ps1')) -or $done -or $started
        postSetupDone = $done
        postSetupRunning = $started -or ($log -and (-not $done))
        firstLogon = (Test-Path -LiteralPath (Join-Path $root 'Scripts\FirstLogon.ps1')) -or [bool]$first
        firstLogonDone = [bool]$first -and (-not [bool]$first.restartPending)
        autoLogon = ([string](Get-Value $logon 'AutoAdminLogon') -eq '1') -or ([int](Get-Value $logon 'NTLikeAutoLogonCount') -gt 0)
        restartPending = $owed -or $restarting
    }
}

function Get-NtlState {
    $vm = Get-NtlMachine -Name $NtlName -Optional
    if (-not $vm) { return [ordered]@{ exists = $false } }
    $state = [ordered]@{
        exists = $true; running = ([string]$vm.State -eq 'Running'); heartbeat = ([string]$vm.Heartbeat -like 'Ok*'); uptime = [int]$vm.Uptime.TotalSeconds; cpu = [int]$vm.CPUUsage
        system = ''; name = ''; address = ''; answer = 'noAccount'; answerDetail = ''; guest = $null
    }
    $card = Get-VMNetworkAdapter -VM $vm -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($card) { $state.address = [string]$card.MacAddress }
    if (-not $state.heartbeat) { return $state }
    try {
        $computer = Get-CimInstance -Namespace 'root\virtualization\v2' -ClassName 'Msvm_ComputerSystem' -Filter ("Name='{0}'" -f ([string]$vm.Id).ToUpperInvariant())
        $values = @{}
        foreach ($item in (Get-CimAssociatedInstance -InputObject $computer -ResultClassName 'Msvm_KvpExchangeComponent').GuestIntrinsicExchangeItems) {
            $pair = @{}
            foreach ($property in ([xml]$item).INSTANCE.PROPERTY) { $pair[[string]$property.NAME] = [string]$property.VALUE }
            $values[$pair.Name] = $pair.Data
        }
        $state.system = ([string]$values.OSName + ' ' + [string]$values.OSVersion).Trim()
        $state.name = ([string]$values.FullyQualifiedDomainName).Split('.')[0]
    }
    catch { $null = $_ }
    $session = Open-NtlSession -Vm $vm
    $state.answer = $script:NtlAnswer
    $state.answerDetail = $script:NtlAnswerDetail
    if ($session) {
        try { $state.guest = Invoke-Command -Session $session -ScriptBlock $NtlGuestState -ArgumentList $NtlLogs -ErrorAction Stop | Select-Object -Property * -ExcludeProperty PSComputerName, RunspaceId, PSShowComputerName }
        catch { $state.answer = 'unreachable'; $state.answerDetail = Get-NtlText $_ }
        finally { Remove-PSSession -Session $session -ErrorAction SilentlyContinue }
    }
    return $state
}

function Invoke-NtlJob {
    # Fichiers posés dans un dossier temporaire de la machine, script lancé, dossier effacé. Le script a sa limite de temps, plus courte que celle d'ici.
    $vm = Get-NtlMachine -Name $NtlName
    $session = Open-NtlSession -Vm $vm
    if (-not $session) { throw ('Aucune session dans la machine. ' + $script:NtlAnswerDetail) }
    $folder = 'C:\Windows\Temp\NTLike-Essai-' + [guid]::NewGuid().ToString('N')
    try {
        # Une table n'est pas détaillée dans le journal des commandes ; un texte le serait.
        $box = @{ folder = $folder; files = @{}; main = $NtlMain; arguments = $NtlArguments; secrets = @{}; limit = [int]$NtlLimitSeconds }
        foreach ($file in @(Get-ChildItem -LiteralPath $NtlJob -File)) { $box.files[$file.Name] = [System.IO.File]::ReadAllBytes($file.FullName) }
        for ($i = 0; ; $i++) {
            $name = [Environment]::GetEnvironmentVariable('NTL_SECRET_NAME_' + $i)
            if (-not $name) { break }
            $box.secrets['NTL_SECRET_NAME_' + $i] = $name
            $box.secrets['NTL_SECRET_' + $i] = [Environment]::GetEnvironmentVariable('NTL_SECRET_' + $i)
        }
        Invoke-Command -Session $session -ArgumentList $box -ErrorAction Stop -ScriptBlock {
            param($box)
            $null = [System.IO.Directory]::CreateDirectory($box.folder)
            foreach ($name in @($box.files.Keys)) { [System.IO.File]::WriteAllBytes([System.IO.Path]::Combine($box.folder, $name), [byte[]]$box.files[$name]) }
        }
        $box.files = @{}
        foreach ($copy in $NtlCopies) { Copy-Item -LiteralPath $copy -Destination $folder -ToSession $session -Force -ErrorAction Stop }
        $answer = Invoke-Command -Session $session -ArgumentList $box -ErrorAction Stop -ScriptBlock {
            param($box)
            $start = New-Object System.Diagnostics.ProcessStartInfo
            $start.FileName = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
            $start.Arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + [System.IO.Path]::Combine($box.folder, $box.main) + '" ' + $box.arguments
            $start.WorkingDirectory = $box.folder
            $start.UseShellExecute = $false
            $start.CreateNoWindow = $true
            $start.RedirectStandardOutput = $true
            $start.RedirectStandardError = $true
            foreach ($name in @($box.secrets.Keys)) { $start.EnvironmentVariables[$name] = [string]$box.secrets[$name] }
            $process = [System.Diagnostics.Process]::Start($start)
            $errors = $process.StandardError.ReadToEndAsync()
            $text = $process.StandardOutput.ReadToEndAsync()
            if (-not $process.WaitForExit($box.limit * 1000)) {
                # Avec les scripts qu'il a lancés : ils tiennent le dossier.
                $ErrorActionPreference = 'Continue'
                try { $null = & (Join-Path $env:SystemRoot 'System32\taskkill.exe') /PID $process.Id /T /F 2>&1 } catch { $null = $_ }
                if (-not $process.WaitForExit(15000)) { try { $process.Kill() } catch { $null = $_ } }
                return @{ late = $true }
            }
            $process.WaitForExit()
            $output = $text.Result
            $line = @($output -split "`r?`n" | Where-Object { $_.StartsWith('##ntlike result ') }) | Select-Object -Last 1
            @{ late = $false; code = $process.ExitCode; line = [string]$line; error = ([string]$errors.Result).Trim(); tail = (@($output -split "`r?`n" | Where-Object { $_ -and ($_ -notlike '##ntlike*') } | Select-Object -Last 5) -join "`n") }
        }
        if ($answer.late) { throw ('Le script de la machine n''était pas fini après ' + $NtlLimitText + '.') }
        if (-not $answer.line) { throw (('Le script de la machine n''a rien rendu (code {0}). {1} {2}' -f $answer.code, $answer.error, $answer.tail).Trim()) }
        # Résultat déjà prêt : relayé tel quel.
        [Console]::Out.WriteLine([string]$answer.line)
    }
    finally {
        try { Invoke-Command -Session $session -ArgumentList $folder -ErrorAction Stop -ScriptBlock {
                param($folder)
                for ($try = 1; [System.IO.Directory]::Exists($folder); $try++) {
                    try { [System.IO.Directory]::Delete($folder, $true) } catch { if ($try -ge 5) { throw }; [System.Threading.Thread]::Sleep(1000) }
                }
            }
        }
        catch { Write-Host ('Dossier temporaire de la machine non effacé : ' + (Get-NtlText $_)) }
        Remove-PSSession -Session $session -ErrorAction SilentlyContinue
    }
}

# ----- Écran -----------------------------------------------------------------

function Get-NtlPixels {
    # Écran de la machine, deux octets par point.
    param($Vm, [int]$Width, [int]$Height)
    $system = Get-WmiObject -Namespace 'root\virtualization\v2' -Class 'Msvm_ComputerSystem' -Filter ("Name='{0}'" -f ([string]$Vm.Id).ToUpperInvariant())
    $service = Get-WmiObject -Namespace 'root\virtualization\v2' -Class 'Msvm_VirtualSystemManagementService'
    return , ([byte[]]$service.GetVirtualSystemThumbnailImage($system, $Width, $Height).ImageData)
}

function Get-NtlScreen {
    $vm = Get-NtlMachine -Name $NtlName -Optional
    if ((-not $vm) -or ([string]$vm.State -ne 'Running')) { return $null }
    Add-Type -AssemblyName System.Drawing
    $width = 1024; $height = 768
    $data = Get-NtlPixels -Vm $vm -Width $width -Height $height
    if (-not $data) { return $null }
    $bitmap = New-Object System.Drawing.Bitmap $width, $height, ([System.Drawing.Imaging.PixelFormat]::Format16bppRgb565)
    $stream = New-Object System.IO.MemoryStream
    try {
        $bits = $bitmap.LockBits((New-Object System.Drawing.Rectangle 0, 0, $width, $height), [System.Drawing.Imaging.ImageLockMode]::WriteOnly, $bitmap.PixelFormat)
        [System.Runtime.InteropServices.Marshal]::Copy([byte[]]$data, 0, $bits.Scan0, [Math]::Min($data.Length, $bits.Stride * $bits.Height))
        $bitmap.UnlockBits($bits)
        $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
        $parameters = New-Object System.Drawing.Imaging.EncoderParameters 1
        $parameters.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), ([long]60)
        $bitmap.Save($stream, $codec, $parameters)
        return [Convert]::ToBase64String($stream.ToArray())
    }
    finally { $stream.Dispose(); $bitmap.Dispose() }
}

# ----- Demande ---------------------------------------------------------------

switch ($NtlAction) {
    'Status' { Write-NtlResult (Get-NtlStatus) }
    'Enable' { Write-NtlResult @{ restart = [bool](Enable-NtlHyperV) } }
    'Create' { Write-NtlResult @{ notes = @(New-NtlMachine) } }
    'Start' { Write-NtlResult @{ note = [string](Start-NtlMachine) } }
    'Stop' { Stop-NtlMachine -Name $NtlName -Cut $NtlCut; Write-NtlResult @{ done = $true } }
    'State' { Write-NtlResult (Get-NtlState) }
    'Screen' { Write-NtlResult @{ image = (Get-NtlScreen) } }
    'Job' { Invoke-NtlJob }
    'Fingerprint' { Write-NtlResult @{ text = [string](Get-NtlFingerprint) } }
    'Mark' {
        # Machine gardée : le disque des réponses, qui porte des mots de passe, ne reste pas.
        $vm = Get-NtlMachine -Name $NtlName
        Get-VMDvdDrive -VM $vm | Where-Object { [string]$_.Path -eq $NtlAnswerDisc } | Remove-VMDvdDrive -ErrorAction Stop
        if ($NtlAnswerDisc -and [System.IO.File]::Exists($NtlAnswerDisc)) { [System.IO.File]::Delete($NtlAnswerDisc) }
        Set-NtlMark -Vm $vm -Mark $NtlMark
        Write-NtlResult @{ done = $true }
    }
    'Remove' { if ($NtlName) { Remove-NtlMachine -Name $NtlName }; Dismount-NtlDisks -Folder $NtlFolder; Write-NtlResult @{ done = $true } }
    'List' { Write-NtlResult @{ machines = @(Get-NtlMachines) } }
}
