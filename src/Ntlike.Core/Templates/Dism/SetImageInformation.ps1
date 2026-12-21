# Renomme des éditions : NAME et DISPLAYNAME (nom affiché par le programme d'installation), DESCRIPTION et
# DISPLAYDESCRIPTION, via wimgapi.dll (DISM ne sait modifier que NAME, lors d'un export).
# Variables : $NtlImageFile, $NtlWimTemp, $NtlChanges (tables Index, Name, Description), $NtlWimInformationSource.
if (-not ('Ntlike.WimInformation' -as [type])) {
    if ($PSVersionTable.PSEdition -eq 'Core') {
        # PowerShell 7 référence déjà les bibliothèques du framework (System.Xml n'y est qu'une façade).
        Add-Type -TypeDefinition $NtlWimInformationSource | Out-Null
    }
    else {
        Add-Type -TypeDefinition $NtlWimInformationSource -ReferencedAssemblies 'System.Xml' | Out-Null
    }
}

Assert-NtlikeImageFile -Path $NtlImageFile
New-NtlikeDirectory -Path $NtlWimTemp
try {
    foreach ($change in $NtlChanges) {
        [Ntlike.WimInformation]::Update($NtlImageFile, $NtlWimTemp, [int]$change.Index, [string]$change.Name, [string]$change.Description) | Out-Null
        $label = [string]$change.Name
        if (-not $label) {
            $label = '(nom inchangé)'
        }
        Write-Host ('Édition ' + $change.Index + ' : ' + $label)
    }
}
finally {
    try {
        Remove-NtlikeFile -Path $NtlWimTemp
    }
    catch {
        Write-Warning ('Impossible de supprimer ' + $NtlWimTemp + ' : ' + $_.Exception.Message)
    }
}
