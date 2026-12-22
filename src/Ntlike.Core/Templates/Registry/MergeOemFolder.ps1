# NTLike : fusion d'un dossier $OEM$ dans l'image montée ($$ vers Windows, $1 vers la racine,
# $Progs vers Program Files, $Docs vers Users).
# Le contenu n'a pas pu être examiné pendant la planification : les emplacements critiques sont signalés ici.
$ErrorActionPreference = 'Stop'
$source = {{Source}}
$imageRoot = {{ImageRoot}}
$criticalDirectories = {{CriticalDirectories}}
$criticalFiles = {{CriticalFiles}}
$managedLocations = {{ManagedLocations}}
$links = {{Links}}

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

$targets = @{ '$$' = 'Windows'; '$1' = ''; '$Progs' = 'Program Files'; '$Docs' = 'Users' }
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

        foreach ($link in $links) {
            if ($relative -ieq $link -or $relative.StartsWith($link + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
                throw ('Copie à travers un lien de compatibilité de Windows : {0}' -f $relative)
            }
        }

        foreach ($critical in $criticalDirectories) {
            if ($relative -ieq $critical -or $relative.StartsWith($critical + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
                Write-Warning ('Emplacement critique de l''image remplacé : {0}' -f $relative)
            }
        }

        foreach ($critical in $criticalFiles) {
            if ($relative -ieq $critical) {
                Write-Warning ('Fichier critique de l''image remplacé : {0}' -f $relative)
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
    Grant-NtlikeWrite -Path $copy[1]
    [System.IO.File]::Copy($copy[0], $copy[1], $true)
}

if ($copies.Count -eq 0) {
    Write-Warning ('Le dossier $OEM$ ne contient aucun fichier à copier : {0}' -f $oemRoot)
}

Write-Output ('Dossier $OEM$ fusionné : {0} fichier(s) copié(s), {1} élément(s) ignoré(s).' -f $copies.Count, $ignored)
