# --- Clé USB : contrôle de l'image, puis effacement de la clé ---
# Variables : $NtlSource, $NtlId (signature ou identifiant du disque choisi), $NtlProtected (chemins à ne pas effacer).

if (-not [System.IO.File]::Exists($NtlSource)) { throw "Image introuvable : $NtlSource" }
$NtlLength = [long](Get-Item -LiteralPath $NtlSource).Length
Assert-NtlikeUsbImageSize $NtlLength
Assert-NtlikeUsbErasable (Get-NtlikeUsbDisk) -Chosen

# Sans partition, Windows n'a plus de volume à protéger : il laisse écrire partout.
Clear-NtlikeUsbDisk @("select disk $NtlNumber", 'attributes disk clear readonly noerr', 'online disk noerr', 'clean')
Set-NtlikeUsbMark
Write-Host ('{0} à copier.' -f (Format-NtlikeUsbSize $NtlLength))
