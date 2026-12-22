# Copie de travail de Winre.wim hors de l'image montée (on ne monte pas une image dans une autre).
# Variables : $NtlWinRe (Winre.wim dans l'édition montée), $NtlWorkDir, $NtlWorkCopy, $NtlMountDir, $NtlShared (fichier
# où le Winre.wim traité sera conservé pour d'autres éditions, ou $null).
if (-not (Test-Path -LiteralPath $NtlWinRe -PathType Leaf)) {
    throw ('Winre.wim introuvable dans l''image montée (' + $NtlWinRe + ') : désactivez le traitement de WinRE ou vérifiez l''édition.')
}

Remove-NtlikeFile -Path $NtlWorkDir
New-NtlikeDirectory -Path $NtlWorkDir
Copy-Item -LiteralPath $NtlWinRe -Destination $NtlWorkCopy -Force
[System.IO.File]::SetAttributes($NtlWorkCopy, [System.IO.FileAttributes]::Normal)
if ($NtlShared) {
    # Empreinte de l'original : une autre édition ne reprend le fichier traité que si son Winre.wim est identique.
    $sharedDirectory = [System.IO.Path]::GetDirectoryName($NtlShared)
    Remove-NtlikeFile -Path $sharedDirectory
    New-NtlikeDirectory -Path $sharedDirectory
    [System.IO.File]::WriteAllText(($NtlShared + '.sha256'), (Get-NtlikeFileHash -Path $NtlWorkCopy))
}
Assert-NtlikeMountDirectory -Path $NtlMountDir
Write-Host ('Copie de travail de Winre.wim : ' + $NtlWorkCopy + ' (' + (Format-NtlikeSize -Path $NtlWorkCopy) + ')')
