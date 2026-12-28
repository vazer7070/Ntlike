# Paquets CBS désignés par les motifs : Visibility = 1 et suppression de Owners, pour que DISM accepte de les retirer.
$set = New-NtlPatternSet -Patterns $patterns -Protected $protected
$key = $software + '\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages'
if (-not [Ntlike.Offline.Registry]::Exists($key)) {
    throw 'Liste des paquets introuvable dans le registre de l''image.'
}
$count = 0
foreach ($name in [Ntlike.Offline.Registry]::SubKeys($key)) {
    if ($null -eq (Find-NtlPattern -Set $set -Names @($name))) {
        continue
    }
    $package = $key + '\' + $name
    try {
        $changed = $false
        if ([Ntlike.Offline.Registry]::Read($package, 'Visibility') -ne 1) {
            [Ntlike.Offline.Registry]::Write($package, 'Visibility', [int]1)
            $changed = $true
        }
        if ([Ntlike.Offline.Registry]::DeleteKey($package + '\Owners')) {
            $changed = $true
        }
        if ($changed) {
            $count++
        }
    }
    catch {
        Write-NtlWarning ($name + ' : ' + $_.Exception.GetBaseException().Message)
    }
}
Write-NtlLine ('Paquets rendus supprimables : ' + $count + '.')
