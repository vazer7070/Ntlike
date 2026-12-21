# Prépare l'image d'installation du support : install.wim est conservé ; install.esd ou install.swm
# (fichiers découpés) est converti en install.wim (toutes les éditions, numérotation conservée).
# Variables : $NtlSources, $NtlWim, $NtlEsd, $NtlSwm, $NtlSwmPattern, $NtlSwmFilter, $NtlWorkFile.
function Invoke-NtlikePrepareMedia {
    $found = @()
    if (Test-Path -LiteralPath $NtlWim -PathType Leaf) {
        $found += 'install.wim'
    }
    if (Test-Path -LiteralPath $NtlEsd -PathType Leaf) {
        $found += 'install.esd'
    }
    if (Test-Path -LiteralPath $NtlSwm -PathType Leaf) {
        $found += 'install.swm'
    }

    if ($found.Count -eq 0) {
        throw ('Aucune image d''installation (install.wim, install.esd ou install.swm) dans ' + $NtlSources + '.')
    }
    if ($found.Count -gt 1) {
        throw ('Plusieurs images d''installation dans ' + $NtlSources + ' (' + ($found -join ', ') + ') : n''en conservez qu''une.')
    }

    if ($found[0] -eq 'install.wim') {
        Clear-NtlikeReadOnly -Path $NtlWim
        Write-Host ('install.wim prêt : ' + $NtlWim + ' (' + (Format-NtlikeSize -Path $NtlWim) + ')')
        return
    }

    if ($found[0] -eq 'install.esd') {
        Convert-NtlikeInstallImage -Source $NtlEsd -Destination $NtlWim -WorkFile $NtlWorkFile
        Clear-NtlikeReadOnly -Path $NtlEsd
        Remove-NtlikeFile -Path $NtlEsd
        return
    }

    Convert-NtlikeInstallImage -Source $NtlSwm -SwmPattern $NtlSwmPattern -Destination $NtlWim -WorkFile $NtlWorkFile
    foreach ($part in @(Get-ChildItem -LiteralPath $NtlSources -Filter $NtlSwmFilter -File -Force)) {
        $part.IsReadOnly = $false
        Remove-Item -LiteralPath $part.FullName -Force
    }
}

Invoke-NtlikePrepareMedia
