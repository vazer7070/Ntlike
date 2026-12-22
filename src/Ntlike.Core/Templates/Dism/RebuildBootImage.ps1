# Reconstruit boot.wim : export de chaque édition (compression maximale) vers un nouveau fichier, qui remplace
# l'original. /Bootable n'est ajouté que pour l'édition amorçable de l'original (le programme d'installation, index 2,
# sur un support Microsoft), lue dans l'en-tête du fichier, ou à défaut d'après « WIM Bootable : Yes ».
# Variables : $NtlBootWim, $NtlWorkFile.
function Invoke-NtlikeRebuildBootImage {
    Assert-NtlikeImageFile -Path $NtlBootWim
    $indexes = @(Get-NtlikeImageIndexes -ImageFile $NtlBootWim)
    $bootIndex = Get-NtlikeBootIndex -Path $NtlBootWim
    $before = Format-NtlikeSize -Path $NtlBootWim
    Remove-NtlikeFile -Path $NtlWorkFile
    New-NtlikeDirectory -Path ([System.IO.Path]::GetDirectoryName($NtlWorkFile))
    $position = 0
    $expected = 0
    foreach ($index in $indexes) {
        $position++
        if ($bootIndex -ge 0) {
            $bootable = $index -eq $bootIndex
        }
        else {
            $info = Invoke-NtlikeDism -Arguments ('/Get-ImageInfo ' + (Format-NtlikeDismOption -Name 'ImageFile' -Value $NtlBootWim) + ' /Index:' + $index) -Capture
            $bootable = $info -match '(?m)^\s*WIM Bootable\s*:\s*Yes\s*$'
        }
        $arguments = '/Export-Image ' + (Format-NtlikeDismOption -Name 'SourceImageFile' -Value $NtlBootWim) + ' /SourceIndex:' + $index + ' ' + (Format-NtlikeDismOption -Name 'DestinationImageFile' -Value $NtlWorkFile) + ' /Compress:max'
        if ($bootable) {
            $arguments = $arguments + ' /Bootable'
            $expected = $position
        }
        $arguments = $arguments + ' /CheckIntegrity'
        Write-Host ('Export de boot.wim #' + $index)
        Invoke-NtlikeDism -Arguments $arguments | Out-Null
    }
    $exported = @(Get-NtlikeImageIndexes -ImageFile $NtlWorkFile)
    if ($exported.Count -ne $indexes.Count) {
        throw ('Reconstruction de boot.wim incomplète : ' + $exported.Count + ' édition(s) sur ' + $indexes.Count + '.')
    }
    $actual = Get-NtlikeBootIndex -Path $NtlWorkFile
    if ($actual -ge 0 -and $actual -ne $expected) {
        throw ('Édition amorçable de boot.wim perdue pendant la reconstruction (index ' + $actual + ' au lieu de ' + $expected + ') : l''original est conservé.')
    }
    Move-NtlikeFile -Source $NtlWorkFile -Destination $NtlBootWim
    Write-Host ('boot.wim reconstruit : ' + $before + ' -> ' + (Format-NtlikeSize -Path $NtlBootWim))
}

Invoke-NtlikeRebuildBootImage
