# Copie de travail de Winre.wim hors de l'image montée (on ne monte pas une image dans une autre).
# Variables : $NtlWinRe (Winre.wim dans l'édition montée), $NtlWorkDir, $NtlWorkCopy, $NtlMountDir.
if (-not (Test-Path -LiteralPath $NtlWinRe -PathType Leaf)) {
    throw ('Winre.wim introuvable dans l''image montée (' + $NtlWinRe + ') : désactivez le traitement de WinRE ou vérifiez l''édition.')
}

Remove-NtlikeFile -Path $NtlWorkDir
New-NtlikeDirectory -Path $NtlWorkDir
Copy-Item -LiteralPath $NtlWinRe -Destination $NtlWorkCopy -Force
[System.IO.File]::SetAttributes($NtlWorkCopy, [System.IO.FileAttributes]::Normal)
Assert-NtlikeMountDirectory -Path $NtlMountDir
Write-Host ('Copie de travail de Winre.wim : ' + $NtlWorkCopy + ' (' + (Format-NtlikeSize -Path $NtlWorkCopy) + ')')
