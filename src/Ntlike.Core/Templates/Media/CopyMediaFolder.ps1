# --- Copie du dossier de support source dans le dossier Media de l'espace de travail ---
# Variables : $NtlSource (dossier source, non modifié), $NtlMedia (destination).

if (-not (Test-Path -LiteralPath $NtlSource -PathType Container)) { throw "Dossier de support introuvable : $NtlSource" }
Test-NtlikeMedia -Path $NtlSource -Quiet
Assert-NtlikeMediaNotMounted -Path $NtlMedia
Copy-NtlikeMediaTree -Source $NtlSource -Destination $NtlMedia
Clear-NtlikeReadOnly -Path $NtlMedia
Test-NtlikeMedia -Path $NtlMedia
