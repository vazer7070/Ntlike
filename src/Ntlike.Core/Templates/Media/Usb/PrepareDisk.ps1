# --- Clé USB : effacement, partitions et formatage (diskpart) ---
# Variables : $NtlId (signature ou identifiant du disque choisi), $NtlProtected (chemins à ne pas effacer), $NtlGpt,
# $NtlTwoPartitions, $NtlFatMb, $NtlUnfinished (étiquette d'une clé inachevée).

function Assert-NtlikeUsbErasable {
    # Dernier contrôle avant l'effacement : ni Windows, ni l'image, ni l'espace de travail.
    param([Parameter(Mandatory = $true)]$Disk)
    if ($Disk.IsSystem -or $Disk.IsBoot) { throw 'Le disque de Windows ne peut pas être effacé.' }
    $paths = @($NtlProtected) + $env:SystemRoot
    foreach ($path in $paths) {
        try {
            # Dossier d'un ISO déjà monté : c'est le fichier ISO qui compte.
            $volume = Get-Volume -FilePath $path -ErrorAction Stop
            if ([string]$volume.DriveType -eq 'CD-ROM') {
                $image = [string]($volume | Get-DiskImage -ErrorAction Stop).ImagePath
                if (-not $image) { continue }
                $path = $image
                $volume = Get-Volume -FilePath $image -ErrorAction Stop
            }
            $partition = $volume | Get-Partition -ErrorAction Stop
        }
        catch { continue }
        if (@($partition | Where-Object { [int]$_.DiskNumber -eq [int]$Disk.Number }).Count -gt 0) { throw "Ce disque contient $path : il ne peut pas être effacé." }
    }
}

function Get-NtlikeUsbId($Disk) {
    if ([string]$Disk.PartitionStyle -eq 'GPT') { return ([string]$Disk.Guid).ToLowerInvariant() }
    if ([string]$Disk.PartitionStyle -eq 'MBR') { return [string]$Disk.Signature }
    return ''
}

function Test-NtlikeUsbSameContent($Disk) {
    # Le disque choisi, un disque vidé depuis, ou la clé que NTLike a déjà formatée avant une reprise.
    $id = Get-NtlikeUsbId $Disk
    if ($id -eq $NtlId -or -not $id) { return $true }
    return [System.IO.File]::Exists($NtlMark) -and [System.IO.File]::ReadAllText($NtlMark) -eq ($NtlPath + '|' + $id)
}

function Get-NtlikeUsbFreeLetters([int]$Count) {
    $used = @([System.IO.DriveInfo]::GetDrives() | ForEach-Object { $_.Name.Substring(0, 1).ToUpperInvariant() })
    $used += @(Get-PSDrive -PSProvider FileSystem -ErrorAction SilentlyContinue | ForEach-Object { $_.Name.ToUpperInvariant() })
    $free = @(69..90 | ForEach-Object { [string][char]$_ } | Where-Object { $used -notcontains $_ })
    if ($free.Count -lt $Count) { throw "Il faut $Count lettre(s) de lecteur libre(s)." }
    return $free[0..($Count - 1)]
}

function Invoke-NtlikeUsbDiskpart([string[]]$Lines) {
    $file = Join-Path (Split-Path -Parent $NtlState) 'diskpart.txt'
    [System.IO.File]::WriteAllLines($file, $Lines, [System.Text.Encoding]::ASCII)
    try { return (Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\diskpart.exe') -Arguments ('/s ' + (ConvertTo-NtlikeArgument $file))) }
    finally { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue }
}

$NtlStateData = Read-NtlikeUsbState
$NtlMark = Join-Path (Split-Path -Parent $NtlState) 'cle.txt'
$NtlKey = Get-NtlikeUsbDisk
if (-not (Test-NtlikeUsbSameContent $NtlKey)) { throw "Le contenu du disque $NtlNumber a changé : actualisez la liste des disques." }
Assert-NtlikeUsbErasable $NtlKey

$NtlCount = 1
if ($NtlTwoPartitions) { $NtlCount = 2 }
$NtlLetters = @(Get-NtlikeUsbFreeLetters $NtlCount)
$NtlLines = @("select disk $NtlNumber", 'attributes disk clear readonly noerr', 'online disk noerr', 'clean')
if ($NtlGpt) { $NtlLines += 'convert gpt' } else { $NtlLines += 'convert mbr noerr' }
if ($NtlTwoPartitions) { $NtlLines += 'create partition primary size={0}' -f $NtlStateData.bootMb }
elseif ($NtlSize -gt [long]$NtlFatMb * 1MB) { $NtlLines += 'create partition primary size={0}' -f $NtlFatMb }
else { $NtlLines += 'create partition primary' }
$NtlLines += 'format quick fs=fat32 label="{0}"' -f $NtlUnfinished
if (-not $NtlGpt) { $NtlLines += 'active' }
$NtlLines += 'assign letter={0}' -f $NtlLetters[0]
if ($NtlTwoPartitions) {
    $NtlLines += @('create partition primary', ('format quick fs=ntfs label="{0}"' -f $NtlUnfinished), ('assign letter={0}' -f $NtlLetters[1]))
}

$NtlCode = Invoke-NtlikeUsbDiskpart $NtlLines
if ($NtlCode -ne 0) {
    # Un volume encore ouvert (Explorateur, antivirus) fait parfois échouer le premier essai.
    Write-Host "diskpart : code $NtlCode, nouvel essai."
    Start-Sleep -Seconds 5
    Assert-NtlikeUsbErasable (Get-NtlikeUsbDisk)
    $NtlCode = Invoke-NtlikeUsbDiskpart $NtlLines
    if ($NtlCode -ne 0) { throw "La clé n'a pas pu être formatée (diskpart, code $NtlCode)." }
}

[System.IO.File]::WriteAllText($NtlMark, $NtlPath + '|' + (Get-NtlikeUsbId (Get-NtlikeUsbDisk)))

for ($NtlTry = 0; $NtlTry -lt 60; $NtlTry++) {
    if (@($NtlLetters | Where-Object { -not [System.IO.Directory]::Exists((Get-NtlikeUsbRoot $_)) }).Count -eq 0) { break }
    Start-Sleep -Milliseconds 500
}
$NtlStateData.boot = $NtlLetters[0]
if ($NtlTwoPartitions) { $NtlStateData.data = $NtlLetters[1] }
Assert-NtlikeUsbLetters $NtlStateData
Write-NtlikeUsbState $NtlStateData
Write-Host ('Clé formatée : {0}' -f (($NtlLetters | ForEach-Object { $_ + ':' }) -join ', '))
