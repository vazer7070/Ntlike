# --- Clé USB : contrôle de l'image, puis effacement de la clé ---
# Variables : $NtlSource, $NtlId (signature ou identifiant du disque choisi), $NtlProtected (chemins à ne pas effacer).

if (-not [System.IO.File]::Exists($NtlSource)) { throw "Image introuvable : $NtlSource" }
$NtlLength = [long](Get-Item -LiteralPath $NtlSource).Length
if ($NtlLength -eq 0) { throw "Image vide : $NtlSource" }
if ((Get-NtlikeUsbRound $NtlLength) -gt $NtlSize) { throw ('Pas assez de place : {0} nécessaires, {1} utilisables.' -f (Format-NtlikeUsbSize $NtlLength), (Format-NtlikeUsbSize $NtlSize)) }
Assert-NtlikeUsbErasable (Get-NtlikeUsbDisk) -Chosen

# Sans partition, Windows n'a plus de volume à protéger : il laisse écrire partout.
Clear-NtlikeUsbDisk @("select disk $NtlNumber", 'attributes disk clear readonly noerr', 'online disk noerr', 'clean')
Set-NtlikeUsbMark
Write-Host ('{0} à copier.' -f (Format-NtlikeUsbSize $NtlLength))
