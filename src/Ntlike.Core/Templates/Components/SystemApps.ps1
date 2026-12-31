# Applications système : dossier, inscription (InboxApplications) et marque Deprovisioned, qui empêche leur retour.
$set = New-NtlPatternSet -Patterns $patterns -Protected $protected
$store = $software + '\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore'
$inbox = $store + '\InboxApplications'

function New-NtlSystemApp {
    return @{ Folders = @(); Packages = @() }
}

$apps = @{}
$root = Join-Path (Join-Path $mount 'Windows') 'SystemApps'
foreach ($parent in @($root, (Join-Path $root 'SxS'))) {
    foreach ($item in @(Get-ChildItem -LiteralPath $parent -Force -ErrorAction SilentlyContinue)) {
        # Shared et SxS, sans éditeur dans leur nom, ne sont pas des applications.
        if ($item.PSIsContainer -and $item.Name -match '_[0-9a-z]{13}$') {
            if (-not $apps.ContainsKey($item.Name)) {
                $apps[$item.Name] = New-NtlSystemApp
            }
            $apps[$item.Name]['Folders'] += $item.FullName
        }
    }
}
foreach ($package in [Ntlike.Offline.Registry]::SubKeys($inbox)) {
    # Chemin du manifeste : X:\Windows\SystemApps\<dossier>\AppxManifest.xml, quelquefois directement sous Windows.
    $parts = ([string][Ntlike.Offline.Registry]::Read($inbox + '\' + $package, 'Path')) -split '\\'
    $name = $package
    $folder = $null
    if ($parts.Count -ge 4 -and $parts[1] -eq 'Windows' -and $parts[-2] -ne 'System32') {
        $name = $parts[-2]
        $folder = $mount
        foreach ($part in $parts[1..($parts.Count - 2)]) {
            $folder = Join-Path $folder $part
        }
    }
    if (-not $apps.ContainsKey($name)) {
        $apps[$name] = New-NtlSystemApp
    }
    if ($folder -and $apps[$name]['Folders'] -notcontains $folder) {
        $apps[$name]['Folders'] += $folder
    }
    $apps[$name]['Packages'] += $package
}

foreach ($name in @($apps.Keys | Sort-Object)) {
    $app = $apps[$name]
    $names = @($name)
    $families = @()
    foreach ($package in $app['Packages']) {
        # Nom complet : identité_version_architecture_ressource_éditeur ; famille : identité_éditeur.
        $fields = $package -split '_'
        $family = $fields[0] + '_' + $fields[-1]
        $families += $family
        $names += @($package, $family, $fields[0])
    }
    if ($app['Packages'].Count -eq 0) {
        $families += $name
    }
    if ($null -eq (Find-NtlPattern -Set $set -Names $names)) {
        continue
    }
    Invoke-NtlRemoval -NtlLabel $name -NtlAction {
        foreach ($family in @($families | Select-Object -Unique)) {
            $identity, $publisher = $family -split '_'
            foreach ($list in @('InboxApplications', 'Applications', 'Staged', 'UpdatedApplications')) {
                foreach ($package in [Ntlike.Offline.Registry]::SubKeys($store + '\' + $list)) {
                    $fields = $package -split '_'
                    if ($fields[0] -eq $identity -and $fields[-1] -eq $publisher) {
                        [void][Ntlike.Offline.Registry]::DeleteKey($store + '\' + $list + '\' + $package)
                    }
                }
            }
            [Ntlike.Offline.Registry]::CreateKey($store + '\Deprovisioned\' + $family)
        }
        foreach ($folder in $app['Folders']) {
            [void](Remove-NtlItem -Path $folder)
        }
    }
}
Write-NtlSummary -Set $set
