# Clé de produit lue dans un fichier : elle ne figure sur aucune ligne de commande.
$key = [System.IO.File]::ReadAllText($NtlKeyFile).Trim()
Import-Module Dism
Set-WindowsProductKey -Path $NtlMount -ProductKey $key -LogPath $NtlDismLog -ScratchDirectory $NtlScratch | Out-Null
Write-Host 'Clé de produit écrite dans l''image.'
