# Copies vers des emplacements de Windows : les fichiers déjà présents et protégés sont rendus modifiables.

function Grant-NtlikeFolder {
    # Même parcours que la copie : ni les liens, ni les dossiers que Windows tient à la racine d'un volume.
    param([string]$Source, [string]$Destination)
    if (-not [System.IO.Directory]::Exists($Destination)) { return }
    foreach ($file in [System.IO.Directory]::GetFiles($Source)) {
        Grant-NtlikeWrite -Path ([System.IO.Path]::Combine($Destination, [System.IO.Path]::GetFileName($file)))
    }
    foreach ($folder in [System.IO.Directory]::GetDirectories($Source)) {
        $name = [System.IO.Path]::GetFileName($folder)
        if (@('System Volume Information', '$RECYCLE.BIN') -contains $name -or @('SymbolicLink', 'Junction') -contains (Get-Item -LiteralPath $folder -Force).LinkType) { continue }
        Grant-NtlikeFolder -Source $folder -Destination ([System.IO.Path]::Combine($Destination, $name))
    }
}

foreach ($copy in $NtlCopies) {
    if ($copy.Source -and [System.IO.Directory]::Exists($copy.Source)) {
        Grant-NtlikeFolder -Source $copy.Source -Destination $copy.Destination
    }
    elseif ([System.IO.Directory]::Exists($copy.Destination)) {
        Grant-NtlikeWrite -Path ([System.IO.Path]::Combine($copy.Destination, [System.IO.Path]::GetFileName($copy.Source)))
    }
    else {
        Grant-NtlikeWrite -Path $copy.Destination
    }
}
