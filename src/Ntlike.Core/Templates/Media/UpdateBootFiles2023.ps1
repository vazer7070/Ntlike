# --- Fichiers de démarrage UEFI du support : copie depuis boot.wim (index 1, monté en lecture seule) ---
# 2023 : procédure du script Microsoft Make2023BootableMedia.ps1 (KB5053484). Les images El Torito 2023 sont ajoutées sous le
# nom efisys*_EX.bin et copiées en dernier : la création de l'ISO ne les retient que si la mise à jour est complète.
# 2011 : bootmgfw.efi et bootmgr.efi de boot.wim remplacent ceux du support, comme dans « Update Windows installation media with
# Dynamic Update » : le support démarre avec le gestionnaire que les mises à jour ont apporté, même s'il était signé 2023.
# Variables : $NtlMedia (racine du support), $NtlBootMount (boot.wim monté), $NtlChoice (Auto, Pca2011, UefiCa2023, Both),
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

function Copy-NtlikeBootFile {
    # Copie un fichier de démarrage et l'inscrit au rapport ; rien si la source est absente ou identique.
    param([Parameter(Mandatory = $true)][string]$Source, [Parameter(Mandatory = $true)][string]$Name)
    if (-not (Test-Path -LiteralPath $Source -PathType Leaf)) { return $false }
    $target = Join-Path $NtlMedia $Name
    if ((Test-Path -LiteralPath $target -PathType Leaf) -and (Get-FileHash -LiteralPath $Source).Hash -eq (Get-FileHash -LiteralPath $target).Hash) { return $true }
    [System.IO.Directory]::CreateDirectory((Split-Path -Parent $target)) | Out-Null
    Copy-Item -LiteralPath $Source -Destination $target -Force
    $origin = $Source.Substring($NtlBootMount.Length).TrimStart('\', '/')
    $entry = [ordered]@{ section = 'secureBoot'; status = 'changed'; name = $Name; detail = "remplacé par $origin de boot.wim"; image = 'Support' }
    Write-Host ('##ntlike report ' + ($entry | ConvertTo-Json -Compress))
    return $true
}

$NtlMedia = Get-NtlikeFullPath $NtlMedia
$NtlBootMount = Get-NtlikeFullPath $NtlBootMount
$NtlBootFiles = Join-Path $NtlBootMount 'Windows\Boot'
$NtlEfi = Join-Path $NtlBootFiles 'EFI'
$NtlEfiEx = Join-Path $NtlBootFiles 'EFI_EX'
$NtlDvdEx = Join-Path $NtlBootFiles 'DVD_EX\EFI\en-US'
$NtlFontsEx = Join-Path $NtlBootFiles 'FONTS_EX'
$NtlLoader2011 = Join-Path $NtlEfi 'bootmgfw.efi'
$NtlLoaderEx = Join-Path $NtlEfiEx 'bootmgfw_EX.efi'

$NtlUse2023 = $NtlChoice -ne 'Pca2011'
if ($NtlUse2023) {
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
        if ($NtlChoice -eq 'UefiCa2023') { throw $NtlMessage }
        Write-Warning ($NtlMessage + ' L''ISO utilisera les fichiers de démarrage d''origine (PCA 2011).')
        $NtlUse2023 = $false
    }
}

if (-not $NtlUse2023) {
    $NtlName = Get-NtlikeEfiLoaderName -Path $NtlLoader2011 -Default $NtlLoaderName
    if (Copy-NtlikeBootFile -Source $NtlLoader2011 -Name "efi\boot\$NtlName") {
        [void](Copy-NtlikeBootFile -Source (Join-Path $NtlEfi 'bootmgr.efi') -Name 'bootmgr.efi')
        foreach ($NtlFont in @(Get-ChildItem -LiteralPath (Join-Path $NtlBootFiles 'Fonts') -Filter '*.ttf' -File -Force -ErrorAction SilentlyContinue)) {
            $NtlTarget = Join-Path $NtlMedia "efi\microsoft\boot\fonts\$($NtlFont.Name)"
            if (Test-Path -LiteralPath $NtlTarget -PathType Leaf) { Copy-Item -LiteralPath $NtlFont.FullName -Destination $NtlTarget -Force }
        }
        foreach ($NtlImageName in @('efisys.bin', 'efisys_noprompt.bin')) {
            [void](Copy-NtlikeBootFile -Source (Join-Path $NtlBootFiles "DVD\EFI\en-US\$NtlImageName") -Name "efi\microsoft\boot\$NtlImageName")
        }
        # Une image 2023 laissée là ferait démarrer l'ISO avec elle, ou resterait dans le support.
        $NtlImages = Join-Path $NtlMedia 'efi\microsoft\boot'
        if (@('efisys.bin', 'efisys_noprompt.bin') | Where-Object { Test-Path -LiteralPath (Join-Path $NtlImages $_) -PathType Leaf }) {
            foreach ($NtlImageName in @('efisys_EX.bin', 'efisys_noprompt_EX.bin')) {
                $NtlTarget = Join-Path $NtlImages $NtlImageName
                if (Test-Path -LiteralPath $NtlTarget -PathType Leaf) { Remove-Item -LiteralPath $NtlTarget -Force }
            }
        }
    }
    elseif ($NtlChoice -eq 'Pca2011') {
        Write-Warning 'boot.wim n''a pas pu être lu : le support garde son chargeur UEFI.'
    }
    return
}

# 1. Chargeur UEFI amovible (efi\boot\bootx64.efi, bootaa64.efi…) ; l'autre à côté, pour une clé.
$NtlName = Get-NtlikeEfiLoaderName -Path $NtlLoaderEx -Default $NtlLoaderName
if ($NtlChoice -eq 'Both') {
    if (-not (Copy-NtlikeBootFile -Source $NtlLoader2011 -Name "efi\boot2011\$NtlName")) {
        Write-Warning 'boot.wim n''a pas de chargeur 2011 : le support n''a que celui de 2023.'
    }
}
[void](Copy-NtlikeBootFile -Source $NtlLoaderEx -Name "efi\boot\$NtlName")
Write-Host "Chargeur UEFI 2023 : efi\boot\$NtlName"

# 2. bootmgr.efi (copié s'il est fourni, comme le fait Microsoft).
[void](Copy-NtlikeBootFile -Source (Join-Path $NtlEfiEx 'bootmgr_EX.efi') -Name 'bootmgr.efi')

# 3. Polices de démarrage : *_EX.ttf renommées en *.ttf dans efi\microsoft\boot\fonts.
$NtlMicrosoftBoot = Join-Path $NtlMedia 'efi\microsoft\boot'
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
$NtlStl = Join-Path $NtlEfi 'boot.stl'
if (Test-Path -LiteralPath $NtlStl -PathType Leaf) {
    Copy-Item -LiteralPath $NtlStl -Destination (Join-Path $NtlMicrosoftBoot 'boot.stl') -Force
}

# 5. Images El Torito 2023, en dernier.
foreach ($NtlImageName in $NtlElToritoEx) {
    [void](Copy-NtlikeBootFile -Source (Join-Path $NtlDvdEx $NtlImageName) -Name "efi\microsoft\boot\$NtlImageName")
}
