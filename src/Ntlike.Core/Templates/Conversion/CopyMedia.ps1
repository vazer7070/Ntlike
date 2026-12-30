# Copie du support, sans son image d'installation si elle est remplacée.
# Variables : $NtlSource, $NtlPath (dossier, ou vide pour un ISO), $NtlTarget, $NtlExclude (fichiers de l'image, dans « sources »).
$NtlFrom = Resolve-NtlikeSource -Number $NtlSource -Path $NtlPath
Copy-NtlikeMediaTree -Source $NtlFrom -Destination $NtlTarget -Exclude @($NtlExclude | ForEach-Object { Join-Path (Join-Path $NtlFrom 'sources') $_ })
Clear-NtlikeReadOnly -Path $NtlTarget
