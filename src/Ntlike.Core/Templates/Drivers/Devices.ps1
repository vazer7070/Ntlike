# Périphériques et disques de cet ordinateur : lecture seule, sans droit d'administrateur. Windows PowerShell 5.1.

function Get-NtlikeCim {
    param([string]$Class, [string]$Namespace = 'root/cimv2')
    try { @(Get-CimInstance -Namespace $Namespace -ClassName $Class -ErrorAction Stop) }
    catch { Write-Verbose ('{0} : {1}' -f $Class, $_.Exception.Message) }
}

# Valeurs d'une clé du registre ; $null si elle manque ou ne se lit pas.
function Get-NtlikeKey {
    param([string]$Path)
    try { Get-ItemProperty -LiteralPath ('Registry::HKEY_LOCAL_MACHINE\{0}' -f $Path) -ErrorAction Stop } catch { $null }
}

# Instances connues de Windows, branchées ou non.
function Get-NtlikeInstance {
    $root = 'HKLM:\SYSTEM\CurrentControlSet\Enum'
    foreach ($bus in @(Get-ChildItem -LiteralPath $root -ErrorAction SilentlyContinue)) {
        if ('SWD', 'STORAGE', 'HTREE', 'SW' -contains $bus.PSChildName) { continue }
        foreach ($device in @(Get-ChildItem -LiteralPath $bus.PSPath -ErrorAction SilentlyContinue)) {
            foreach ($instance in @(Get-ChildItem -LiteralPath $device.PSPath -ErrorAction SilentlyContinue)) {
                '{0}\{1}\{2}' -f $bus.PSChildName, $device.PSChildName, $instance.PSChildName
            }
        }
    }
}

# Texte d'une valeur du registre : « @oem12.inf,%nom%;Carte réseau » donne « Carte réseau ».
function ConvertTo-NtlikeText {
    param($Value)
    $text = ([string]$Value).Trim()
    if ($text.StartsWith('@')) { $text = $text.Substring($text.LastIndexOf(';') + 1).Trim() }
    if ($text) { $text } else { $null }
}

function ConvertTo-NtlikeDate {
    param($Value)
    if ($Value -is [datetime]) { return $Value.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture) }
    $date = [datetime]::MinValue
    $formats = [string[]]@('M-d-yyyy', 'M/d/yyyy')
    if ([datetime]::TryParseExact([string]$Value, $formats, [Globalization.CultureInfo]::InvariantCulture, 'None', [ref]$date)) { return $date.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture) }
}

function Get-NtlikeDevice {
    $live = @{}
    foreach ($entity in @(Get-NtlikeCim -Class 'Win32_PnPEntity')) { if ($entity.PNPDeviceID) { $live[[string]$entity.PNPDeviceID] = $entity } }
    $known = @{}
    foreach ($id in @(Get-NtlikeInstance)) { if ($id) { $known[$id] = $true } }
    foreach ($id in @($live.Keys)) { $known[$id] = $true }

    foreach ($id in @($known.Keys | Sort-Object)) {
        $entity = $live[$id]
        $key = Get-NtlikeKey -Path ('SYSTEM\CurrentControlSet\Enum\{0}' -f $id)
        $hardware = @(@($key.HardwareID) | Where-Object { $_ })
        if ($hardware.Count -eq 0) { $hardware = @(@($entity.HardwareID) | Where-Object { $_ }) }
        $compatible = @(@($key.CompatibleIDs) | Where-Object { $_ })
        if ($compatible.Count -eq 0) { $compatible = @(@($entity.CompatibleID) | Where-Object { $_ }) }
        if (($hardware.Count + $compatible.Count) -eq 0) { continue }

        $guid = [string]$(if ($key.ClassGUID) { $key.ClassGUID } else { $entity.ClassGuid })
        $class = [string]$(if ($entity.PNPClass) { $entity.PNPClass } else { $key.Class })
        if ((-not $class) -and $guid) { $class = [string](Get-NtlikeKey -Path ('SYSTEM\CurrentControlSet\Control\Class\{0}' -f $guid)).Class }
        $driver = if ($key.Driver) { Get-NtlikeKey -Path ('SYSTEM\CurrentControlSet\Control\Class\{0}' -f $key.Driver) }
        $problem = if ($entity) { [int]$entity.ConfigManagerErrorCode } else { 45 }

        $name = ConvertTo-NtlikeText -Value $entity.Name
        if (-not $name) { $name = ConvertTo-NtlikeText -Value $key.FriendlyName }
        if (-not $name) { $name = ConvertTo-NtlikeText -Value $key.DeviceDesc }
        [pscustomobject][ordered]@{
            name           = [string]$name
            class          = $(if ($class) { $class } else { $null })
            classGuid      = $(if ($guid) { $guid } else { $null })
            manufacturer   = $(if ($entity.Manufacturer) { [string]$entity.Manufacturer } else { ConvertTo-NtlikeText -Value $key.Mfg })
            instanceId     = $id
            status         = $(if ($entity.Status) { [string]$entity.Status } else { $null })
            problem        = $problem
            isPresent      = ($problem -ne 45)
            hardwareIds    = [string[]]$hardware
            compatibleIds  = [string[]]$compatible
            driverInf      = $(if ($driver.InfPath) { [string]$driver.InfPath } else { $null })
            driverProvider = ConvertTo-NtlikeText -Value $driver.ProviderName
            driverVersion  = $(if ($driver.DriverVersion) { [string]$driver.DriverVersion } else { $null })
            driverDate     = ConvertTo-NtlikeDate -Value $driver.DriverDate
        }
    }
}

