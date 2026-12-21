# --- Extraction de l'ISO source dans le dossier Media de l'espace de travail ---
# Variables : $NtlIsoPath (ISO source), $NtlMedia (destination), $NtlStagingIso (copie locale de repli).

if (-not (Test-Path -LiteralPath $NtlIsoPath -PathType Leaf)) { throw "ISO source introuvable : $NtlIsoPath" }
$NtlIso = Get-NtlikeFullPath $NtlIsoPath
$NtlMedia = Get-NtlikeFullPath $NtlMedia
$NtlStagingIso = Get-NtlikeFullPath $NtlStagingIso
Assert-NtlikeMediaNotMounted -Path $NtlMedia

$NtlMountedImage = $null
$NtlAssignedLetter = $null
try {
    $NtlAttached = $false
    try { $NtlAttached = [bool](Get-DiskImage -ImagePath $NtlIso -ErrorAction Stop).Attached } catch { $NtlAttached = $false }
    $NtlImagePath = $NtlIso
    if ($NtlAttached) {
        # ISO déjà monté (Explorateur…) : il est réutilisé et laissé monté.
        Write-Host "L'ISO est déjà monté : il est réutilisé et restera monté."
    }
    else {
        try {
            Mount-DiskImage -ImagePath $NtlIso -PassThru -ErrorAction Stop | Out-Null
            $NtlMountedImage = $NtlIso
        }
        catch {
            # Chemin réseau, fichier fragmenté (sparse) ou compressé : montage d'une copie locale.
            Write-Warning ("Montage de l'ISO impossible ({0}) : nouvel essai avec une copie locale ({1})." -f $_.Exception.Message, $NtlStagingIso)
            [System.IO.Directory]::CreateDirectory((Split-Path -Parent $NtlStagingIso)) | Out-Null
            Copy-Item -LiteralPath $NtlIso -Destination $NtlStagingIso -Force
            $NtlFsutil = Join-Path $env:SystemRoot 'System32\fsutil.exe'
            if (Test-Path -LiteralPath $NtlFsutil -PathType Leaf) {
                [void](Invoke-NtlikeProcess -FilePath $NtlFsutil -Arguments ('sparse setflag {0} 0' -f (ConvertTo-NtlikeArgument $NtlStagingIso)))
            }
            Mount-DiskImage -ImagePath $NtlStagingIso -PassThru -ErrorAction Stop | Out-Null
            $NtlMountedImage = $NtlStagingIso
            $NtlImagePath = $NtlStagingIso
        }
    }

    # La lettre de lecteur peut apparaître avec retard ; DriveLetter est vide sans lettre (montage automatique désactivé).
    $NtlVolume = $null
    $NtlLetter = ''
    for ($i = 0; $i -lt 30; $i++) {
        $NtlVolume = Get-DiskImage -ImagePath $NtlImagePath | Get-Volume -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($NtlVolume) {
            $NtlLetter = [string]$NtlVolume.DriveLetter
            if ($NtlLetter -match '^[A-Za-z]$') { break }
        }
        Start-Sleep -Milliseconds 500
    }
    if ($NtlLetter -notmatch '^[A-Za-z]$') {
        if (-not $NtlVolume -or -not $NtlVolume.Path) { throw "L'ISO est monté mais son volume est introuvable : $NtlImagePath" }
        $NtlLetter = Get-NtlikeFreeDriveLetter
        $NtlMountvol = Join-Path $env:SystemRoot 'System32\mountvol.exe'
        $NtlCode = Invoke-NtlikeProcess -FilePath $NtlMountvol -Arguments ('{0}: {1}' -f $NtlLetter, $NtlVolume.Path)
        if ($NtlCode -ne 0) { throw ("Impossible d'attribuer la lettre {0}: au volume de l'ISO (mountvol, code {1})." -f $NtlLetter, $NtlCode) }
        $NtlAssignedLetter = $NtlLetter
        Write-Host ("Lettre {0}: attribuée temporairement au volume de l'ISO." -f $NtlLetter)
    }

    $NtlSourceRoot = '{0}:\' -f $NtlLetter
    Write-Host ("ISO monté sur {0} (étiquette : {1})." -f $NtlSourceRoot, $NtlVolume.FileSystemLabel)
    Test-NtlikeMedia -Path $NtlSourceRoot -Quiet
    Copy-NtlikeMediaTree -Source $NtlSourceRoot -Destination $NtlMedia
}
finally {
    if ($NtlAssignedLetter) {
        [void](Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\mountvol.exe') -Arguments ('{0}: /D' -f $NtlAssignedLetter))
    }
    if ($NtlMountedImage) {
        try { Dismount-DiskImage -ImagePath $NtlMountedImage -ErrorAction Stop | Out-Null }
        catch { Write-Warning ("Impossible de démonter l'ISO {0} : {1}" -f $NtlMountedImage, $_.Exception.Message) }
    }
    if (Test-Path -LiteralPath $NtlStagingIso -PathType Leaf) {
        Remove-Item -LiteralPath $NtlStagingIso -Force -ErrorAction SilentlyContinue
    }
}

Clear-NtlikeReadOnly -Path $NtlMedia
Test-NtlikeMedia -Path $NtlMedia
