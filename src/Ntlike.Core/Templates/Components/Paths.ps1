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

# Sans séparateur final, sauf à la racine d'un disque : « C: » seul est le dossier courant de ce disque.
$mount = (Get-Item -LiteralPath $mount).FullName
if ($mount -ne [System.IO.Path]::GetPathRoot($mount)) {
    $mount = $mount.TrimEnd('\', '/')
}
$set = New-NtlPatternSet -Patterns $patterns -Protected $protected
$kept = @($set['Keep'] | ForEach-Object { Find-NtlPath -Folder $mount -Segments ($_ -split '\\') })
# Tout est cherché avant d'être retiré : un motif peut désigner ce qu'un autre emporte.
$found = @(foreach ($pattern in $set['Remove']) {
    foreach ($path in @(Find-NtlPath -Folder $mount -Segments ($pattern -split '\\'))) {
        $set['Used'][$pattern] = $true
        $path
    }
})
$guarded = @(foreach ($entry in $set['Protected']) {
    foreach ($path in @(Find-NtlPath -Folder $mount -Segments ($entry['Pattern'] -split '\\'))) {
        @{ Purpose = $entry['Purpose']; Path = $path }
    }
})

# Fichiers des services protégés et de ceux dont ils dépendent : seule l'image les nomme.
if ($services.Count -gt 0) {
    $roots = @(Get-NtlServiceRoots -System $system)
    $serviceSet = New-NtlPatternSet -Protected $services
    $needed = Get-NtlNeededServices -Roots $roots -Protected $serviceSet['Protected']
    $seen = @{}
    foreach ($name in $needed.Keys) {
        foreach ($relative in @($roots | ForEach-Object { Get-NtlServiceFiles -Root $_ -Name $name } | Sort-Object -Unique)) {
            $path = Join-Path $mount $relative
            foreach ($purpose in $needed[$name]) {
                if (-not $seen.ContainsKey($purpose + '|' + $path) -and (Test-Path -LiteralPath $path)) {
                    $seen[$purpose + '|' + $path] = $true
                    $kept += $path
                    $guarded += @{ Purpose = $purpose; Path = $path }
                }
            }
        }
    }
}

foreach ($path in $found) {
    foreach ($entry in $guarded) {
        $separator = [System.IO.Path]::DirectorySeparatorChar
        if (($path + $separator).StartsWith($entry['Path'] + $separator, [System.StringComparison]::OrdinalIgnoreCase) -or
            ($entry['Path'] + $separator).StartsWith($path + $separator, [System.StringComparison]::OrdinalIgnoreCase)) {
            Add-NtlKept -Set $set -Purpose $entry['Purpose'] -Name (Get-NtlRelative $entry['Path'])
        }
    }
    if (Test-Path -LiteralPath $path) {
        Remove-NtlPath -Path $path -Kept $kept
    }
}
Write-NtlSummary -Set $set
