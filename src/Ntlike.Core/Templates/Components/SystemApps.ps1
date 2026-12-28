# Applications système : dossier, inscription (InboxApplications) et marque Deprovisioned, qui empêche leur retour.
$set = New-NtlPatternSet -Patterns $patterns -Protected $protected
$store = $software + '\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore'
$inbox = $store + '\InboxApplications'

function New-NtlSystemApp {
    param([string]$Folder)
    return @{ Folder = $Folder; Packages = @() }
}

$apps = @{}
$root = Join-Path (Join-Path $mount 'Windows') 'SystemApps'
foreach ($item in @(Get-ChildItem -LiteralPath $root -Force -ErrorAction SilentlyContinue)) {
    # Shared et SxS, sans éditeur dans leur nom, ne sont pas des applications.
    if ($item.PSIsContainer -and $item.Name -match '_[0-9a-z]{13}$') {
        $apps[$item.Name] = New-NtlSystemApp -Folder $item.FullName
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
        $apps[$name] = New-NtlSystemApp -Folder $folder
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
        if ($app['Folder']) {
            [void](Remove-NtlItem -Path $app['Folder'])
        }
    }
}
Write-NtlSummary -Set $set
