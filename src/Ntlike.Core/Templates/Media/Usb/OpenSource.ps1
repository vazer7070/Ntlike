# --- Clé USB : lecture de l'image et contrôle de la place, avant d'effacer quoi que ce soit ---
# Variables : $NtlSource (ISO ou dossier), $NtlIsIso, $NtlStaging (copie locale d'un ISO qui ne se monte pas),
# $NtlTwoPartitions, $NtlPersistent (garder de la place pour les changements), $NtlLinux, $NtlFatMb (plus grande partition FAT32).

[void](Get-NtlikeUsbDisk)
Close-NtlikeUsbSource
$NtlStateData = [pscustomobject]@{ source = $NtlSource; image = ''; staging = ''; letter = ''; bootMb = 0; boot = ''; data = '' }

if ($NtlIsIso) {
    if (-not [System.IO.File]::Exists($NtlSource)) { throw "ISO introuvable : $NtlSource" }
    $NtlImage = $NtlSource
    $NtlAttached = $false
    try { $NtlAttached = [bool](Get-DiskImage -ImagePath $NtlImage -ErrorAction Stop).Attached } catch { $NtlAttached = $false }
    if (-not $NtlAttached) {
        # L'état est écrit avant le montage : une interruption laisse de quoi démonter.
        $NtlStateData.image = $NtlImage
        Write-NtlikeUsbState $NtlStateData
        try { Mount-DiskImage -ImagePath $NtlImage -Access ReadOnly -ErrorAction Stop | Out-Null }
        catch {
            # Partage réseau, fichier fragmenté (sparse) ou compressé : copie locale.
            Write-Host ('Montage impossible ({0}) : copie locale de l''ISO.' -f $_.Exception.Message)
            $NtlStateData.image = ''
            $NtlStateData.staging = $NtlStaging
            Write-NtlikeUsbState $NtlStateData
            [System.IO.Directory]::CreateDirectory((Split-Path -Parent $NtlStaging)) | Out-Null
            Copy-Item -LiteralPath $NtlImage -Destination $NtlStaging -Force
            [void](Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\fsutil.exe') -Arguments ('sparse setflag {0} 0' -f (ConvertTo-NtlikeArgument $NtlStaging)))
            Mount-DiskImage -ImagePath $NtlStaging -Access ReadOnly -ErrorAction Stop | Out-Null
            $NtlImage = $NtlStaging
        }
    }

    # La lettre peut apparaître avec retard, ou jamais si le montage automatique est désactivé.
    $NtlVolume = $null
    $NtlLetter = ''
    for ($NtlTry = 0; $NtlTry -lt 30; $NtlTry++) {
        $NtlVolume = Get-DiskImage -ImagePath $NtlImage | Get-Volume -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($NtlVolume) { $NtlLetter = [string]$NtlVolume.DriveLetter }
        if ($NtlLetter -match '^[A-Za-z]$') { break }
        Start-Sleep -Milliseconds 500
    }
    if ($NtlLetter -notmatch '^[A-Za-z]$') {
        if (-not $NtlVolume -or -not $NtlVolume.Path) { throw "L'ISO est monté mais son contenu est introuvable : $NtlImage" }
        $NtlLetter = Get-NtlikeFreeDriveLetter
        $NtlStateData.letter = $NtlLetter
        Write-NtlikeUsbState $NtlStateData
        $NtlCode = Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\mountvol.exe') -Arguments ('{0}: {1}' -f $NtlLetter, $NtlVolume.Path)
        if ($NtlCode -ne 0) { throw "Aucune lettre n'a pu être donnée à l'ISO (mountvol, code $NtlCode)." }
    }
    $NtlStateData.source = Get-NtlikeUsbRoot $NtlLetter
}
elseif (-not [System.IO.Directory]::Exists($NtlSource)) { throw "Dossier introuvable : $NtlSource" }

$NtlFiles = @(Get-NtlikeUsbFiles $NtlStateData.source)
if ($NtlFiles.Count -eq 0) { throw "Aucun fichier à copier : $NtlSource" }
$NtlBootFiles = $NtlFiles
if ($NtlTwoPartitions) { $NtlBootFiles = @($NtlFiles | Where-Object { Test-NtlikeUsbBootFile $_.Relative }) }
foreach ($NtlFile in $NtlBootFiles) {
    if ($NtlFile.Length -gt 4294967295 -and ($NtlTwoPartitions -or -not (Test-NtlikeUsbSplit $NtlFile))) {
        if ($NtlTwoPartitions) { throw ('{0} dépasse 4 Go : FAT32 ne peut pas le contenir.' -f $NtlFile.Relative) }
        if ($NtlLinux) { throw ('{0} dépasse 4 Go : choisissez la copie brute.' -f $NtlFile.Relative) }
        throw ('{0} dépasse 4 Go : choisissez les partitions FAT32 et NTFS.' -f $NtlFile.Relative)
    }
}

$NtlNeeded = Measure-NtlikeUsbFiles $NtlBootFiles
$NtlRoom = [math]::Min([long]$NtlFatMb * 1MB, $NtlSize - 16MB)
if ($NtlTwoPartitions) {
    $NtlStateData.bootMb = [int][math]::Max(2048, [math]::Ceiling($NtlNeeded / 1MB) + 256)
    if ($NtlStateData.bootMb -gt $NtlFatMb) { throw ('Les fichiers de démarrage occupent {0} : trop pour FAT32.' -f (Format-NtlikeUsbSize $NtlNeeded)) }
    $NtlNeeded = (Measure-NtlikeUsbFiles $NtlFiles) + [long]$NtlStateData.bootMb * 1MB
    $NtlRoom = $NtlSize - 64MB
}
if ($NtlNeeded -gt $NtlRoom) { throw ('Pas assez de place : {0} nécessaires, {1} utilisables.' -f (Format-NtlikeUsbSize $NtlNeeded), (Format-NtlikeUsbSize $NtlRoom)) }
if ($NtlPersistent) {
    # casper crée sa partition dans la place libre, de 100 Mo au moins, au premier démarrage.
    $NtlStateData.bootMb = [int]([math]::Ceiling($NtlNeeded / 1MB) + 256)
    if ([long]$NtlStateData.bootMb * 1MB -gt $NtlRoom -or ($NtlSize - [long]$NtlStateData.bootMb * 1MB) -lt 128MB) {
        $NtlStateData.bootMb = 0
        Write-NtlikeUsbWarning 'Pas de place sur la clé pour garder les changements.'
    }
}
Write-NtlikeUsbState $NtlStateData
Write-Host ('{0} fichiers, {1}.' -f $NtlFiles.Count, (Format-NtlikeUsbSize ([long]($NtlFiles | Measure-Object -Property Length -Sum).Sum)))
