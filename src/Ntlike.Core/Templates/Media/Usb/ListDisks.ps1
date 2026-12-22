# --- Disques de l'ordinateur, avec leurs volumes : une ligne NTLIKE-DISKS suivie du JSON (UTF-8) en base64 ---
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$WarningPreference = 'SilentlyContinue'

function Get-NtlikeDiskId($Disk) {
    # Signature MBR ou identifiant GPT ; vide pour un disque vierge.
    if ([string]$Disk.PartitionStyle -eq 'GPT') { return ([string]$Disk.Guid).ToLowerInvariant() }
    if ([string]$Disk.PartitionStyle -eq 'MBR') { return [string]$Disk.Signature }
    return ''
}

$disks = @()
foreach ($disk in @(Get-Disk)) {
    # Lecteur de cartes sans carte.
    if ([long]$disk.Size -le 0) { continue }
    $partitions = @()
    $dynamic = $false
    foreach ($partition in @(Get-Partition -DiskNumber $disk.Number -ErrorAction SilentlyContinue)) {
        if ('{5808c8aa-7e8f-42e0-85d2-e1e90434cfb3}', '{af9b60a0-1431-4f62-bc68-3311714a69ad}' -contains [string]$partition.GptType -or [string]$partition.MbrType -eq '66') { $dynamic = $true }
        $paths = @(@($partition.AccessPaths) | Where-Object { $_ -and -not ([string]$_).StartsWith('\\?\') } | ForEach-Object { [string]$_ })
        $letter = [string]$partition.DriveLetter
        if ($letter -notmatch '^[A-Za-z]$') { $letter = '' }
        $entry = @{ number = [int]$partition.PartitionNumber; letter = $letter; size = [long]$partition.Size; paths = $paths; label = ''; fileSystem = ''; free = $null; content = '' }
        $volume = $partition | Get-Volume -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($volume) {
            $entry.label = [string]$volume.FileSystemLabel
            $entry.fileSystem = [string]$volume.FileSystem
            if ($entry.fileSystem) { $entry.free = [long]$volume.SizeRemaining }
        }
        if ($letter -and $entry.fileSystem) {
            if ([System.IO.File]::Exists($letter + ':\Windows\System32\ntoskrnl.exe')) { $entry.content = 'windows' }
            elseif ([System.IO.File]::Exists($letter + ':\sources\boot.wim')) { $entry.content = 'setup' }
        }
        $partitions += , $entry
    }
    $disks += , @{
        number = [int]$disk.Number; model = [string]$disk.FriendlyName; serial = [string]$disk.SerialNumber; size = [long]$disk.Size
        bus = [string]$disk.BusType; path = [string]$disk.Path; id = (Get-NtlikeDiskId $disk)
        system = ([bool]$disk.IsSystem -or [bool]$disk.IsBoot); dynamic = $dynamic; offline = [bool]$disk.IsOffline; readOnly = [bool]$disk.IsReadOnly
        partitions = $partitions
    }
}
$json = ConvertTo-Json -InputObject @{ disks = $disks } -Depth 6 -Compress
[Console]::Out.WriteLine('NTLIKE-DISKS:' + [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($json)))
