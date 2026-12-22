# Fichiers et dossiers retirés du support ; les jokers ne portent que sur le dernier élément du chemin.
foreach ($path in $NtlPaths) {
    $folder = [System.IO.Path]::Combine($NtlRoot, $path.Folder)
    $items = @()
    if (Test-Path -LiteralPath $folder -PathType Container) {
        $items = @(Get-ChildItem -LiteralPath $folder -Force | Where-Object { $_.Name -like $path.Name })
    }
    if ($items.Count -eq 0) {
        Write-Host ('Absent du support : ' + [System.IO.Path]::Combine($path.Folder, $path.Name))
        continue
    }
    foreach ($item in $items) {
        foreach ($entry in @($item) + @(if ($item.PSIsContainer) { Get-ChildItem -LiteralPath $item.FullName -Force -Recurse })) {
            if ($entry.Attributes -band [System.IO.FileAttributes]::ReadOnly) {
                $entry.Attributes = $entry.Attributes -band (-bnot [System.IO.FileAttributes]::ReadOnly)
            }
        }
        Remove-Item -LiteralPath $item.FullName -Recurse -Force
        Write-Host ('Retiré : ' + $item.FullName)
    }
}
