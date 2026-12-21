# NTLike : fusion d'un dossier $OEM$ dans l'image montée ($$ vers Windows, $1 vers la racine du lecteur système).
# Le contenu n'a pas pu être examiné pendant la planification : il est vérifié ici, avant toute copie.
$ErrorActionPreference = 'Stop'
$source = {{Source}}
$imageRoot = {{ImageRoot}}
$criticalDirectories = {{CriticalDirectories}}
$criticalFiles = {{CriticalFiles}}
$managedLocations = {{ManagedLocations}}

if (-not (Test-Path -LiteralPath $source -PathType Container)) {
    throw ('Dossier $OEM$ introuvable : {0}' -f $source)
}

$oemRoot = $source.TrimEnd('\')
if ([System.IO.Path]::GetFileName($oemRoot) -ne '$OEM$') {
    $candidate = [System.IO.Path]::Combine($oemRoot, '$OEM$')
    if (Test-Path -LiteralPath $candidate -PathType Container) {
        $oemRoot = $candidate
    }
}

$targets = @{ '$$' = 'Windows'; '$1' = '' }
$copies = New-Object System.Collections.Generic.List[object]
$ignored = 0
foreach ($item in @(Get-ChildItem -LiteralPath $oemRoot -Force)) {
    if (-not $item.PSIsContainer -or -not $targets.ContainsKey($item.Name)) {
        Write-Warning ('Élément du dossier $OEM$ non pris en charge, ignoré : {0}' -f $item.Name)
        $ignored++
        continue
    }

    $prefix = $targets[$item.Name]
    foreach ($file in @(Get-ChildItem -LiteralPath $item.FullName -Recurse -Force | Where-Object { -not $_.PSIsContainer })) {
        $relative = $file.FullName.Substring($item.FullName.Length).TrimStart('\')
        if ($prefix) {
            $relative = $prefix + '\' + $relative
        }

        foreach ($critical in $criticalDirectories) {
            if ($relative -ieq $critical -or $relative.StartsWith($critical + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
                throw ('Copie refusée vers un emplacement critique de l''image : {0}' -f $relative)
            }
        }

        foreach ($critical in $criticalFiles) {
            if ($relative -ieq $critical) {
                throw ('Copie refusée vers un fichier critique de l''image : {0}' -f $relative)
            }
        }

        foreach ($managed in $managedLocations) {
            if ($relative -ieq $managed -or $relative.StartsWith($managed + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
                Write-Warning ('Emplacement produit par NTLike (post-installation ou fichier de réponses), susceptible d''être remplacé : {0}' -f $relative)
            }
        }

        $copies.Add(@($file.FullName, [System.IO.Path]::Combine($imageRoot, $relative)))
    }
}

foreach ($copy in $copies) {
    [void][System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($copy[1]))
    [System.IO.File]::Copy($copy[0], $copy[1], $true)
}

if ($copies.Count -eq 0) {
    Write-Warning ('Le dossier $OEM$ ne contient aucun fichier sous $$ ou $1 : {0}' -f $oemRoot)
}

Write-Output ('Dossier $OEM$ fusionné : {0} fichier(s) copié(s), {1} élément(s) ignoré(s).' -f $copies.Count, $ignored)