# Périphériques branchés sans pilote (code 28) : nom et identifiants, du plus précis au plus général.
function Get-NtlikeMissingDriver {
    foreach ($entity in @(Get-NtlikeCim -Class 'Win32_PnPEntity')) {
        if ([int]$entity.ConfigManagerErrorCode -ne 28) { continue }
        $hardware = @(@($entity.HardwareID) | Where-Object { $_ })
        $compatible = @(@($entity.CompatibleID) | Where-Object { $_ })
        $all = @($hardware) + @($compatible) + @([string]$entity.PNPDeviceID)
        [pscustomobject][ordered]@{
            Name          = $(if ($entity.Name) { [string]$entity.Name } else { [string]$all[0] })
            Id            = [string]$(if (@($hardware | Where-Object { $_ -notlike '*&REV_*' }).Count) { @($hardware | Where-Object { $_ -notlike '*&REV_*' })[0] } else { $all[0] })
            HardwareIds   = [string[]]$hardware
            CompatibleIds = [string[]]$compatible
        }
    }
}

function Get-NtlikeDisk {
    $buses = @{ 1 = 'SCSI'; 2 = 'ATAPI'; 3 = 'ATA'; 4 = '1394'; 5 = 'SSA'; 6 = 'Fibre'; 7 = 'USB'; 8 = 'RAID'; 9 = 'iSCSI'; 10 = 'SAS'; 11 = 'SATA'; 12 = 'SD'; 13 = 'eMMC'; 14 = 'virtuel'; 15 = 'VHD'; 16 = 'espace de stockage'; 17 = 'NVMe'; 18 = 'SCM'; 19 = 'UFS' }
    $disks = @{}
    foreach ($item in @(Get-NtlikeCim -Class 'Win32_DiskDrive')) {
        $bus = [string]$item.InterfaceType
        $pnp = [string]$item.PNPDeviceID
        $kind = 'unknown'
        if ($pnp -like 'USB*') { $bus = 'USB' }
        if ($pnp -like 'SD\*') { $bus = 'SD' }
        if ($pnp -like '*VEN_NVME*') { $bus = 'NVMe'; $kind = 'ssd' }
        $disks[[int]$item.Index] = [ordered]@{
            number = [int]$item.Index; model = ([string]$item.Model).Trim(); sizeBytes = $(if ($null -ne $item.Size) { [long]$item.Size } else { [long]0 }); bus = $bus
            serialNumbers = @(([string]$item.SerialNumber).Trim().TrimEnd('.')); media = $kind
            isRemovable = (('USB', '1394' -contains $bus) -or ([string]$item.MediaType -like 'External*') -or ([string]$item.MediaType -like 'Removable*'))
            partitionCount = [int]$item.Partitions
        }
    }
    foreach ($item in @(Get-NtlikeCim -Class 'MSFT_Disk' -Namespace 'root/Microsoft/Windows/Storage')) {
        $number = [int]$item.Number
        if (-not $disks.ContainsKey($number)) { $disks[$number] = [ordered]@{ number = $number; model = ([string]$item.FriendlyName).Trim(); sizeBytes = [long]$item.Size; bus = ''; serialNumbers = @(); media = 'unknown'; isRemovable = $false; partitionCount = 0 } }
        $disk = $disks[$number]
        $disk.serialNumbers += ([string]$item.SerialNumber).Trim().TrimEnd('.')
        if ([int]$item.NumberOfPartitions -gt $disk.partitionCount) { $disk.partitionCount = [int]$item.NumberOfPartitions }
        $bus = $buses[[int]$item.BusType]
        if ($bus) {
            $disk.bus = $bus
            $disk.isRemovable = ('USB', '1394', 'SD', 'VHD' -contains $bus)
            if ($bus -eq 'NVMe') { $disk.media = 'ssd' }
        }
    }
    foreach ($item in @(Get-NtlikeCim -Class 'MSFT_PhysicalDisk' -Namespace 'root/Microsoft/Windows/Storage')) {
        if (([string]$item.DeviceId -notmatch '^\d+$') -or (-not $disks.ContainsKey([int]$item.DeviceId))) { continue }
        $disk = $disks[[int]$item.DeviceId]
        if ([int]$item.MediaType -eq 3) { $disk.media = 'hardDisk' }
        if ([int]$item.MediaType -eq 4) { $disk.media = 'ssd' }
        $disk.serialNumbers += ([string]$item.SerialNumber).Trim().TrimEnd('.')
        $disk.serialNumbers += ([string]$item.AdapterSerialNumber).Trim().TrimEnd('.')
    }
    foreach ($number in @($disks.Keys | Sort-Object)) {
        $disk = $disks[$number]
        $disk.serialNumbers = [string[]]@($disk.serialNumbers | Where-Object { $_ } | Select-Object -Unique)
        [pscustomobject]$disk
    }
}
