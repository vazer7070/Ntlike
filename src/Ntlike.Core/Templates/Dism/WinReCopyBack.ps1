# Remet Winre.wim (réexporté, donc réduit) dans l'image montée en conservant ses attributs (système, caché).
# Variables : $NtlExport, $NtlWinRe, $NtlWorkDir.
if (-not (Test-Path -LiteralPath $NtlExport -PathType Leaf)) {
    throw ('Export de Winre.wim introuvable : ' + $NtlExport)
}

$attributes = [System.IO.FileAttributes]::Normal
$before = '?'
if (Test-Path -LiteralPath $NtlWinRe -PathType Leaf) {
    $attributes = [System.IO.File]::GetAttributes($NtlWinRe)
    $before = Format-NtlikeSize -Path $NtlWinRe
    [System.IO.File]::SetAttributes($NtlWinRe, [System.IO.FileAttributes]::Normal)
}

Copy-Item -LiteralPath $NtlExport -Destination $NtlWinRe -Force
[System.IO.File]::SetAttributes($NtlWinRe, $attributes)
Write-Host ('Winre.wim remis en place : ' + $before + ' -> ' + (Format-NtlikeSize -Path $NtlWinRe))

try {
    Remove-NtlikeFile -Path $NtlWorkDir
}
catch {
    Write-Warning ('Impossible de supprimer le dossier de travail ' + $NtlWorkDir + ' : ' + $_.Exception.Message)
}
