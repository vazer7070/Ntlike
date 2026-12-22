# --- Fichiers de démarrage « Windows UEFI CA 2023 » : copie depuis boot.wim (index 1, monté en lecture seule) ---
# Procédure du script Microsoft Make2023BootableMedia.ps1 (KB5053484). Les fichiers d'origine (PCA 2011) d'efisys.bin
# et d'efisys_noprompt.bin sont conservés ; les images El Torito 2023 sont ajoutées sous le nom efisys*_EX.bin et copiées
# en dernier : la création de l'ISO ne les retient que si la mise à jour est complète.
# Variables : $NtlMedia (racine du support), $NtlBootMount (boot.wim monté), $NtlRequired (échec si fichiers absents),
# $NtlLoaderName (chargeur UEFI par défaut d'après l'architecture connue).

function Get-NtlikeEfiLoaderName {
    # Nom du chargeur amovible UEFI d'après l'en-tête PE (champ Machine) de bootmgfw_EX.efi.
    param([Parameter(Mandatory = $true)][string]$Path, [Parameter(Mandatory = $true)][string]$Default)
    try {
        $bytes = [System.IO.File]::ReadAllBytes($Path)
        if ($bytes.Length -lt 64 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) { return $Default }
        $offset = [System.BitConverter]::ToInt32($bytes, 0x3C)
        if ($offset -lt 0 -or $offset + 6 -gt $bytes.Length) { return $Default }
        if ($bytes[$offset] -ne 0x50 -or $bytes[$offset + 1] -ne 0x45) { return $Default }
        switch ([System.BitConverter]::ToUInt16($bytes, $offset + 4)) {
            0x8664 { return 'bootx64.efi' }
            0xAA64 { return 'bootaa64.efi' }
            0x014C { return 'bootia32.efi' }
        }
    }
    catch {
        Write-Warning ("En-tête PE illisible ({0}) : {1}" -f $Path, $_.Exception.Message)
    }
    return $Default
}

$NtlMedia = Get-NtlikeFullPath $NtlMedia
$NtlBootMount = Get-NtlikeFullPath $NtlBootMount
$NtlBootFiles = Join-Path $NtlBootMount 'Windows\Boot'
$NtlEfiEx = Join-Path $NtlBootFiles 'EFI_EX'
$NtlDvdEx = Join-Path $NtlBootFiles 'DVD_EX\EFI\en-US'
$NtlFontsEx = Join-Path $NtlBootFiles 'FONTS_EX'
$NtlLoaderEx = Join-Path $NtlEfiEx 'bootmgfw_EX.efi'

$NtlMissing = @()
if (-not (Test-Path -LiteralPath $NtlLoaderEx -PathType Leaf)) { $NtlMissing += 'Windows\Boot\EFI_EX\bootmgfw_EX.efi' }
if (-not (Test-Path -LiteralPath $NtlFontsEx -PathType Container)) { $NtlMissing += 'Windows\Boot\FONTS_EX' }
$NtlElToritoEx = @(@('efisys_EX.bin', 'efisys_noprompt_EX.bin') | Where-Object { Test-Path -LiteralPath (Join-Path $NtlDvdEx $_) -PathType Leaf })
if ($NtlElToritoEx.Count -eq 0) { $NtlMissing += 'Windows\Boot\DVD_EX\EFI\en-US\efisys_EX.bin' }
if ($NtlMissing.Count -gt 0) {
    if (Test-Path -LiteralPath (Join-Path $NtlBootMount 'Windows') -PathType Container) {
        $NtlMessage = 'boot.wim ne contient pas les fichiers de démarrage « Windows UEFI CA 2023 » ({0}) : ils sont fournis par les mises à jour cumulatives 2024-4B ou ultérieures.' -f ($NtlMissing -join ', ')
    }
    else {
        $NtlMessage = 'boot.wim n''a pas pu être monté dans {0} (voir l''erreur DISM ci-dessus) : ses fichiers de démarrage « Windows UEFI CA 2023 » n''ont pas pu être lus.' -f $NtlBootMount
    }
    if ($NtlRequired) { throw $NtlMessage }
    Write-Warning ($NtlMessage + ' L''ISO utilisera les fichiers de démarrage d''origine (PCA 2011).')
    return
}

$NtlMicrosoftBoot = Join-Path $NtlMedia 'efi\microsoft\boot'
$NtlEfiBoot = Join-Path $NtlMedia 'efi\boot'
[System.IO.Directory]::CreateDirectory($NtlMicrosoftBoot) | Out-Null
[System.IO.Directory]::CreateDirectory($NtlEfiBoot) | Out-Null

# 1. Chargeur UEFI amovible (efi\boot\bootx64.efi, bootaa64.efi…).
$NtlLoaderTarget = Join-Path $NtlEfiBoot (Get-NtlikeEfiLoaderName -Path $NtlLoaderEx -Default $NtlLoaderName)
Copy-Item -LiteralPath $NtlLoaderEx -Destination $NtlLoaderTarget -Force
Write-Host "Chargeur UEFI 2023 : $NtlLoaderTarget"

# 2. bootmgr.efi (copié s'il est fourni, comme le fait Microsoft).
$NtlBootmgrEx = Join-Path $NtlEfiEx 'bootmgr_EX.efi'
if (Test-Path -LiteralPath $NtlBootmgrEx -PathType Leaf) {
    Copy-Item -LiteralPath $NtlBootmgrEx -Destination (Join-Path $NtlMedia 'bootmgr.efi') -Force
}

# 3. Polices de démarrage : *_EX.ttf renommées en *.ttf dans efi\microsoft\boot\fonts.
$NtlFonts = Join-Path $NtlMicrosoftBoot 'fonts'
[System.IO.Directory]::CreateDirectory($NtlFonts) | Out-Null
$NtlFontCount = 0
foreach ($NtlFont in @(Get-ChildItem -LiteralPath $NtlFontsEx -File -Force)) {
    $NtlFontName = $NtlFont.Name -replace '_EX(?=\.ttf$)', ''
    Copy-Item -LiteralPath $NtlFont.FullName -Destination (Join-Path $NtlFonts $NtlFontName) -Force
    $NtlFontCount++
}
Write-Host "Polices de démarrage 2023 copiées : $NtlFontCount"

# 4. boot.stl (liste de révocation du gestionnaire de démarrage), s'il existe.
$NtlStl = Join-Path $NtlBootFiles 'EFI\boot.stl'
if (Test-Path -LiteralPath $NtlStl -PathType Leaf) {
    Copy-Item -LiteralPath $NtlStl -Destination (Join-Path $NtlMicrosoftBoot 'boot.stl') -Force
}

# 5. Images El Torito 2023, en dernier.
foreach ($NtlImageName in $NtlElToritoEx) {
    Copy-Item -LiteralPath (Join-Path $NtlDvdEx $NtlImageName) -Destination (Join-Path $NtlMicrosoftBoot $NtlImageName) -Force
    Write-Host ('Image El Torito 2023 : efi\microsoft\boot\{0}' -f $NtlImageName)
}
