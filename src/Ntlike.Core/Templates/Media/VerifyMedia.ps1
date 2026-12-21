# --- Vérification d'un dossier de support modifié sur place ---
# Variables : $NtlMedia (dossier du support).

if (-not (Test-Path -LiteralPath $NtlMedia -PathType Container)) { throw "Dossier de support introuvable : $NtlMedia" }
$NtlMedia = Get-NtlikeFullPath $NtlMedia
Clear-NtlikeReadOnly -Path $NtlMedia
Test-NtlikeMedia -Path $NtlMedia
