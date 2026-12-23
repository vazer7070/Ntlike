# Fichiers et dossiers : motifs relatifs à la racine de l'image, jokers à tous les niveaux, sans traverser de lien.

function Find-NtlPath {
    param([string]$Folder, [string[]]$Segments)
    if (-not (Test-Path -LiteralPath $Folder -PathType Container)) {
        return
    }
    $like = ConvertTo-NtlLikePattern -Pattern $Segments[0]
    foreach ($item in @(Get-ChildItem -LiteralPath $Folder -Force -ErrorAction SilentlyContinue)) {
        if ($item.Name -notlike $like) {
            continue
        }
        if ($Segments.Count -eq 1) {
            $item.FullName
        }
        elseif ($item.PSIsContainer -and -not (Test-NtlLink $item)) {
            Find-NtlPath -Folder $item.FullName -Segments $Segments[1..($Segments.Count - 1)]
        }
    }
}

function Get-NtlRelative {
    param([string]$Path)
    return $Path.Substring($mount.Length).TrimStart('\', '/')
}

# Retire un élément ; un dossier qui contient un élément conservé est vidé du reste.
function Remove-NtlPath {
    param([string]$Path, [string[]]$Kept)
    foreach ($keep in $Kept) {
        if ($Path -eq $keep -or $Path.StartsWith($keep + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
            return
        }
    }
    $prefix = $Path + [System.IO.Path]::DirectorySeparatorChar
    $inside = @($Kept | Where-Object { $_.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase) })
    if ($inside.Count -gt 0) {
        foreach ($child in @(Get-ChildItem -LiteralPath $Path -Force)) {
            Remove-NtlPath -Path $child.FullName -Kept $inside
        }
        return
    }
    Invoke-NtlRemoval -NtlLabel (Get-NtlRelative $Path) -NtlAction { [void](Remove-NtlItem -Path $Path) }
}

$mount = (Get-Item -LiteralPath $mount).FullName.TrimEnd('\', '/')
$set = New-NtlPatternSet -Patterns $patterns
$kept = @($set['Keep'] | ForEach-Object { Find-NtlPath -Folder $mount -Segments ($_ -split '\\') })
# Tout est cherché avant d'être retiré : un motif peut désigner ce qu'un autre emporte.
$found = @(foreach ($pattern in $set['Remove']) {
    foreach ($path in @(Find-NtlPath -Folder $mount -Segments ($pattern -split '\\'))) {
        $set['Used'][$pattern] = $true
        $path
    }
})
foreach ($path in $found) {
    if (Test-Path -LiteralPath $path) {
        Remove-NtlPath -Path $path -Kept $kept
    }
}
Write-NtlSummary -Set $set
