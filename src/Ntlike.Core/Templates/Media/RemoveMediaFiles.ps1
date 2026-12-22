# Fichiers et dossiers retirés du support ; les jokers ne portent que sur le dernier élément du chemin.
function Find-NtlMediaItem {
    param($Path)
    $folder = [System.IO.Path]::Combine($NtlRoot, $Path.Folder)
    if (Test-Path -LiteralPath $folder -PathType Container) {
        Get-ChildItem -LiteralPath $folder -Force | Where-Object { $_.Name -like $Path.Name }
    }
}

# Retire un élément ; un dossier qui contient un élément conservé est vidé du reste.
function Remove-NtlMediaItem {
    param($Item, [string[]]$Kept)
    $separator = [System.IO.Path]::DirectorySeparatorChar
    $ignoreCase = [System.StringComparison]::OrdinalIgnoreCase
    if (@($Kept | Where-Object { $_ -eq $Item.FullName -or $Item.FullName.StartsWith($_ + $separator, $ignoreCase) }).Count -gt 0) {
        return
    }
    $inside = @($Kept | Where-Object { $_.StartsWith($Item.FullName + $separator, $ignoreCase) })
    if ($inside.Count -gt 0) {
        foreach ($child in @(Get-ChildItem -LiteralPath $Item.FullName -Force)) {
            Remove-NtlMediaItem -Item $child -Kept $inside
        }
        return
    }
    foreach ($entry in @($Item) + @(if ($Item.PSIsContainer) { Get-ChildItem -LiteralPath $Item.FullName -Force -Recurse })) {
        if ($entry.Attributes -band [System.IO.FileAttributes]::ReadOnly) {
            $entry.Attributes = $entry.Attributes -band (-bnot [System.IO.FileAttributes]::ReadOnly)
        }
    }
    Remove-Item -LiteralPath $Item.FullName -Recurse -Force
    Write-Host ('Retiré : ' + $Item.FullName)
}

$kept = @($NtlKeep | ForEach-Object { Find-NtlMediaItem -Path $_ } | ForEach-Object { $_.FullName })
foreach ($path in $NtlPaths) {
    $items = @(Find-NtlMediaItem -Path $path)
    if ($items.Count -eq 0) {
        Write-Host ('Absent du support : ' + [System.IO.Path]::Combine($path.Folder, $path.Name))
        continue
    }
    foreach ($item in $items) {
        Remove-NtlMediaItem -Item $item -Kept $kept
    }
}
