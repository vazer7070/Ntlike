# Services et pilotes de service : clé supprimée de chaque ControlSet de l'image.
$NtlSection = 'services'
$set = New-NtlPatternSet -Patterns $patterns -Protected $protected
$roots = @([Ntlike.Offline.Registry]::SubKeys($system) | Where-Object { $_ -match '^ControlSet\d{3}$' } | ForEach-Object { $system + '\' + $_ + '\Services' })
$names = @($roots | ForEach-Object { [Ntlike.Offline.Registry]::SubKeys($_) } | Sort-Object -Unique)
$removed = @{}

# Un service protégé ne démarre pas sans ceux dont il dépend : ils sont conservés avec lui.
$needed = @{}
$queue = New-Object System.Collections.Queue
foreach ($entry in $set['Protected']) {
    foreach ($name in $names) {
        if (@(Select-NtlPattern -Patterns @($entry['Pattern']) -Names @($name)).Count -gt 0) {
            $queue.Enqueue(@($entry['Purpose'], $name))
        }
    }
}
while ($queue.Count -gt 0) {
    $purpose, $name = $queue.Dequeue()
    foreach ($root in $roots) {
        foreach ($other in @([Ntlike.Offline.Registry]::Read($root + '\' + $name, 'DependOnService'))) {
            if ($other -and @($needed[$other]) -notcontains $purpose) {
                $needed[$other] = @($needed[$other] | Where-Object { $_ }) + $purpose
                $queue.Enqueue(@($purpose, [string]$other))
            }
        }
    }
}

foreach ($name in $names) {
    # Une clé sans Type ni ImagePath n'est pas un service (réglages d'un fournisseur).
    $isService = $false
    foreach ($root in $roots) {
        if ($null -ne [Ntlike.Offline.Registry]::Read($root + '\' + $name, 'Type')) {
            $isService = $true
        }
    }
    if (-not $isService -or $null -eq (Find-NtlPattern -Set $set -Names @($name))) {
        continue
    }
    if ($needed.ContainsKey($name)) {
        $needed[$name] | ForEach-Object { Add-NtlKept -Set $set -Purpose $_ -Name $name }
        continue
    }
    Invoke-NtlRemoval -NtlLabel $name -NtlAction {
        foreach ($root in $roots) {
            [void][Ntlike.Offline.Registry]::DeleteKey($root + '\' + $name)
        }
        $removed[$name] = @()
    }
}

# Services conservés dont un prérequis vient d'être retiré : ils ne démarreront plus.
foreach ($root in $roots) {
    foreach ($name in [Ntlike.Offline.Registry]::SubKeys($root)) {
        foreach ($needed in @([Ntlike.Offline.Registry]::Read($root + '\' + $name, 'DependOnService'))) {
            if ($needed -and $removed.ContainsKey($needed) -and $removed[$needed] -notcontains $name) {
                $removed[$needed] += $name
            }
        }
    }
}
foreach ($name in @($removed.Keys | Sort-Object)) {
    if ($removed[$name].Count -gt 0) {
        Write-NtlWarning ('Sans ' + $name + ', ces services ne démarreront plus : ' + ($removed[$name] -join ', ') + '.')
    }
}
Write-NtlSummary -Set $set
