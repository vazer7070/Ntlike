# --- Clé USB : menu de démarrage d'un système Linux ---
# Variables : $NtlImageLabel (étiquette de l'image, vide si elle est inconnue), $NtlLabel (celle de la clé), $NtlPersistent (la session live garde ses changements).

function Add-NtlikeUsbPersistence([string]$Text) {
    # Les lignes du noyau de casper reçoivent « persistent », avant « --- » : ce qui le suit va au système installé.
    $lines = foreach ($line in $Text.Split("`n")) {
        if ($line -match '^\s*(linux\w*|append|kernel)\s' -and $line -match '/casper/' -and $line -notmatch '\spersistent(\s|$)') {
            if ($line -match '\s---(\s|$)') { $line = $line -replace '\s+---(?=\s|$)', ' persistent ---' } else { $line = ($line.TrimEnd() + ' persistent') }
        }
        $line
    }
    return ($lines -join "`n")
}

$NtlStateData = Read-NtlikeUsbState
Assert-NtlikeUsbLetters $NtlStateData
$NtlRoot = Get-NtlikeUsbRoot $NtlStateData.boot
$NtlUtf8 = New-Object System.Text.UTF8Encoding($false)
$NtlChanged = @()
foreach ($NtlFolder in 'boot', 'EFI', 'isolinux', 'syslinux', 'loader') {
    $NtlPath = Join-Path $NtlRoot $NtlFolder
    if (-not [System.IO.Directory]::Exists($NtlPath)) { continue }
    foreach ($NtlFile in @(Get-ChildItem -LiteralPath $NtlPath -Recurse -Force -File | Where-Object { '.cfg', '.conf' -contains $_.Extension -and $_.Length -lt 1MB })) {
        $NtlText = [System.IO.File]::ReadAllText($NtlFile.FullName)
        $NtlNew = $NtlText
        if ($NtlImageLabel) {
            # Dans une ligne du noyau, une espace de l'étiquette est écrite \x20.
            $NtlNew = $NtlNew.Replace($NtlImageLabel, $NtlLabel).Replace($NtlImageLabel.Replace(' ', '\x20'), $NtlLabel.Replace(' ', '\x20'))
        }
        if ($NtlPersistent) { $NtlNew = Add-NtlikeUsbPersistence $NtlNew }
        if ($NtlNew -ceq $NtlText) { continue }
        $NtlFile.IsReadOnly = $false
        [System.IO.File]::WriteAllText($NtlFile.FullName, $NtlNew, $NtlUtf8)
        $NtlChanged += $NtlFile.FullName
    }
}

# La somme de ces fichiers change aussi dans la liste que le support contrôle au démarrage.
$NtlSums = Join-Path $NtlRoot 'md5sum.txt'
if ($NtlChanged.Count -gt 0 -and [System.IO.File]::Exists($NtlSums)) {
    $NtlText = [System.IO.File]::ReadAllText($NtlSums)
    foreach ($NtlFile in $NtlChanged) {
        $NtlName = './' + $NtlFile.Substring($NtlRoot.TrimEnd([char[]]@('\', '/')).Length + 1).Replace('\', '/')
        $NtlSum = (Get-FileHash -LiteralPath $NtlFile -Algorithm MD5).Hash.ToLowerInvariant()
        $NtlText = [regex]::Replace($NtlText, ('(?im)^[0-9a-f]{{32}}(?=\s+{0}\r?$)' -f [regex]::Escape($NtlName)), $NtlSum)
    }
    (Get-Item -LiteralPath $NtlSums).IsReadOnly = $false
    [System.IO.File]::WriteAllText($NtlSums, $NtlText, $NtlUtf8)
}
if ($NtlPersistent -and -not (@($NtlChanged | Where-Object { [System.IO.File]::ReadAllText($_) -match '\spersistent' }).Count)) {
    Write-NtlikeUsbWarning 'Menu de démarrage non reconnu : les changements ne seront pas gardés.'
}
Write-Host ('{0} fichier(s) adapté(s).' -f $NtlChanged.Count)
