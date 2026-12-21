# Reconstruit boot.wim : export de chaque édition (compression maximale) vers un nouveau fichier, qui remplace
# l'original. L'édition marquée « WIM Bootable : Yes » (programme d'installation, index 2) reste amorçable.
# Variables : $NtlBootWim, $NtlWorkFile.
function Invoke-NtlikeRebuildBootImage {
    Assert-NtlikeImageFile -Path $NtlBootWim
    $indexes = @(Get-NtlikeImageIndexes -ImageFile $NtlBootWim)
    $before = Format-NtlikeSize -Path $NtlBootWim
    Remove-NtlikeFile -Path $NtlWorkFile
    New-NtlikeDirectory -Path ([System.IO.Path]::GetDirectoryName($NtlWorkFile))
    foreach ($index in $indexes) {
        $info = Invoke-NtlikeDism -Arguments ('/Get-ImageInfo ' + (Format-NtlikeDismOption -Name 'ImageFile' -Value $NtlBootWim) + ' /Index:' + $index) -Capture
        $bootable = $info -match '(?m)^\s*WIM Bootable\s*:\s*Yes\s*$'
        $arguments = '/Export-Image ' + (Format-NtlikeDismOption -Name 'SourceImageFile' -Value $NtlBootWim) + ' /SourceIndex:' + $index + ' ' + (Format-NtlikeDismOption -Name 'DestinationImageFile' -Value $NtlWorkFile) + ' /Compress:max'
        if ($bootable) {
            $arguments = $arguments + ' /Bootable'
        }
        $arguments = $arguments + ' /CheckIntegrity'
        Write-Host ('Export de boot.wim #' + $index)
        Invoke-NtlikeDism -Arguments $arguments | Out-Null
    }
    $exported = @(Get-NtlikeImageIndexes -ImageFile $NtlWorkFile)
    if ($exported.Count -ne $indexes.Count) {
        throw ('Reconstruction de boot.wim incomplète : ' + $exported.Count + ' édition(s) sur ' + $indexes.Count + '.')
    }
    Move-NtlikeFile -Source $NtlWorkFile -Destination $NtlBootWim
    Write-Host ('boot.wim reconstruit : ' + $before + ' -> ' + (Format-NtlikeSize -Path $NtlBootWim))
}

Invoke-NtlikeRebuildBootImage
