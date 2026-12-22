# Écrit des fichiers binaires dans l'image.
foreach ($file in $NtlFiles) {
    Write-NtlikeBytes -Path $file.Path -Bytes ([System.Convert]::FromBase64String($file.Data))
    Write-Host ('Fichier écrit : ' + $file.Path)
}
