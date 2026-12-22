# Remet Winre.wim (réexporté, donc réduit) dans l'image montée en conservant ses attributs (système, caché).
# Variables : $NtlExport, $NtlWinRe, $NtlWorkDir, $NtlShared (fichier où conserver l'export pour d'autres éditions, ou $null).
if (-not (Test-Path -LiteralPath $NtlExport -PathType Leaf)) {
    throw ('Export de Winre.wim introuvable : ' + $NtlExport)
}

$before = Format-NtlikeSize -Path $NtlWinRe
Copy-NtlikeKeepingAttributes -Source $NtlExport -Destination $NtlWinRe
Write-Host ('Winre.wim remis en place : ' + $before + ' -> ' + (Format-NtlikeSize -Path $NtlWinRe))

if ($NtlShared) {
    Move-NtlikeFile -Source $NtlExport -Destination $NtlShared
    Write-Host ('Winre.wim traité conservé pour les autres éditions : ' + $NtlShared)
}

try {
    Remove-NtlikeFile -Path $NtlWorkDir
}
catch {
    Write-Warning ('Impossible de supprimer le dossier de travail ' + $NtlWorkDir + ' : ' + $_.Exception.Message)
}
