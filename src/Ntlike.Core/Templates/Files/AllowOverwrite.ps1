# Copies vers des emplacements de Windows : les fichiers déjà présents et protégés sont rendus modifiables.
foreach ($copy in $NtlCopies) {
    if ($copy.Source -and [System.IO.Directory]::Exists($copy.Source)) {
        $root = [System.IO.Path]::GetFullPath($copy.Source).TrimEnd('\', '/')
        foreach ($file in [System.IO.Directory]::GetFiles($root, '*', [System.IO.SearchOption]::AllDirectories)) {
            Grant-NtlikeWrite -Path ([System.IO.Path]::Combine($copy.Destination, $file.Substring($root.Length + 1)))
        }
    }
    elseif ([System.IO.Directory]::Exists($copy.Destination)) {
        Grant-NtlikeWrite -Path ([System.IO.Path]::Combine($copy.Destination, [System.IO.Path]::GetFileName($copy.Source)))
    }
    else {
        Grant-NtlikeWrite -Path $copy.Destination
    }
}
