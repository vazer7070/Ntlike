# Attache un disque virtuel et cherche son Windows ; ou le détache. $NtlDisk, $NtlAttach.
$NtlDisk = [System.IO.Path]::GetFullPath($NtlDisk)
if (-not $NtlAttach) {
    # Une lettre donnée par NTLike disparaît avec le disque.
    if ((Get-DiskImage -ImagePath $NtlDisk).Attached) { $null = Dismount-DiskImage -ImagePath $NtlDisk }
    Write-NtlResult @{ attached = $false }
    return
}
if (-not (Test-Path -LiteralPath $NtlDisk -PathType Leaf)) { throw ('Disque introuvable : ' + $NtlDisk) }
$here = $false
if (-not (Get-DiskImage -ImagePath $NtlDisk).Attached) {
    $null = Mount-DiskImage -ImagePath $NtlDisk -Access ReadWrite -NoDriveLetter
    $here = $true
}
try {
    $number = $null
    for ($try = 0; $try -lt 40 -and $null -eq $number; $try++) {
        $number = (Get-DiskImage -ImagePath $NtlDisk).Number
        if ($null -eq $number) { Start-Sleep -Milliseconds 250 }
    }
    $disk = Get-Disk -Number $number
    if ($disk.IsOffline) { Set-Disk -Number $number -IsOffline $false }
    if ((Get-Disk -Number $number).IsReadOnly) { Set-Disk -Number $number -IsReadOnly $false }
    $root = $null
    foreach ($partition in @(Get-Partition -DiskNumber $number | Sort-Object -Property Size -Descending)) {
        $volume = $partition | Get-Volume -ErrorAction SilentlyContinue
        if (-not $volume -or [string]$volume.FileSystem -notin @('NTFS', 'ReFS')) { continue }
        # Chemin \\?\Volume{...}\ : lisible sans lettre.
        if (-not [System.IO.File]::Exists([string]$volume.Path + 'Windows\System32\config\SOFTWARE')) { continue }
        if (-not [string]$partition.DriveLetter -or [int][char]$partition.DriveLetter -eq 0) {
            $null = $partition | Add-PartitionAccessPath -AssignDriveLetter
            $partition = Get-Partition -DiskNumber $number -PartitionNumber $partition.PartitionNumber
        }
        $root = [string]$partition.DriveLetter + ':\'
        break
    }
    if (-not $root) { throw 'Pas de Windows sur ce disque.' }
    Write-NtlResult @{ root = $root; attached = $here }
}
catch {
    if ($here) { $null = Dismount-DiskImage -ImagePath $NtlDisk }
    throw
}
