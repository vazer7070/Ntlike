# Dépendances retirées (« service|dépendance ») : leur nom quitte DependOnService dans chaque ControlSet de l'image.
$NtlSection = 'services'
foreach ($group in @($dependencies | Group-Object -Property { ($_ -split '\|')[0] })) {
    $name = $group.Name
    $unwanted = @($group.Group | ForEach-Object { ($_ -split '\|')[1] })
    $done = @()
    $problem = $null
    foreach ($root in @(Get-NtlServiceRoots -System $system)) {
        $key = $root + '\' + $name
        $current = @([Ntlike.Offline.Registry]::Read($key, 'DependOnService') | Where-Object { $_ })
        $found = @($current | Where-Object { $unwanted -contains $_ })
        if ($found.Count -eq 0) { continue }
        try {
            $left = [string[]]@($current | Where-Object { $unwanted -notcontains $_ })
            if ($left.Count -eq 0) { [void][Ntlike.Offline.Registry]::DeleteValue($key, 'DependOnService') }
            else { [Ntlike.Offline.Registry]::Write($key, 'DependOnService', $left) }
            $done = @(@($done) + $found | Sort-Object -Unique)
        }
        catch { $problem = $_.Exception.GetBaseException().Message }
    }
    if ($problem) {
        Write-NtlWarning ($name + ' : ' + $problem)
        Write-NtlReport -Status 'refused' -Name $name -Detail $problem
    }
    elseif ($done.Count -gt 0) {
        Write-NtlLine ($name + ' ne dépend plus de ' + ($done -join ', ') + '.')
        Write-NtlReport -Status 'changed' -Name $name -Detail ('ne dépend plus de ' + ($done -join ', '))
    }
    else {
        Write-NtlLine ($name + ' ne dépendait pas de ' + ($unwanted -join ', ') + '.')
        Write-NtlReport -Status 'notFound' -Name $name -Detail ('dépendance : ' + ($unwanted -join ', '))
    }
}
