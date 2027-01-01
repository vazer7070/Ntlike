# --- Clé USB : effacement, partitions et formatage (diskpart) ---
# Variables : $NtlId (signature ou identifiant du disque choisi), $NtlProtected (chemins à ne pas effacer), $NtlGpt,
# $NtlTwoPartitions, $NtlFatMb, $NtlUnfinished (étiquette d'une clé inachevée).

function Get-NtlikeUsbFreeLetters([int]$Count) {
    $used = @([System.IO.DriveInfo]::GetDrives() | ForEach-Object { $_.Name.Substring(0, 1).ToUpperInvariant() })
    $used += @(Get-PSDrive -PSProvider FileSystem -ErrorAction SilentlyContinue | ForEach-Object { $_.Name.ToUpperInvariant() })
    $free = @(69..90 | ForEach-Object { [string][char]$_ } | Where-Object { $used -notcontains $_ })
    if ($free.Count -lt $Count) { throw "Il faut $Count lettre(s) de lecteur libre(s)." }
    return $free[0..($Count - 1)]
}

$NtlStateData = Read-NtlikeUsbState
Assert-NtlikeUsbErasable (Get-NtlikeUsbDisk) -Chosen

$NtlCount = 1
if ($NtlTwoPartitions) { $NtlCount = 2 }
$NtlLetters = @(Get-NtlikeUsbFreeLetters $NtlCount)
$NtlLines = @("select disk $NtlNumber", 'attributes disk clear readonly noerr', 'online disk noerr', 'clean')
if ($NtlGpt) { $NtlLines += 'convert gpt' } else { $NtlLines += 'convert mbr noerr' }
if ($NtlStateData.bootMb) { $NtlLines += 'create partition primary size={0}' -f $NtlStateData.bootMb }
elseif ($NtlSize -gt ([long]$NtlFatMb + 64) * 1MB) { $NtlLines += 'create partition primary size={0}' -f $NtlFatMb }
else { $NtlLines += 'create partition primary' }
$NtlLines += 'format quick fs=fat32 label="{0}"' -f $NtlUnfinished
if (-not $NtlGpt) { $NtlLines += 'active' }
$NtlLines += 'assign letter={0}' -f $NtlLetters[0]
if ($NtlTwoPartitions) {
    $NtlLines += @('create partition primary', ('format quick fs=ntfs label="{0}"' -f $NtlUnfinished), ('assign letter={0}' -f $NtlLetters[1]))
}

Clear-NtlikeUsbDisk $NtlLines
Set-NtlikeUsbMark

for ($NtlTry = 0; $NtlTry -lt 60; $NtlTry++) {
    if (@($NtlLetters | Where-Object { -not [System.IO.Directory]::Exists((Get-NtlikeUsbRoot $_)) }).Count -eq 0) { break }
    Start-Sleep -Milliseconds 500
}
$NtlStateData.boot = $NtlLetters[0]
if ($NtlTwoPartitions) { $NtlStateData.data = $NtlLetters[1] }
Assert-NtlikeUsbLetters $NtlStateData
Write-NtlikeUsbState $NtlStateData
Write-Host ('Clé formatée : {0}' -f (($NtlLetters | ForEach-Object { $_ + ':' }) -join ', '))
